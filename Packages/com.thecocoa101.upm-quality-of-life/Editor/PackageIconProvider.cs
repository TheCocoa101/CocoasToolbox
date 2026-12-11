#if UNITY_EDITOR
// パッケージアイコンの解決・軽量縮小・LRU メモリキャッシュ・ディスクキャッシュ・非同期ダウンロード。
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace PackageManagerQOL
{
    internal enum IconKind
    {
        None = 0,
        FullBleedThumbnail = 1,
        PaddedIcon = 2,
        Badge = 3
    }

    internal static class PackageIconProvider
    {
        private const int MaxThumbDimension = 128;
        private const int MaxHeroDimension = 640;
        private const int MaxHeroCacheCount = 16;
        private const int MaxConcurrentDownloads = 4;
        private const int MaxDownloadBytes = 10 * 1024 * 1024;

        private static readonly HttpClient s_HttpClient = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(15)
            };
            try
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("UnityEditor-PackageManagerQOL/1.0");
            }
            catch
            {
            }
            return client;
        }

        private static readonly MethodInfo s_LoadIconMethod = typeof(EditorGUIUtility).GetMethod(
            "LoadIcon",
            BindingFlags.NonPublic | BindingFlags.Static,
            null,
            new[] { typeof(string) },
            null);

        private sealed class CacheEntry
        {
            public string Key;
            public Texture2D Texture;
            public bool IsOwned;
            public IconKind Kind;
            public LinkedListNode<string> LruNode;
        }

        private sealed class DownloadJob
        {
            public string CacheKey;
            public string PackageUniqueId;
            public long ProductId;
            public string RawUrl;
            public string NormalizedUrl;
            public bool IsHero;
        }

        private static readonly Dictionary<string, CacheEntry> s_Cache = new Dictionary<string, CacheEntry>(StringComparer.Ordinal);
        private static readonly LinkedList<string> s_LruOrder = new LinkedList<string>();

        private static readonly Dictionary<string, CacheEntry> s_HeroCache = new Dictionary<string, CacheEntry>(StringComparer.Ordinal);
        private static readonly LinkedList<string> s_HeroLruOrder = new LinkedList<string>();

        private static readonly Queue<DownloadJob> s_DownloadQueue = new Queue<DownloadJob>();
        private static readonly HashSet<string> s_InFlightKeys = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> s_FailedDownloadKeys = new HashSet<string>(StringComparer.Ordinal);
        private static int s_ActiveDownloads;
        private static int s_CacheGeneration;
        private static CancellationTokenSource s_DownloadCts = new CancellationTokenSource();

        private static readonly ConcurrentQueue<Action> s_MainThreadQueue = new ConcurrentQueue<Action>();
        private static int s_PendingHttpCount;
        private static bool s_MainThreadPumpHooked;

        private static readonly HashSet<string> s_NoLocalIconPackages = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> s_PackagePathLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static bool s_PackagePathsScanned;

        private static readonly Regex s_PackageJsonIconRegex = new Regex("\"icon\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly string[] s_WellKnownIconRelPaths =
        {
            ".icon.png",
            "icon.png",
            "package-icon.png",
            "logo.png",
            "Editor/icon.png",
            "Editor/Icons/icon.png",
            "Editor/Resources/icon.png",
            "Editor/EditorResources/cm_logo_sm.png",
            "Gizmos/cm_logo.png"
        };

        private static readonly string[] s_ShallowIconFolders =
        {
            "Gizmos",
            "Editor Resources/Gizmos",
            "Editor/EditorResources",
            "Editor/Icons"
        };

        private static string s_DiskCacheDir;

        public static event Action<string> IconReady;
        public static event Action<string> OverviewHeroReady;

        static PackageIconProvider()
        {
            AssemblyReloadEvents.beforeAssemblyReload += OnShutdown;
            EditorApplication.quitting += OnShutdown;
        }

        private static CancellationToken GetActiveCancellationToken()
        {
            if (s_DownloadCts == null || s_DownloadCts.IsCancellationRequested)
            {
                s_DownloadCts = new CancellationTokenSource();
            }
            return s_DownloadCts.Token;
        }

        public static void GetCacheStats(out int memoryIconCount, out int heroCount, out int diskFileCount, out long diskBytes)
        {
            memoryIconCount = s_Cache.Count;
            heroCount = s_HeroCache.Count;
            diskFileCount = 0;
            diskBytes = 0;

            try
            {
                string dir = DiskCacheDir;
                if (Directory.Exists(dir))
                {
                    foreach (string file in Directory.EnumerateFiles(dir, "*.png", SearchOption.TopDirectoryOnly))
                    {
                        diskFileCount++;
                        try
                        {
                            diskBytes += new FileInfo(file).Length;
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private static string DiskCacheDir
        {
            get
            {
                if (string.IsNullOrEmpty(s_DiskCacheDir))
                {
                    s_DiskCacheDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Library", "PackageManagerQOLCache"));
                }
                return s_DiskCacheDir;
            }
        }

        public static Texture2D GetIcon(in PackageEntryData pkg, out IconKind kind)
        {
            kind = IconKind.None;

            string primaryKey = BuildPrimaryCacheKey(pkg);
            if (!string.IsNullOrEmpty(primaryKey) && TryGetFromCache(primaryKey, out var cached))
            {
                kind = cached.Kind;
                return cached.Texture;
            }

            // 1. Asset Store / ハイブリッドパッケージのサムネイル画像
            if (!string.IsNullOrEmpty(pkg.RawImageUrl))
            {
                string diskPath = GetDiskCachePath(primaryKey);
                Texture2D diskTex = TryLoadFileAsOptimizedThumbnail(diskPath, out _);
                if (diskTex != null)
                {
                    PutInCache(primaryKey, diskTex, isOwned: true, kind: IconKind.FullBleedThumbnail);
                    kind = IconKind.FullBleedThumbnail;
                    return diskTex;
                }

                Texture2D rawUnityCached = PackageManagerReflection.TryLoadCachedAssetStoreImage(pkg.ProductId, pkg.RawImageUrl);
                if (rawUnityCached != null)
                {
                    Texture2D thumb = CreateOptimizedThumbnail(rawUnityCached, MaxThumbDimension, encodePng: true, out byte[] pngBytes);
                    UnityEngine.Object.DestroyImmediate(rawUnityCached);
                    if (thumb != null)
                    {
                        SaveBytesToDiskSilent(diskPath, pngBytes);
                        PutInCache(primaryKey, thumb, isOwned: true, kind: IconKind.FullBleedThumbnail);
                        kind = IconKind.FullBleedThumbnail;
                        return thumb;
                    }
                }

                EnqueueDownload(primaryKey, pkg.UniqueId, pkg.ProductId, pkg.RawImageUrl, pkg.NormalizedImageUrl);

                // ダウンロード完了までは 2 文字バッジを出さず、静かな空スロットで待機する
                return null;
            }

            // ProductId があるのに画像 URL が未取得の場合、Unity 本体の詳細取得キューへ積む
            if (pkg.ProductId > 0 && !string.IsNullOrEmpty(pkg.UniqueId))
            {
                PackageManagerReflection.RequestProductDetailsFetch(pkg.UniqueId);
                return null;
            }

            // 2. UPM パッケージのアイコン（.icon.png / package.json "icon" / ローカルアイコン / Unity 標準アイコン）
            if (PackageManagerQOLSettings.ShowUpmIcons)
            {
                Texture2D upmTex = TryResolveUpmIcon(pkg, primaryKey);
                if (upmTex != null)
                {
                    kind = IconKind.PaddedIcon;
                    return upmTex;
                }
            }

            // 3. フォールバック（既定は Unity 標準パッケージアイコン、設定 ON 時のみ 2 文字バッジ）
            if (PackageManagerQOLSettings.ShowFallbackBadges)
            {
                kind = IconKind.Badge;
                return GetOrCreateBadge(pkg);
            }

            Texture2D genericIcon = LoadEditorIconSilent("Package Manager", "d_Package Manager", "PrefabModel Icon", "DefaultAsset Icon");
            if (genericIcon != null)
            {
                kind = IconKind.PaddedIcon;
                return genericIcon;
            }

            return null;
        }

        public static Texture2D GetOverviewHeroImage(in PackageDetailsData details, out bool isDownloading)
        {
            isDownloading = false;
            if (string.IsNullOrEmpty(details.HeroRawImageUrl)) return null;

            string heroKey = "hero:" + details.ProductId + ":" + details.HeroRawImageUrl;
            if (TryGetFromHeroCache(heroKey, out var cached))
            {
                return cached.Texture;
            }

            string diskPath = GetDiskCachePath(heroKey);
            Texture2D diskTex = TryLoadFileAsOptimizedThumbnail(diskPath, MaxHeroDimension, out _);
            if (diskTex != null)
            {
                PutInHeroCache(heroKey, diskTex);
                return diskTex;
            }

            Texture2D rawUnityCached = PackageManagerReflection.TryLoadCachedAssetStoreImage(details.ProductId, details.HeroRawImageUrl);
            if (rawUnityCached != null)
            {
                Texture2D hero = CreateOptimizedThumbnail(rawUnityCached, MaxHeroDimension, encodePng: true, out byte[] pngBytes);
                UnityEngine.Object.DestroyImmediate(rawUnityCached);
                if (hero != null)
                {
                    SaveBytesToDiskSilent(diskPath, pngBytes);
                    PutInHeroCache(heroKey, hero);
                    return hero;
                }
            }

            if (!s_FailedDownloadKeys.Contains(heroKey))
            {
                isDownloading = true;
                StartHeroHttpDownload(details, heroKey);
            }

            // メイン高解像度画像のダウンロード中（または失敗時）に、フォールバック画像が既にキャッシュされていれば即表示する
            if (!string.IsNullOrEmpty(details.HeroFallbackRawImageUrl))
            {
                string fbKey = "hero:" + details.ProductId + ":" + details.HeroFallbackRawImageUrl;
                if (TryGetFromHeroCache(fbKey, out var fbCached))
                {
                    return fbCached.Texture;
                }

                string fbDiskPath = GetDiskCachePath(fbKey);
                Texture2D fbDisk = TryLoadFileAsOptimizedThumbnail(fbDiskPath, MaxHeroDimension, out _);
                if (fbDisk != null)
                {
                    PutInHeroCache(fbKey, fbDisk);
                    return fbDisk;
                }

                Texture2D rawFbUnity = PackageManagerReflection.TryLoadCachedAssetStoreImage(details.ProductId, details.HeroFallbackRawImageUrl);
                if (rawFbUnity != null)
                {
                    Texture2D fbHero = CreateOptimizedThumbnail(rawFbUnity, MaxHeroDimension, encodePng: true, out byte[] fbPng);
                    UnityEngine.Object.DestroyImmediate(rawFbUnity);
                    if (fbHero != null)
                    {
                        SaveBytesToDiskSilent(fbDiskPath, fbPng);
                        PutInHeroCache(fbKey, fbHero);
                        return fbHero;
                    }
                }
            }

            return null;
        }

        private static void StartHeroHttpDownload(in PackageDetailsData details, string heroKey)
        {
            if (!s_InFlightKeys.Add(heroKey)) return;

            int generation = Volatile.Read(ref s_CacheGeneration);
            CancellationToken ct = GetActiveCancellationToken();

            string uniqueId = details.UniqueId;
            string primaryNorm = details.HeroNormalizedImageUrl;
            string primaryRaw = details.HeroRawImageUrl;
            string fallbackNorm = details.HeroFallbackNormalizedImageUrl;
            string fallbackRaw = details.HeroFallbackRawImageUrl;

            Interlocked.Increment(ref s_PendingHttpCount);
            EnsureMainThreadPumpHooked();

            Task.Run(async () =>
            {
                byte[] bytes = null;
                try
                {
                    bytes = await TryDownloadBytesAsync(ct, primaryNorm, primaryRaw, fallbackNorm, fallbackRaw).ConfigureAwait(false);
                }
                catch
                {
                    bytes = null;
                }
                finally
                {
                    if (generation == Volatile.Read(ref s_CacheGeneration) && !ct.IsCancellationRequested)
                    {
                        byte[] capturedBytes = bytes;
                        EnqueueMainThread(() =>
                        {
                            if (generation != Volatile.Read(ref s_CacheGeneration)) return;
                            s_InFlightKeys.Remove(heroKey);

                            Texture2D rawTex = DecodeTextureBytes(capturedBytes);
                            bool succeeded = false;
                            if (rawTex != null)
                            {
                                Texture2D hero = CreateOptimizedThumbnail(rawTex, MaxHeroDimension, encodePng: true, out byte[] pngBytes);
                                UnityEngine.Object.DestroyImmediate(rawTex);
                                if (hero != null)
                                {
                                    SaveBytesToDiskSilent(GetDiskCachePath(heroKey), pngBytes);
                                    PutInHeroCache(heroKey, hero);
                                    succeeded = true;
                                }
                            }

                            if (!succeeded)
                            {
                                s_FailedDownloadKeys.Add(heroKey);
                            }

                            if (!string.IsNullOrEmpty(uniqueId))
                            {
                                OverviewHeroReady?.Invoke(uniqueId);
                            }
                        });
                    }
                    Interlocked.Decrement(ref s_PendingHttpCount);
                }
            });
        }

        private static async Task<byte[]> TryDownloadBytesAsync(CancellationToken ct, params string[] candidateUrls)
        {
            var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < candidateUrls.Length; i++)
            {
                if (ct.IsCancellationRequested) return null;

                string url = candidateUrls[i];
                if (string.IsNullOrEmpty(url) || !tried.Add(url)) continue;
                if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    && !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    using (var response = await s_HttpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode) continue;

                        string mediaType = response.Content?.Headers?.ContentType?.MediaType;
                        if (!string.IsNullOrEmpty(mediaType) && mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        long? contentLength = response.Content?.Headers?.ContentLength;
                        if (contentLength.HasValue && contentLength.Value > MaxDownloadBytes)
                        {
                            continue;
                        }

                        if (response.Content == null) continue;
                        byte[] data = await ReadBoundedBytesAsync(response.Content, MaxDownloadBytes, ct).ConfigureAwait(false);
                        if (HasValidImageHeader(data))
                        {
                            return data;
                        }
                    }
                }
                catch
                {
                }
            }
            return null;
        }

        private static async Task<byte[]> ReadBoundedBytesAsync(HttpContent content, int maxBytes, CancellationToken ct)
        {
            using (var stream = await content.ReadAsStreamAsync().ConfigureAwait(false))
            using (var ms = new MemoryStream())
            {
                var buffer = new byte[16384];
                int total = 0;
                while (true)
                {
                    int read = await stream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
                    if (read <= 0) break;
                    total += read;
                    if (total > maxBytes) return null;
                    ms.Write(buffer, 0, read);
                }
                return ms.ToArray();
            }
        }

        private static bool HasValidImageHeader(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 8) return false;
            // PNG: 89 50 4E 47 0D 0A 1A 0A
            if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            {
                return true;
            }
            // JPEG: FF D8 FF
            if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            {
                return true;
            }
            return false;
        }

        private static Texture2D DecodeTextureBytes(byte[] bytes)
        {
            if (!HasValidImageHeader(bytes)) return null;
            Texture2D rawTex = null;
            try
            {
                rawTex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                rawTex.hideFlags = HideFlags.HideAndDontSave;
                if (!rawTex.LoadImage(bytes, markNonReadable: false))
                {
                    UnityEngine.Object.DestroyImmediate(rawTex);
                    return null;
                }
                return rawTex;
            }
            catch
            {
                if (rawTex != null) UnityEngine.Object.DestroyImmediate(rawTex);
                return null;
            }
        }

        private static void EnsureMainThreadPumpHooked()
        {
            if (s_MainThreadPumpHooked) return;
            s_MainThreadPumpHooked = true;
            EditorApplication.update += DrainMainThreadQueue;
        }

        private static void EnqueueMainThread(Action action)
        {
            if (action == null) return;
            s_MainThreadQueue.Enqueue(action);
        }

        private static void DrainMainThreadQueue()
        {
            int processed = 0;
            while (processed < 8 && s_MainThreadQueue.TryDequeue(out Action action))
            {
                processed++;
                try
                {
                    action();
                }
                catch
                {
                }
            }

            if (s_MainThreadQueue.IsEmpty && Volatile.Read(ref s_PendingHttpCount) <= 0)
            {
                EditorApplication.update -= DrainMainThreadQueue;
                s_MainThreadPumpHooked = false;
            }
        }

        public static void ClearAllCaches(bool clearDiskCache)
        {
            CancelAndResetDownloads(forShutdown: false);
            DisposeOwnedTextures();
            s_NoLocalIconPackages.Clear();
            s_PackagePathLookup.Clear();
            s_PackagePathsScanned = false;
            PackageManagerReflection.ClearRequestedDetails();

            if (clearDiskCache)
            {
                PackageManagerReflection.ClearPublisherCache();
                try
                {
                    if (Directory.Exists(DiskCacheDir))
                    {
                        Directory.Delete(DiskCacheDir, true);
                    }
                }
                catch
                {
                }
            }
        }

        private static void OnShutdown()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= OnShutdown;
            EditorApplication.quitting -= OnShutdown;
            CancelAndResetDownloads(forShutdown: true);
            DisposeOwnedTextures();
        }

        private static void CancelAndResetDownloads(bool forShutdown)
        {
            Interlocked.Increment(ref s_CacheGeneration);

            var oldCts = s_DownloadCts;
            s_DownloadCts = forShutdown ? null : new CancellationTokenSource();
            if (oldCts != null)
            {
                try { oldCts.Cancel(); } catch { }
                try { oldCts.Dispose(); } catch { }
            }

            s_DownloadQueue.Clear();
            s_InFlightKeys.Clear();
            s_FailedDownloadKeys.Clear();
            s_ActiveDownloads = 0;

            while (s_MainThreadQueue.TryDequeue(out _)) { }
            if (forShutdown && s_MainThreadPumpHooked)
            {
                EditorApplication.update -= DrainMainThreadQueue;
                s_MainThreadPumpHooked = false;
            }
        }

        private static void DisposeOwnedTextures()
        {
            foreach (var kv in s_Cache)
            {
                if (kv.Value.IsOwned && kv.Value.Texture != null)
                {
                    UnityEngine.Object.DestroyImmediate(kv.Value.Texture);
                }
            }
            s_Cache.Clear();
            s_LruOrder.Clear();

            foreach (var kv in s_HeroCache)
            {
                if (kv.Value.IsOwned && kv.Value.Texture != null)
                {
                    UnityEngine.Object.DestroyImmediate(kv.Value.Texture);
                }
            }
            s_HeroCache.Clear();
            s_HeroLruOrder.Clear();
        }

        private static bool TryGetFromHeroCache(string key, out CacheEntry entry)
        {
            if (s_HeroCache.TryGetValue(key, out entry))
            {
                if (entry.Texture != null)
                {
                    s_HeroLruOrder.Remove(entry.LruNode);
                    s_HeroLruOrder.AddFirst(entry.LruNode);
                    return true;
                }
                s_HeroLruOrder.Remove(entry.LruNode);
                s_HeroCache.Remove(key);
            }
            entry = null;
            return false;
        }

        private static void PutInHeroCache(string key, Texture2D tex)
        {
            if (string.IsNullOrEmpty(key) || tex == null) return;

            if (s_HeroCache.TryGetValue(key, out var existing))
            {
                if (existing.IsOwned && existing.Texture != null && existing.Texture != tex)
                {
                    UnityEngine.Object.DestroyImmediate(existing.Texture);
                }
                existing.Texture = tex;
                s_HeroLruOrder.Remove(existing.LruNode);
                s_HeroLruOrder.AddFirst(existing.LruNode);
                return;
            }

            var node = s_HeroLruOrder.AddFirst(key);
            s_HeroCache[key] = new CacheEntry
            {
                Key = key,
                Texture = tex,
                IsOwned = true,
                Kind = IconKind.FullBleedThumbnail,
                LruNode = node
            };

            while (s_HeroCache.Count > MaxHeroCacheCount && s_HeroLruOrder.Last != null)
            {
                string oldestKey = s_HeroLruOrder.Last.Value;
                s_HeroLruOrder.RemoveLast();
                if (s_HeroCache.TryGetValue(oldestKey, out var old))
                {
                    if (old.IsOwned && old.Texture != null)
                    {
                        UnityEngine.Object.DestroyImmediate(old.Texture);
                    }
                    s_HeroCache.Remove(oldestKey);
                }
            }
        }

        private static string BuildPrimaryCacheKey(in PackageEntryData pkg)
        {
            if (!string.IsNullOrEmpty(pkg.RawImageUrl))
            {
                return "img:" + pkg.ProductId + ":" + pkg.RawImageUrl;
            }
            if (!string.IsNullOrEmpty(pkg.Name))
            {
                return "pkg:" + pkg.Name + "@" + (pkg.VersionString ?? string.Empty);
            }
            return "uid:" + (pkg.UniqueId ?? string.Empty);
        }

        private static bool TryGetFromCache(string key, out CacheEntry entry)
        {
            if (s_Cache.TryGetValue(key, out entry))
            {
                if (entry.Texture != null)
                {
                    s_LruOrder.Remove(entry.LruNode);
                    s_LruOrder.AddFirst(entry.LruNode);
                    return true;
                }
                s_LruOrder.Remove(entry.LruNode);
                s_Cache.Remove(key);
            }
            entry = null;
            return false;
        }

        private static void PutInCache(string key, Texture2D tex, bool isOwned, IconKind kind)
        {
            if (string.IsNullOrEmpty(key) || tex == null) return;

            if (s_Cache.TryGetValue(key, out var existing))
            {
                if (existing.IsOwned && existing.Texture != null && existing.Texture != tex)
                {
                    UnityEngine.Object.DestroyImmediate(existing.Texture);
                }
                existing.Texture = tex;
                existing.IsOwned = isOwned;
                existing.Kind = kind;
                s_LruOrder.Remove(existing.LruNode);
                s_LruOrder.AddFirst(existing.LruNode);
                return;
            }

            var node = s_LruOrder.AddFirst(key);
            s_Cache[key] = new CacheEntry
            {
                Key = key,
                Texture = tex,
                IsOwned = isOwned,
                Kind = kind,
                LruNode = node
            };

            EnforceMemoryBudget();
        }

        public static void EnforceMemoryBudget()
        {
            int limit = PackageManagerQOLSettings.MaxMemoryCacheCount;
            while (s_Cache.Count > limit && s_LruOrder.Last != null)
            {
                string oldestKey = s_LruOrder.Last.Value;
                s_LruOrder.RemoveLast();
                if (s_Cache.TryGetValue(oldestKey, out var entry))
                {
                    if (entry.IsOwned && entry.Texture != null)
                    {
                        UnityEngine.Object.DestroyImmediate(entry.Texture);
                    }
                    s_Cache.Remove(oldestKey);
                }
            }
        }

        #region Async Download Queue

        private static void EnqueueDownload(string cacheKey, string packageUniqueId, long productId, string rawUrl, string normalizedUrl, bool isHero = false)
        {
            if (string.IsNullOrEmpty(normalizedUrl)) return;
            if (s_InFlightKeys.Contains(cacheKey) || s_FailedDownloadKeys.Contains(cacheKey)) return;

            s_InFlightKeys.Add(cacheKey);
            s_DownloadQueue.Enqueue(new DownloadJob
            {
                CacheKey = cacheKey,
                PackageUniqueId = packageUniqueId,
                ProductId = productId,
                RawUrl = rawUrl,
                NormalizedUrl = normalizedUrl,
                IsHero = isHero
            });

            PumpDownloadQueue();
        }

        private static void PumpDownloadQueue()
        {
            while (s_ActiveDownloads < MaxConcurrentDownloads && s_DownloadQueue.Count > 0)
            {
                var job = s_DownloadQueue.Dequeue();
                s_ActiveDownloads++;
                StartDownloadJob(job);
            }
        }

        private static void StartDownloadJob(DownloadJob job)
        {
            int generation = Volatile.Read(ref s_CacheGeneration);

            // Asset Store の場合は Unity 標準の AssetStoreCache.DownloadImageAsync を優先利用してキャッシュを共有する
            if (job.ProductId > 0 && !string.IsNullOrEmpty(job.RawUrl))
            {
                bool callbackHandled = false;
                bool started = PackageManagerReflection.TryDownloadAssetStoreImage(
                    job.ProductId,
                    job.RawUrl,
                    (_, rawTex) =>
                    {
                        if (callbackHandled)
                        {
                            if (rawTex != null) UnityEngine.Object.DestroyImmediate(rawTex);
                            return;
                        }
                        callbackHandled = true;

                        if (generation != Volatile.Read(ref s_CacheGeneration))
                        {
                            if (rawTex != null) UnityEngine.Object.DestroyImmediate(rawTex);
                            return;
                        }

                        if (rawTex != null)
                        {
                            CompleteDownload(job, generation, rawTex, destroyRawTexture: true);
                        }
                        else
                        {
                            StartHttpClientDownload(job, generation);
                        }
                    });
                if (started) return;
            }

            StartHttpClientDownload(job, generation);
        }

        private static void StartHttpClientDownload(DownloadJob job, int generation)
        {
            if (generation != Volatile.Read(ref s_CacheGeneration)) return;

            string primaryUrl = job.NormalizedUrl;
            string fallbackUrl = job.RawUrl;
            CancellationToken ct = GetActiveCancellationToken();

            Interlocked.Increment(ref s_PendingHttpCount);
            EnsureMainThreadPumpHooked();

            Task.Run(async () =>
            {
                byte[] bytes = null;
                try
                {
                    bytes = await TryDownloadBytesAsync(ct, primaryUrl, fallbackUrl).ConfigureAwait(false);
                }
                catch
                {
                    bytes = null;
                }
                finally
                {
                    if (generation == Volatile.Read(ref s_CacheGeneration) && !ct.IsCancellationRequested)
                    {
                        byte[] capturedBytes = bytes;
                        EnqueueMainThread(() =>
                        {
                            CompleteDownloadFromBytes(job, generation, capturedBytes);
                        });
                    }
                    Interlocked.Decrement(ref s_PendingHttpCount);
                }
            });
        }

        private static void CompleteDownloadFromBytes(DownloadJob job, int generation, byte[] bytes)
        {
            if (generation != Volatile.Read(ref s_CacheGeneration)) return;
            Texture2D rawTex = DecodeTextureBytes(bytes);
            CompleteDownload(job, generation, rawTex, destroyRawTexture: true);
        }

        private static void CompleteDownload(DownloadJob job, int generation, Texture2D rawTex, bool destroyRawTexture)
        {
            if (generation != Volatile.Read(ref s_CacheGeneration))
            {
                if (destroyRawTexture && rawTex != null)
                {
                    UnityEngine.Object.DestroyImmediate(rawTex);
                }
                return;
            }

            s_ActiveDownloads = Mathf.Max(0, s_ActiveDownloads - 1);
            s_InFlightKeys.Remove(job.CacheKey);

            bool succeeded = false;
            if (rawTex != null)
            {
                int maxDim = job.IsHero ? MaxHeroDimension : MaxThumbDimension;
                Texture2D thumb = CreateOptimizedThumbnail(rawTex, maxDim, encodePng: true, out byte[] pngBytes);
                if (destroyRawTexture)
                {
                    UnityEngine.Object.DestroyImmediate(rawTex);
                }

                if (thumb != null)
                {
                    SaveBytesToDiskSilent(GetDiskCachePath(job.CacheKey), pngBytes);
                    if (job.IsHero)
                    {
                        PutInHeroCache(job.CacheKey, thumb);
                    }
                    else
                    {
                        PutInCache(job.CacheKey, thumb, isOwned: true, kind: IconKind.FullBleedThumbnail);
                    }
                    succeeded = true;
                }
            }

            if (!succeeded)
            {
                s_FailedDownloadKeys.Add(job.CacheKey);
            }
            else if (!string.IsNullOrEmpty(job.PackageUniqueId))
            {
                if (job.IsHero)
                {
                    OverviewHeroReady?.Invoke(job.PackageUniqueId);
                }
                else
                {
                    IconReady?.Invoke(job.PackageUniqueId);
                }
            }

            PumpDownloadQueue();
        }

        #endregion

        #region UPM Package Icons

        private static Texture2D TryResolveUpmIcon(in PackageEntryData pkg, string primaryKey)
        {
            string pkgName = pkg.Name ?? string.Empty;
            string probeKey = !string.IsNullOrEmpty(pkg.LocalPath) ? pkg.LocalPath : pkgName;

            if (!string.IsNullOrEmpty(probeKey) && !s_NoLocalIconPackages.Contains(probeKey))
            {
                bool enqueuedRemote = false;
                string dir = ResolvePackageDirectory(pkg);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    Texture2D localTex = TryLoadUpmLocalIcon(dir, pkg, primaryKey, out enqueuedRemote);
                    if (localTex != null)
                    {
                        return localTex;
                    }
                }
                if (!enqueuedRemote)
                {
                    s_NoLocalIconPackages.Add(probeKey);
                }
            }

            // ローカルアイコンファイルが無い場合は Unity 標準の Editor アイコンをサイレント検索
            Texture2D curated = FindCuratedBuiltinIcon(pkgName, pkg.DisplayName);
            if (curated != null)
            {
                PutInCache(primaryKey, curated, isOwned: false, kind: IconKind.PaddedIcon);
                return curated;
            }

            if (pkgName.StartsWith("com.unity.", StringComparison.OrdinalIgnoreCase))
            {
                Texture2D unityLogo = LoadEditorIconSilent("UnityLogo", "d_UnityLogo");
                if (unityLogo == null)
                {
                    unityLogo = EditorGUIUtility.Load("Icons/UnityLogo.png") as Texture2D;
                }
                if (unityLogo != null)
                {
                    PutInCache(primaryKey, unityLogo, isOwned: false, kind: IconKind.PaddedIcon);
                    return unityLogo;
                }
            }

            return null;
        }

        private static string ResolvePackageDirectory(in PackageEntryData pkg)
        {
            if (!string.IsNullOrEmpty(pkg.LocalPath) && Directory.Exists(pkg.LocalPath))
            {
                return pkg.LocalPath;
            }

            if (string.IsNullOrEmpty(pkg.Name)) return null;

            EnsureRegisteredPackagePaths();
            if (s_PackagePathLookup.TryGetValue(pkg.Name, out string registeredPath) && Directory.Exists(registeredPath))
            {
                return registeredPath;
            }

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string embeddedPath = Path.Combine(projectRoot, "Packages", pkg.Name);
            if (Directory.Exists(embeddedPath)) return embeddedPath;

            string builtInDir = Path.Combine(EditorApplication.applicationContentsPath, "Resources", "PackageManager", "BuiltInPackages", pkg.Name);
            if (Directory.Exists(builtInDir)) return builtInDir;

            // グローバル UPM キャッシュ（未インストール Unity Registry パッケージ用）
            try
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrEmpty(localAppData))
                {
                    string globalUpmDir = Path.Combine(localAppData, "Unity", "cache", "packages", "packages.unity.com");
                    if (Directory.Exists(globalUpmDir))
                    {
                        string prefix = pkg.Name + "@";
                        string bestMatch = null;
                        foreach (string candidate in Directory.EnumerateDirectories(globalUpmDir, prefix + "*"))
                        {
                            bestMatch = candidate;
                        }
                        if (!string.IsNullOrEmpty(bestMatch)) return bestMatch;
                    }
                }
            }
            catch
            {
            }

            return null;
        }

        private static void EnsureRegisteredPackagePaths()
        {
            if (s_PackagePathsScanned) return;
            s_PackagePathsScanned = true;

            try
            {
                // Unity 2021.2+ の PackageInfo.GetAllRegisteredPackages() を利用（高速・同期）
                var pkgInfoType = typeof(UnityEditor.PackageManager.PackageInfo);
                var getAllMethod = pkgInfoType.GetMethod("GetAllRegisteredPackages", BindingFlags.Public | BindingFlags.Static);
                if (getAllMethod != null)
                {
                    var all = getAllMethod.Invoke(null, null) as UnityEditor.PackageManager.PackageInfo[];
                    if (all != null)
                    {
                        for (int i = 0; i < all.Length; i++)
                        {
                            var info = all[i];
                            if (info != null && !string.IsNullOrEmpty(info.name) && !string.IsNullOrEmpty(info.resolvedPath))
                            {
                                s_PackagePathLookup[info.name] = info.resolvedPath;
                            }
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private static Texture2D TryLoadUpmLocalIcon(string dir, in PackageEntryData pkg, string primaryKey, out bool enqueuedRemote)
        {
            enqueuedRemote = false;

            // 1. Unity 公式の .icon.png を最優先でチェック
            string dotIcon = Path.Combine(dir, ".icon.png");
            if (File.Exists(dotIcon))
            {
                Texture2D tex = TryLoadFileAsOptimizedThumbnail(dotIcon, out _);
                if (tex != null)
                {
                    PutInCache(primaryKey, tex, isOwned: true, kind: IconKind.PaddedIcon);
                    return tex;
                }
            }

            // 2. package.json の "icon" フィールドをチェック
            string pkgJsonPath = Path.Combine(dir, "package.json");
            if (File.Exists(pkgJsonPath))
            {
                try
                {
                    string json = File.ReadAllText(pkgJsonPath);
                    var match = s_PackageJsonIconRegex.Match(json);
                    if (match.Success)
                    {
                        string iconRef = match.Groups[1].Value.Trim();
                        if (iconRef.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                            || iconRef.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                            || iconRef.StartsWith("//", StringComparison.Ordinal))
                        {
                            string norm = PackageManagerReflection.NormalizeUrl(iconRef);
                            string diskPath = GetDiskCachePath(primaryKey);
                            Texture2D diskTex = TryLoadFileAsOptimizedThumbnail(diskPath, out _);
                            if (diskTex != null)
                            {
                                PutInCache(primaryKey, diskTex, isOwned: true, kind: IconKind.PaddedIcon);
                                return diskTex;
                            }
                            enqueuedRemote = true;
                            EnqueueDownload(primaryKey, pkg.UniqueId, 0, iconRef, norm);
                            return null;
                        }

                        if (!string.IsNullOrEmpty(iconRef))
                        {
                            string relFull = Path.Combine(dir, iconRef.Replace('/', Path.DirectorySeparatorChar));
                            if (File.Exists(relFull))
                            {
                                Texture2D tex = TryLoadFileAsOptimizedThumbnail(relFull, out _);
                                if (tex != null)
                                {
                                    PutInCache(primaryKey, tex, isOwned: true, kind: IconKind.PaddedIcon);
                                    return tex;
                                }
                            }
                        }
                    }
                }
                catch
                {
                }
            }

            // 3. 定番の直下・Editor 内アイコンパス
            for (int i = 1; i < s_WellKnownIconRelPaths.Length; i++)
            {
                string full = Path.Combine(dir, s_WellKnownIconRelPaths[i].Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(full))
                {
                    Texture2D tex = TryLoadFileAsOptimizedThumbnail(full, out _);
                    if (tex != null)
                    {
                        PutInCache(primaryKey, tex, isOwned: true, kind: IconKind.PaddedIcon);
                        return tex;
                    }
                }
            }

            // 4. 浅いフォルダスキャン（1 階層のみ）で *Icon.png / *logo*.png を検出
            for (int i = 0; i < s_ShallowIconFolders.Length; i++)
            {
                string folder = Path.Combine(dir, s_ShallowIconFolders[i].Replace('/', Path.DirectorySeparatorChar));
                if (!Directory.Exists(folder)) continue;
                try
                {
                    foreach (string file in Directory.EnumerateFiles(folder, "*.png", SearchOption.TopDirectoryOnly))
                    {
                        string fileName = Path.GetFileName(file);
                        if (fileName.IndexOf("Icon", StringComparison.OrdinalIgnoreCase) >= 0
                            || fileName.IndexOf("logo", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            Texture2D tex = TryLoadFileAsOptimizedThumbnail(file, out _);
                            if (tex != null)
                            {
                                PutInCache(primaryKey, tex, isOwned: true, kind: IconKind.PaddedIcon);
                                return tex;
                            }
                        }
                    }
                }
                catch
                {
                }
            }

            return null;
        }

        private static Texture2D FindCuratedBuiltinIcon(string packageName, string displayName)
        {
            string key = ((packageName ?? string.Empty) + " " + (displayName ?? string.Empty)).ToLowerInvariant();
            if (string.IsNullOrEmpty(key)) return null;

            if (key.Contains("timeline")) return LoadEditorIconSilent("TimelineAsset Icon", "d_TimelineAsset Icon");
            if (key.Contains("textmeshpro") || key.Contains("tmp")) return LoadEditorIconSilent("Font Icon", "d_Font Icon");
            if (key.Contains("uielements") || key.Contains("uitoolkit")) return LoadEditorIconSilent("UIElements Icon", "d_UIElements Icon", "Canvas Icon");
            if (key.Contains("ugui") || key.Contains(".modules.ui")) return LoadEditorIconSilent("Canvas Icon", "d_Canvas Icon");
            if (key.Contains("burst")) return LoadEditorIconSilent("PreMatLightning", "d_PreMatLightning", "BuildSettings.Standalone");
            if (key.Contains("shadergraph") || key.Contains("shader")) return LoadEditorIconSilent("Shader Icon", "d_Shader Icon");
            if (key.Contains("render-pipelines") || key.Contains("postprocessing")) return LoadEditorIconSilent("PreMatSphere", "d_PreMatSphere");
            if (key.Contains("cinemachine")) return LoadEditorIconSilent("Camera Icon", "d_Camera Icon");
            if (key.Contains("inputsystem")) return LoadEditorIconSilent("UnityEditor.GameView", "d_UnityEditor.GameView");
            if (key.Contains("addressables") || key.Contains("assetbundle")) return LoadEditorIconSilent("PrefabVariant Icon", "d_PrefabVariant Icon");
            if (key.Contains("tilemap")) return LoadEditorIconSilent("Tilemap Icon", "d_Tilemap Icon");
            if (key.Contains(".2d.")) return LoadEditorIconSilent("Sprite Icon", "d_Sprite Icon");
            if (key.Contains(".xr.") || key.Contains("modules.vr") || key.Contains("openxr") || key.Contains("oculus")) return LoadEditorIconSilent("Camera Icon", "d_Camera Icon");
            if (key.Contains("audio")) return LoadEditorIconSilent("AudioSource Icon", "d_AudioSource Icon");
            if (key.Contains("physics2d")) return LoadEditorIconSilent("Rigidbody2D Icon", "d_Rigidbody2D Icon");
            if (key.Contains("physics")) return LoadEditorIconSilent("Rigidbody Icon", "d_Rigidbody Icon");
            if (key.Contains("animation")) return LoadEditorIconSilent("AnimationClip Icon", "d_AnimationClip Icon");
            if (key.Contains("particlesystem")) return LoadEditorIconSilent("ParticleSystem Icon", "d_ParticleSystem Icon");
            if (key.Contains("terrain")) return LoadEditorIconSilent("Terrain Icon", "d_Terrain Icon");
            if (key.Contains(".ai") || key.Contains("navigation")) return LoadEditorIconSilent("NavMeshData Icon", "d_NavMeshData Icon");
            if (key.Contains("video")) return LoadEditorIconSilent("VideoPlayer Icon", "d_VideoPlayer Icon");
            if (key.Contains("test-framework") || key.Contains("codecoverage") || key.Contains("nunit")) return LoadEditorIconSilent("TestPassed", "d_TestPassed");
            if (key.Contains(".ide.")) return LoadEditorIconSilent("cs Script Icon", "d_cs Script Icon");
            if (key.Contains("collab-proxy") || key.Contains("plastic")) return LoadEditorIconSilent("Collab", "d_Collab");
            if (key.Contains("vrchat")) return LoadEditorIconSilent("Avatar Icon", "d_Avatar Icon");
            if (key.Contains("feature.")) return LoadEditorIconSilent("FolderOpened Icon", "d_FolderOpened Icon");
            if (key.Contains("mathematics") || key.Contains("collections") || key.Contains("nuget")) return LoadEditorIconSilent("ScriptableObject Icon", "d_ScriptableObject Icon");

            return null;
        }

        private static Texture2D LoadEditorIconSilent(params string[] names)
        {
            for (int i = 0; i < names.Length; i++)
            {
                string name = names[i];
                if (string.IsNullOrEmpty(name)) continue;

                if (s_LoadIconMethod != null)
                {
                    try
                    {
                        var tex = s_LoadIconMethod.Invoke(null, new object[] { name }) as Texture2D;
                        if (tex != null) return tex;
                    }
                    catch
                    {
                    }
                }

                Texture2D fallback = EditorGUIUtility.FindTexture(name);
                if (fallback != null) return fallback;
            }
            return null;
        }

        #endregion

        #region Image Downsampling & Disk Cache

        private static Texture2D TryLoadFileAsOptimizedThumbnail(string filePath, out byte[] rawBytes)
        {
            return TryLoadFileAsOptimizedThumbnail(filePath, MaxThumbDimension, out rawBytes);
        }

        private static Texture2D TryLoadFileAsOptimizedThumbnail(string filePath, int maxDim, out byte[] rawBytes)
        {
            rawBytes = null;
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return null;

            Texture2D temp = null;
            try
            {
                rawBytes = File.ReadAllBytes(filePath);
                if (!HasValidImageHeader(rawBytes))
                {
                    TryDeleteCorruptCacheFile(filePath);
                    return null;
                }

                temp = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                temp.hideFlags = HideFlags.HideAndDontSave;
                if (!temp.LoadImage(rawBytes, markNonReadable: false))
                {
                    UnityEngine.Object.DestroyImmediate(temp);
                    TryDeleteCorruptCacheFile(filePath);
                    return null;
                }

                if (temp.width <= maxDim && temp.height <= maxDim)
                {
                    temp.wrapMode = TextureWrapMode.Clamp;
                    temp.filterMode = FilterMode.Bilinear;
                    temp.Apply(false, true);
                    return temp;
                }

                Texture2D resized = CreateOptimizedThumbnail(temp, maxDim, encodePng: false, out _);
                UnityEngine.Object.DestroyImmediate(temp);
                return resized;
            }
            catch
            {
                if (temp != null) UnityEngine.Object.DestroyImmediate(temp);
                return null;
            }
        }

        private static void TryDeleteCorruptCacheFile(string filePath)
        {
            try
            {
                string fullFile = Path.GetFullPath(filePath);
                string cacheRoot = DiskCacheDir;
                if (!cacheRoot.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                {
                    cacheRoot += Path.DirectorySeparatorChar;
                }
                if (fullFile.StartsWith(cacheRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(fullFile))
                {
                    File.Delete(fullFile);
                }
            }
            catch
            {
            }
        }

        private static Texture2D CreateOptimizedThumbnail(Texture2D source, int maxDim, bool encodePng, out byte[] pngBytes)
        {
            pngBytes = null;
            if (source == null || source.width <= 0 || source.height <= 0) return null;

            int srcW = source.width;
            int srcH = source.height;
            float scale = Mathf.Min(1f, (float)maxDim / Mathf.Max(srcW, srcH));
            int dstW = Mathf.Max(1, Mathf.RoundToInt(srcW * scale));
            int dstH = Mathf.Max(1, Mathf.RoundToInt(srcH * scale));

            RenderTexture rt = RenderTexture.GetTemporary(dstW, dstH, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            RenderTexture prev = RenderTexture.active;
            Texture2D thumb = null;
            try
            {
                Graphics.Blit(source, rt);
                RenderTexture.active = rt;

                thumb = new Texture2D(dstW, dstH, TextureFormat.RGBA32, false);
                thumb.hideFlags = HideFlags.HideAndDontSave;
                thumb.wrapMode = TextureWrapMode.Clamp;
                thumb.filterMode = FilterMode.Bilinear;
                thumb.ReadPixels(new Rect(0, 0, dstW, dstH), 0, 0);
                if (encodePng)
                {
                    pngBytes = thumb.EncodeToPNG();
                }
                // GPU 専用にして CPU 側メモリコピーを即解放する
                thumb.Apply(false, true);
                return thumb;
            }
            catch
            {
                if (thumb != null) UnityEngine.Object.DestroyImmediate(thumb);
                return null;
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        private static string GetDiskCachePath(string cacheKey)
        {
            ulong hash = ComputeFnv1a64(cacheKey);
            return Path.Combine(DiskCacheDir, hash.ToString("x16") + ".png");
        }

        private static void SaveBytesToDiskSilent(string path, byte[] bytes)
        {
            if (string.IsNullOrEmpty(path) || bytes == null || bytes.Length == 0) return;
            string tmpPath = path + ".tmp";
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllBytes(tmpPath, bytes);
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
                File.Move(tmpPath, path);
            }
            catch
            {
                try
                {
                    if (File.Exists(tmpPath)) File.Delete(tmpPath);
                }
                catch
                {
                }
            }
        }

        private static ulong ComputeFnv1a64(string text)
        {
            const ulong offsetBasis = 14695981039346656037UL;
            const ulong prime = 1099511628211UL;
            ulong hash = offsetBasis;
            if (!string.IsNullOrEmpty(text))
            {
                for (int i = 0; i < text.Length; i++)
                {
                    hash ^= text[i];
                    hash *= prime;
                }
            }
            return hash;
        }

        #endregion

        #region Procedural Color-Coded Monogram Badge

        private static Texture2D GetOrCreateBadge(in PackageEntryData pkg)
        {
            string initials = ExtractInitials(pkg.DisplayName, pkg.Name);
            int hueBucket = ComputeHueBucket(pkg);
            string badgeKey = "badge:" + initials + ":" + hueBucket;

            if (TryGetFromCache(badgeKey, out var cached))
            {
                return cached.Texture;
            }

            Texture2D tex = GenerateBadgeTexture(initials, hueBucket);
            PutInCache(badgeKey, tex, isOwned: true, kind: IconKind.Badge);
            return tex;
        }

        private static string ExtractInitials(string displayName, string packageName)
        {
            string source = !string.IsNullOrEmpty(displayName) ? displayName : (packageName ?? "PK");
            if (source.StartsWith("com.unity.modules.", StringComparison.OrdinalIgnoreCase))
            {
                source = source.Substring("com.unity.modules.".Length);
            }
            else if (source.StartsWith("com.unity.", StringComparison.OrdinalIgnoreCase))
            {
                source = source.Substring("com.unity.".Length);
            }
            else if (source.StartsWith("com.", StringComparison.OrdinalIgnoreCase))
            {
                source = source.Substring("com.".Length);
            }

            var letters = new StringBuilder(2);
            bool takeNext = true;
            for (int i = 0; i < source.Length && letters.Length < 2; i++)
            {
                char c = source[i];
                if (char.IsLetterOrDigit(c) && c < 128)
                {
                    if (takeNext || (letters.Length == 1 && char.IsUpper(c)))
                    {
                        letters.Append(char.ToUpperInvariant(c));
                        takeNext = false;
                    }
                }
                else
                {
                    takeNext = true;
                }
            }

            if (letters.Length < 2)
            {
                for (int i = 0; i < source.Length && letters.Length < 2; i++)
                {
                    char c = source[i];
                    if (char.IsLetterOrDigit(c) && c < 128)
                    {
                        char upper = char.ToUpperInvariant(c);
                        if (letters.Length == 0 || letters[0] != upper)
                        {
                            letters.Append(upper);
                        }
                    }
                }
            }

            while (letters.Length < 2) letters.Append('P');
            return letters.ToString();
        }

        private static int ComputeHueBucket(in PackageEntryData pkg)
        {
            string group = pkg.PublisherName;
            if (string.IsNullOrEmpty(group))
            {
                string name = pkg.Name ?? string.Empty;
                if (name.StartsWith("com.unity.modules.", StringComparison.OrdinalIgnoreCase)) return 14;
                if (name.StartsWith("com.unity.", StringComparison.OrdinalIgnoreCase)) return 12;
                if (name.StartsWith("com.vrchat.", StringComparison.OrdinalIgnoreCase)) return 10;
                int dot = name.IndexOf('.');
                if (dot > 0)
                {
                    int dot2 = name.IndexOf('.', dot + 1);
                    group = dot2 > 0 ? name.Substring(0, dot2) : name;
                }
                else
                {
                    group = pkg.DisplayName ?? name;
                }
            }

            return (int)(ComputeFnv1a64(group.ToLowerInvariant()) % 18UL);
        }

        private static Texture2D GenerateBadgeTexture(string initials, int hueBucket)
        {
            const int size = 64;
            float hue = (hueBucket % 18) / 18f;
            Color topColor = Color.HSVToRGB(hue, 0.52f, 0.62f);
            Color botColor = Color.HSVToRGB(hue, 0.58f, 0.42f);
            Color borderColor = Color.HSVToRGB(hue, 0.40f, 0.78f);

            var pixels = new Color32[size * size];
            const float radius = 10f;

            for (int y = 0; y < size; y++)
            {
                float t = y / (float)(size - 1);
                Color rowColor = Color.Lerp(botColor, topColor, t);
                for (int x = 0; x < size; x++)
                {
                    float dx = Mathf.Max(0f, Mathf.Abs(x + 0.5f - size * 0.5f) - (size * 0.5f - radius));
                    float dy = Mathf.Max(0f, Mathf.Abs(y + 0.5f - size * 0.5f) - (size * 0.5f - radius));
                    float dist = Mathf.Sqrt(dx * dx + dy * dy) - radius;

                    if (dist > 0.5f)
                    {
                        pixels[y * size + x] = new Color32(0, 0, 0, 0);
                        continue;
                    }

                    float alpha = Mathf.Clamp01(0.5f - dist);
                    Color c = dist > -1.5f ? Color.Lerp(rowColor, borderColor, 0.45f) : rowColor;
                    c.a = alpha;
                    pixels[y * size + x] = c;
                }
            }

            // 5x7 ビットマップ文字を 4 倍スケールで中央に描画（ドロップシャドウ付き）
            const int scale = 4;
            const int charW = 5 * scale;
            const int charH = 7 * scale;
            const int spacing = 4;
            int totalW = charW * 2 + spacing;
            int startX = (size - totalW) / 2;
            int startY = (size - charH) / 2;

            DrawGlyph(pixels, size, initials[0], startX + 1, startY - 2, scale, new Color32(0, 0, 0, 110));
            DrawGlyph(pixels, size, initials[1], startX + charW + spacing + 1, startY - 2, scale, new Color32(0, 0, 0, 110));
            DrawGlyph(pixels, size, initials[0], startX, startY, scale, new Color32(250, 250, 250, 255));
            DrawGlyph(pixels, size, initials[1], startX + charW + spacing, startY, scale, new Color32(250, 250, 250, 255));

            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            return tex;
        }

        private static void DrawGlyph(Color32[] pixels, int texSize, char ch, int originX, int originY, int scale, Color32 color)
        {
            byte[] rows = GetGlyph5x7(ch);
            for (int r = 0; r < 7; r++)
            {
                byte bits = rows[r];
                int pyBase = originY + (6 - r) * scale;
                for (int c = 0; c < 5; c++)
                {
                    if ((bits & (1 << (4 - c))) == 0) continue;
                    int pxBase = originX + c * scale;
                    for (int sy = 0; sy < scale; sy++)
                    {
                        int py = pyBase + sy;
                        if (py < 0 || py >= texSize) continue;
                        for (int sx = 0; sx < scale; sx++)
                        {
                            int px = pxBase + sx;
                            if (px < 0 || px >= texSize) continue;
                            int idx = py * texSize + px;
                            if (color.a == 255)
                            {
                                pixels[idx] = color;
                            }
                            else
                            {
                                pixels[idx] = AlphaBlend(pixels[idx], color);
                            }
                        }
                    }
                }
            }
        }

        private static Color32 AlphaBlend(Color32 dst, Color32 src)
        {
            float a = src.a / 255f;
            float inv = 1f - a;
            return new Color32(
                (byte)Mathf.Clamp(src.r * a + dst.r * inv, 0, 255),
                (byte)Mathf.Clamp(src.g * a + dst.g * inv, 0, 255),
                (byte)Mathf.Clamp(src.b * a + dst.b * inv, 0, 255),
                dst.a);
        }

        private static byte[] GetGlyph5x7(char c)
        {
            switch (c)
            {
                case 'A': return new byte[] { 0x0E, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11 };
                case 'B': return new byte[] { 0x1E, 0x11, 0x11, 0x1E, 0x11, 0x11, 0x1E };
                case 'C': return new byte[] { 0x0E, 0x11, 0x10, 0x10, 0x10, 0x11, 0x0E };
                case 'D': return new byte[] { 0x1E, 0x11, 0x11, 0x11, 0x11, 0x11, 0x1E };
                case 'E': return new byte[] { 0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x1F };
                case 'F': return new byte[] { 0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x10 };
                case 'G': return new byte[] { 0x0E, 0x11, 0x10, 0x17, 0x11, 0x11, 0x0F };
                case 'H': return new byte[] { 0x11, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11 };
                case 'I': return new byte[] { 0x0E, 0x04, 0x04, 0x04, 0x04, 0x04, 0x0E };
                case 'J': return new byte[] { 0x07, 0x02, 0x02, 0x02, 0x02, 0x12, 0x0C };
                case 'K': return new byte[] { 0x11, 0x12, 0x14, 0x18, 0x14, 0x12, 0x11 };
                case 'L': return new byte[] { 0x10, 0x10, 0x10, 0x10, 0x10, 0x10, 0x1F };
                case 'M': return new byte[] { 0x11, 0x1B, 0x15, 0x15, 0x11, 0x11, 0x11 };
                case 'N': return new byte[] { 0x11, 0x19, 0x15, 0x13, 0x11, 0x11, 0x11 };
                case 'O': return new byte[] { 0x0E, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E };
                case 'P': return new byte[] { 0x1E, 0x11, 0x11, 0x1E, 0x10, 0x10, 0x10 };
                case 'Q': return new byte[] { 0x0E, 0x11, 0x11, 0x11, 0x15, 0x12, 0x0D };
                case 'R': return new byte[] { 0x1E, 0x11, 0x11, 0x1E, 0x14, 0x12, 0x11 };
                case 'S': return new byte[] { 0x0F, 0x10, 0x10, 0x0E, 0x01, 0x01, 0x1E };
                case 'T': return new byte[] { 0x1F, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04 };
                case 'U': return new byte[] { 0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E };
                case 'V': return new byte[] { 0x11, 0x11, 0x11, 0x11, 0x11, 0x0A, 0x04 };
                case 'W': return new byte[] { 0x11, 0x11, 0x11, 0x15, 0x15, 0x1B, 0x11 };
                case 'X': return new byte[] { 0x11, 0x11, 0x0A, 0x04, 0x0A, 0x11, 0x11 };
                case 'Y': return new byte[] { 0x11, 0x11, 0x0A, 0x04, 0x04, 0x04, 0x04 };
                case 'Z': return new byte[] { 0x1F, 0x01, 0x02, 0x04, 0x08, 0x10, 0x1F };
                case '0': return new byte[] { 0x0E, 0x11, 0x13, 0x15, 0x19, 0x11, 0x0E };
                case '1': return new byte[] { 0x04, 0x0C, 0x04, 0x04, 0x04, 0x04, 0x0E };
                case '2': return new byte[] { 0x0E, 0x11, 0x01, 0x06, 0x08, 0x10, 0x1F };
                case '3': return new byte[] { 0x1E, 0x01, 0x01, 0x0E, 0x01, 0x01, 0x1E };
                case '4': return new byte[] { 0x02, 0x06, 0x0A, 0x12, 0x1F, 0x02, 0x02 };
                case '5': return new byte[] { 0x1F, 0x10, 0x1E, 0x01, 0x01, 0x11, 0x0E };
                case '6': return new byte[] { 0x0E, 0x10, 0x1E, 0x11, 0x11, 0x11, 0x0E };
                case '7': return new byte[] { 0x1F, 0x01, 0x02, 0x04, 0x08, 0x08, 0x08 };
                case '8': return new byte[] { 0x0E, 0x11, 0x11, 0x0E, 0x11, 0x11, 0x0E };
                case '9': return new byte[] { 0x0E, 0x11, 0x11, 0x0F, 0x01, 0x01, 0x0E };
                default:  return new byte[] { 0x0E, 0x11, 0x01, 0x06, 0x04, 0x00, 0x04 };
            }
        }

        #endregion
    }
}
#endif
