#if UNITY_EDITOR
// Unity 内部の PackageManager UI API (Unity 2022.3 / Unity 6 両対応) への安全なリフレクション橋渡し。
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace PackageManagerQOL
{
    internal struct PackageEntryData
    {
        public string UniqueId;
        public string Name;
        public string DisplayName;
        public string VersionString;
        public string PublisherName;
        public string LocalPath;
        public long ProductId;
        public string RawImageUrl;
        public string NormalizedImageUrl;
    }

    internal struct PackageDetailsData
    {
        public string UniqueId;
        public string PackageName;
        public string DisplayName;
        public long ProductId;
        public string HeroRawImageUrl;
        public string HeroNormalizedImageUrl;
        public string HeroFallbackRawImageUrl;
        public string HeroFallbackNormalizedImageUrl;
        public string MinSupportedUnityVersion;
        public List<string> SupportedUnityVersions;
        public string Category;
        public string Description;
        public string ReleaseNotes;
        public List<string> Dependencies;
    }

    internal struct SelectedImportCandidate
    {
        public string UniqueId;
        public string ProductId;
        public string DisplayName;
        public string LocalPath;
        public bool IsDownloaded;
        public bool CanDownload;
    }

    internal struct DownloadQueueEntry
    {
        public string ProductId;
        public string PackageUniqueId;
        public string DisplayName;
        public string StateName;
        public float Progress01;
        public long DownloadedBytes;
        public long TotalBytes;
        public bool IsInProgress;
        public bool IsPaused;
        public string ErrorMessage;
    }

    internal static class PackageManagerReflection
    {
        private const BindingFlags AnyInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        private const BindingFlags AnyStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.FlattenHierarchy;

        private static bool s_Initialized;
        private static Assembly s_PmAssembly;

        public static Type PackageManagerWindowType { get; private set; }
        public static Type PackageListViewType { get; private set; }
        public static Type PackageListScrollViewType { get; private set; }
        public static Type PackageItemType { get; private set; }
        public static Type PackageManagerToolbarType { get; private set; }
        public static Type PackageDetailsHeaderType { get; private set; }
        public static Type PackageDetailsTabViewType { get; private set; }

        private static Type s_ServicesContainerType;
        private static PropertyInfo s_ServicesInstanceProp;
        private static FieldInfo s_ServicesInstanceField;
        private static MethodInfo s_ServicesResolveMethod;

        private static Type s_AssetStoreCacheType;
        private static Type s_AssetStoreCallQueueType;
        private static Type s_AssetStoreDownloadManagerType;
        private static Type s_PageManagerType;
        private static Type s_PackageDatabaseType;

        private static MethodInfo s_LoadImageMethod;
        private static MethodInfo s_DownloadImageAsyncMethod;
        private static MethodInfo s_GetProductInfoMethod;
        private static MethodInfo s_GetLocalInfoMethod;
        private static MethodInfo s_AddToFetchDetailsQueueMethod;
        private static MethodInfo s_PageManagerGetSelectionMethod;
        private static MethodInfo s_PageManagerGetCurrentPageMethod;
        private static MethodInfo s_PackageDatabaseGetPackageMethod;
        private static MethodInfo s_PackageDatabaseDownloadMethod;
        private static MethodInfo s_DownloadManagerDownloadMethod;
        private static MethodInfo s_DownloadManagerGetOpMethod;
        private static FieldInfo s_DownloadOpsField;
        private static MethodInfo s_PauseDownloadMethod;
        private static MethodInfo s_ResumeDownloadMethod;
        private static MethodInfo s_AbortDownloadMethod;
        private static MethodInfo s_AbortAllDownloadsMethod;
        private static PropertyInfo s_ToolbarOrderingMenuProp;
        private static FieldInfo s_VisualStateUniqueIdField;

        private static PropertyInfo s_PackageItemPackageProp;
        private static PropertyInfo s_PackageItemTargetVersionProp;
        private static PropertyInfo s_PackageItemSelectedVersionProp;

        private static FieldInfo s_HeaderPackageField;
        private static FieldInfo s_HeaderVersionField;
        private static FieldInfo s_TabViewVersionField;
        private static MethodInfo s_TabViewSelectTabMethod;

        private static readonly Dictionary<Type, PackageTypeAccessors> s_PackageAccessors = new Dictionary<Type, PackageTypeAccessors>();
        private static readonly Dictionary<Type, VersionTypeAccessors> s_VersionAccessors = new Dictionary<Type, VersionTypeAccessors>();
        private static readonly Dictionary<Type, ProductTypeAccessors> s_ProductAccessors = new Dictionary<Type, ProductTypeAccessors>();
        private static readonly Dictionary<Type, ImageTypeAccessors> s_ImageAccessors = new Dictionary<Type, ImageTypeAccessors>();
        private static readonly Dictionary<(Type, string, bool), PropertyInfo> s_PropertyLookupCache = new Dictionary<(Type, string, bool), PropertyInfo>();
        private static readonly Dictionary<(Type, string, bool), FieldInfo> s_FieldLookupCache = new Dictionary<(Type, string, bool), FieldInfo>();
        private static readonly Dictionary<(Type, string), EventInfo> s_EventLookupCache = new Dictionary<(Type, string), EventInfo>();
        private static readonly Dictionary<Type, MethodInfo> s_ClosedResolveMethodCache = new Dictionary<Type, MethodInfo>();
        private static readonly Dictionary<string, FieldInfo> s_ServiceFallbackFieldCache = new Dictionary<string, FieldInfo>(StringComparer.Ordinal);

        private static readonly HashSet<string> s_RequestedDetailsIds = new HashSet<string>(StringComparer.Ordinal);
        private static readonly List<EventSubscription> s_Subscriptions = new List<EventSubscription>();
        private static Action s_OnDataUpdated;
        private static Action s_OnFiltersChanged;

        private static readonly Dictionary<string, string> s_PublisherCache = new Dictionary<string, string>(StringComparer.Ordinal);
        private static bool s_PublisherCacheLoaded;
        private static bool s_PublisherCacheDirty;
        private static bool s_PublisherSaveScheduled;
        private static bool s_ShutdownHooksRegistered;

        [Serializable]
        private sealed class PublisherCacheData
        {
            public List<string> Keys = new List<string>();
            public List<string> Values = new List<string>();
        }

        private sealed class PackageTypeAccessors
        {
            public PropertyInfo UniqueId;
            public PropertyInfo Name;
            public PropertyInfo DisplayName;
            public PropertyInfo PublisherName;
            public PropertyInfo ProductId;
            public PropertyInfo Images;
            public PropertyInfo Product; // Unity 6+
        }

        private sealed class ProductTypeAccessors
        {
            public PropertyInfo Id;
            public PropertyInfo Images;
        }

        private sealed class VersionTypeAccessors
        {
            public PropertyInfo DisplayName;
            public PropertyInfo VersionString;
            public PropertyInfo Author;
            public PropertyInfo ResolvedPath;
            public FieldInfo ResolvedPathField;
            public PropertyInfo LocalPath;
            public PropertyInfo SourcePath;
        }

        private sealed class ImageTypeAccessors
        {
            public FieldInfo ThumbnailUrlField;
            public PropertyInfo ThumbnailUrlProp;
            public FieldInfo UrlField;
            public PropertyInfo UrlProp;
            public FieldInfo TypeField;
            public PropertyInfo TypeProp;
        }

        private sealed class EventSubscription
        {
            public object Target;
            public EventInfo EventInfo;
            public FieldInfo DelegateField;
            public Delegate Handler;
        }

        public static void EnsureInitialized()
        {
            if (s_Initialized) return;
            s_Initialized = true;

            if (!s_ShutdownHooksRegistered)
            {
                s_ShutdownHooksRegistered = true;
                AssemblyReloadEvents.beforeAssemblyReload += OnBeforeShutdown;
                EditorApplication.quitting += OnBeforeShutdown;
            }

            try
            {
                s_PmAssembly = typeof(UnityEditor.PackageManager.UI.PackageManagerExtensions).Assembly;
                if (s_PmAssembly == null) return;

                PackageManagerWindowType = s_PmAssembly.GetType("UnityEditor.PackageManager.UI.PackageManagerWindow");
                PackageListViewType = s_PmAssembly.GetType("UnityEditor.PackageManager.UI.Internal.PackageListView");
                PackageListScrollViewType = s_PmAssembly.GetType("UnityEditor.PackageManager.UI.Internal.PackageListScrollView");
                PackageItemType = s_PmAssembly.GetType("UnityEditor.PackageManager.UI.Internal.PackageItem");
                PackageManagerToolbarType = s_PmAssembly.GetType("UnityEditor.PackageManager.UI.Internal.PackageManagerToolbar");
                PackageDetailsHeaderType = s_PmAssembly.GetType("UnityEditor.PackageManager.UI.Internal.PackageDetailsHeader");
                PackageDetailsTabViewType = s_PmAssembly.GetType("UnityEditor.PackageManager.UI.Internal.PackageDetailsTabView");

                if (PackageDetailsHeaderType != null)
                {
                    s_HeaderPackageField = FindFieldInHierarchy(PackageDetailsHeaderType, "m_Package", isStatic: false);
                    s_HeaderVersionField = FindFieldInHierarchy(PackageDetailsHeaderType, "m_Version", isStatic: false);
                }
                if (PackageDetailsTabViewType != null)
                {
                    s_TabViewVersionField = FindFieldInHierarchy(PackageDetailsTabViewType, "m_Version", isStatic: false);
                    s_TabViewSelectTabMethod = PackageDetailsTabViewType.GetMethod("SelectTab", AnyInstance, null, new[] { typeof(string) }, null);
                }

                s_ServicesContainerType = s_PmAssembly.GetType("UnityEditor.PackageManager.UI.Internal.ServicesContainer");
                if (s_ServicesContainerType != null)
                {
                    s_ServicesInstanceProp = FindPropertyInHierarchy(s_ServicesContainerType, "instance", isStatic: true);
                    s_ServicesInstanceField = FindFieldInHierarchy(s_ServicesContainerType, "s_Instance", isStatic: true);
                    foreach (var m in s_ServicesContainerType.GetMethods(AnyInstance))
                    {
                        if (m.Name == "Resolve" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0)
                        {
                            s_ServicesResolveMethod = m;
                            break;
                        }
                    }
                }

                s_AssetStoreCacheType = s_PmAssembly.GetType("UnityEditor.PackageManager.UI.Internal.AssetStoreCache");
                s_AssetStoreCallQueueType = s_PmAssembly.GetType("UnityEditor.PackageManager.UI.Internal.AssetStoreCallQueue");
                s_AssetStoreDownloadManagerType = s_PmAssembly.GetType("UnityEditor.PackageManager.UI.Internal.AssetStoreDownloadManager");
                s_PageManagerType = s_PmAssembly.GetType("UnityEditor.PackageManager.UI.Internal.PageManager");
                s_PackageDatabaseType = s_PmAssembly.GetType("UnityEditor.PackageManager.UI.Internal.PackageDatabase");

                if (s_AssetStoreCacheType != null)
                {
                    s_LoadImageMethod = s_AssetStoreCacheType.GetMethod("LoadImage", AnyInstance, null, new[] { typeof(long), typeof(string) }, null);
                    s_DownloadImageAsyncMethod = s_AssetStoreCacheType.GetMethod(
                        "DownloadImageAsync",
                        AnyInstance,
                        null,
                        new[] { typeof(long), typeof(string), typeof(Action<long, Texture2D>) },
                        null);
                    s_GetProductInfoMethod = s_AssetStoreCacheType.GetMethod("GetProductInfo", AnyInstance, null, new[] { typeof(string) }, null);
                    s_GetLocalInfoMethod = s_AssetStoreCacheType.GetMethod("GetLocalInfo", AnyInstance, null, new[] { typeof(string) }, null);
                }

                if (s_PageManagerType != null)
                {
                    s_PageManagerGetSelectionMethod = s_PageManagerType.GetMethod("GetSelection", AnyInstance, null, Type.EmptyTypes, null);
                    s_PageManagerGetCurrentPageMethod = s_PageManagerType.GetMethod("GetCurrentPage", AnyInstance, null, Type.EmptyTypes, null);
                }

                if (PackageManagerToolbarType != null)
                {
                    s_ToolbarOrderingMenuProp = FindPropertyInHierarchy(PackageManagerToolbarType, "orderingMenu", isStatic: false);
                }

                var visualStateType = s_PmAssembly.GetType("UnityEditor.PackageManager.UI.Internal.VisualState");
                if (visualStateType != null)
                {
                    s_VisualStateUniqueIdField = FindFieldInHierarchy(visualStateType, "packageUniqueId", isStatic: false);
                }

                if (s_PackageDatabaseType != null)
                {
                    s_PackageDatabaseGetPackageMethod = s_PackageDatabaseType.GetMethod("GetPackage", AnyInstance, null, new[] { typeof(string) }, null);
                    foreach (var m in s_PackageDatabaseType.GetMethods(AnyInstance))
                    {
                        if (m.Name != "Download") continue;
                        var ps = m.GetParameters();
                        if (ps.Length == 1 && !typeof(IEnumerable).IsAssignableFrom(ps[0].ParameterType))
                        {
                            s_PackageDatabaseDownloadMethod = m;
                            break;
                        }
                    }
                }

                if (s_AssetStoreDownloadManagerType != null)
                {
                    foreach (var m in s_AssetStoreDownloadManagerType.GetMethods(AnyInstance))
                    {
                        if (m.Name == "Download" && m.GetParameters().Length == 1)
                        {
                            s_DownloadManagerDownloadMethod = m;
                            break;
                        }
                    }
                    s_DownloadManagerGetOpMethod = s_AssetStoreDownloadManagerType.GetMethod("GetDownloadOperation", AnyInstance, null, new[] { typeof(string) }, null);
                    s_DownloadOpsField = FindFieldInHierarchy(s_AssetStoreDownloadManagerType, "m_DownloadOperations", isStatic: false);
                    s_PauseDownloadMethod = FindSingleParamMethod(s_AssetStoreDownloadManagerType, "PauseDownload");
                    s_ResumeDownloadMethod = FindSingleParamMethod(s_AssetStoreDownloadManagerType, "ResumeDownload");
                    s_AbortDownloadMethod = FindSingleParamMethod(s_AssetStoreDownloadManagerType, "AbortDownload");
                    s_AbortAllDownloadsMethod = s_AssetStoreDownloadManagerType.GetMethod("AbortAllDownloads", AnyInstance, null, Type.EmptyTypes, null);
                }

                if (s_AssetStoreCallQueueType != null)
                {
                    s_AddToFetchDetailsQueueMethod = s_AssetStoreCallQueueType.GetMethod("AddToFetchDetailsQueue", AnyInstance, null, new[] { typeof(string) }, null);
                }

                if (PackageItemType != null)
                {
                    s_PackageItemPackageProp = FindPropertyInHierarchy(PackageItemType, "package", isStatic: false);
                    s_PackageItemTargetVersionProp = FindPropertyInHierarchy(PackageItemType, "targetVersion", isStatic: false);
                    s_PackageItemSelectedVersionProp = FindPropertyInHierarchy(PackageItemType, "selectedVersion", isStatic: false);
                }
            }
            catch
            {
                // 内部 API が異なる Unity バージョンでもサイレントに動作継続する
            }
        }

        private static void OnBeforeShutdown()
        {
            FlushPublisherCache();
        }

        private static object ResolveService(Type serviceType, string fallbackFieldName)
        {
            EnsureInitialized();
            if (s_ServicesContainerType == null || serviceType == null) return null;

            try
            {
                object sc = s_ServicesInstanceProp?.GetValue(null) ?? s_ServicesInstanceField?.GetValue(null);
                if (sc == null) return null;

                if (s_ServicesResolveMethod != null)
                {
                    if (!s_ClosedResolveMethodCache.TryGetValue(serviceType, out MethodInfo closed))
                    {
                        closed = s_ServicesResolveMethod.MakeGenericMethod(serviceType);
                        s_ClosedResolveMethodCache[serviceType] = closed;
                    }
                    if (closed != null)
                    {
                        object resolved = closed.Invoke(sc, null);
                        if (resolved != null) return resolved;
                    }
                }

                if (!string.IsNullOrEmpty(fallbackFieldName))
                {
                    if (!s_ServiceFallbackFieldCache.TryGetValue(fallbackFieldName, out FieldInfo f))
                    {
                        f = FindFieldInHierarchy(s_ServicesContainerType, fallbackFieldName, isStatic: false);
                        s_ServiceFallbackFieldCache[fallbackFieldName] = f;
                    }
                    if (f != null) return f.GetValue(sc);
                }
            }
            catch
            {
            }

            return null;
        }

        public static bool TryExtractPackageUniqueId(VisualElement packageItemElement, out string uniqueId)
        {
            uniqueId = string.Empty;
            if (packageItemElement == null) return false;
            EnsureInitialized();
            if (PackageItemType == null || !PackageItemType.IsInstanceOfType(packageItemElement)) return false;

            try
            {
                object pkg = s_PackageItemPackageProp?.GetValue(packageItemElement);
                if (pkg == null) return false;
                var pAcc = GetPackageAccessors(pkg.GetType());
                uniqueId = pAcc.UniqueId?.GetValue(pkg) as string ?? string.Empty;
                return !string.IsNullOrEmpty(uniqueId);
            }
            catch
            {
                return false;
            }
        }

        public static bool IsPackageItem(VisualElement element)
        {
            if (element == null) return false;
            EnsureInitialized();
            return PackageItemType != null && PackageItemType.IsInstanceOfType(element);
        }

        public static bool TryExtractPackageData(VisualElement packageItemElement, out PackageEntryData data)
        {
            data = default;
            EnsureInitialized();
            if (packageItemElement == null || PackageItemType == null || !PackageItemType.IsInstanceOfType(packageItemElement))
            {
                return false;
            }

            try
            {
                object pkg = s_PackageItemPackageProp?.GetValue(packageItemElement);
                if (pkg == null) return false;

                var pAcc = GetPackageAccessors(pkg.GetType());
                data.UniqueId = pAcc.UniqueId?.GetValue(pkg) as string ?? string.Empty;
                data.Name = pAcc.Name?.GetValue(pkg) as string ?? string.Empty;
                data.DisplayName = pAcc.DisplayName?.GetValue(pkg) as string ?? string.Empty;
                data.PublisherName = pAcc.PublisherName?.GetValue(pkg) as string ?? string.Empty;

                // Unity 2022.3: package.productId / package.images
                // Unity 6+:     package.product.id / package.product.images
                object rawProductId = pAcc.ProductId?.GetValue(pkg);
                object rawImages = pAcc.Images?.GetValue(pkg);

                if (pAcc.Product != null)
                {
                    object product = pAcc.Product.GetValue(pkg);
                    if (product != null)
                    {
                        var prodAcc = GetProductAccessors(product.GetType());
                        if (rawProductId == null) rawProductId = prodAcc.Id?.GetValue(product);
                        if (rawImages == null) rawImages = prodAcc.Images?.GetValue(product);
                    }
                }

                data.ProductId = ParseLong(rawProductId);
                if (data.ProductId <= 0 && long.TryParse(data.UniqueId, out long parsedUid) && parsedUid > 0)
                {
                    data.ProductId = parsedUid;
                }

                if (rawImages is IEnumerable imagesEnumerable)
                {
                    ExtractBestImageUrl(imagesEnumerable, out data.RawImageUrl, out data.NormalizedImageUrl);
                }

                // AssetStoreCache に既に ProductInfo があればそこから画像 URL を補完する
                if (string.IsNullOrEmpty(data.RawImageUrl) && data.ProductId > 0)
                {
                    object cachedProductInfo = TryGetCachedProductInfo(data.ProductId.ToString());
                    if (cachedProductInfo != null)
                    {
                        var imgField = FindFieldInHierarchy(cachedProductInfo.GetType(), "images", isStatic: false);
                        var imgProp = FindPropertyInHierarchy(cachedProductInfo.GetType(), "images", isStatic: false);
                        object cachedImages = imgField?.GetValue(cachedProductInfo) ?? imgProp?.GetValue(cachedProductInfo);
                        if (cachedImages is IEnumerable cachedEnum)
                        {
                            ExtractBestImageUrl(cachedEnum, out data.RawImageUrl, out data.NormalizedImageUrl);
                        }
                    }
                }

                object ver = s_PackageItemTargetVersionProp?.GetValue(packageItemElement)
                    ?? s_PackageItemSelectedVersionProp?.GetValue(packageItemElement);
                if (ver != null)
                {
                    var vAcc = GetVersionAccessors(ver.GetType());
                    if (string.IsNullOrEmpty(data.DisplayName))
                    {
                        data.DisplayName = vAcc.DisplayName?.GetValue(ver) as string ?? string.Empty;
                    }
                    data.VersionString = vAcc.VersionString?.GetValue(ver) as string ?? string.Empty;
                    if (string.IsNullOrEmpty(data.PublisherName))
                    {
                        data.PublisherName = vAcc.Author?.GetValue(ver) as string ?? string.Empty;
                    }
                    data.LocalPath = (vAcc.ResolvedPath?.GetValue(ver) as string)
                        ?? (vAcc.ResolvedPathField?.GetValue(ver) as string)
                        ?? (vAcc.LocalPath?.GetValue(ver) as string)
                        ?? (vAcc.SourcePath?.GetValue(ver) as string)
                        ?? string.Empty;
                }

                if (string.IsNullOrEmpty(data.DisplayName))
                {
                    data.DisplayName = !string.IsNullOrEmpty(data.Name) ? data.Name : data.UniqueId;
                }

                return !string.IsNullOrEmpty(data.UniqueId) || !string.IsNullOrEmpty(data.Name);
            }
            catch
            {
                return false;
            }
        }

        public static Texture2D TryLoadCachedAssetStoreImage(long productId, string rawUrl)
        {
            if (productId <= 0 || string.IsNullOrEmpty(rawUrl)) return null;
            EnsureInitialized();
            if (s_LoadImageMethod == null) return null;

            try
            {
                object cache = ResolveService(s_AssetStoreCacheType, "m_AssetStoreCache");
                if (cache == null) return null;
                return s_LoadImageMethod.Invoke(cache, new object[] { productId, rawUrl }) as Texture2D;
            }
            catch
            {
                return null;
            }
        }

        private static object TryGetCachedProductInfo(string productIdString)
        {
            if (string.IsNullOrEmpty(productIdString) || s_GetProductInfoMethod == null) return null;
            try
            {
                object cache = ResolveService(s_AssetStoreCacheType, "m_AssetStoreCache");
                if (cache == null) return null;
                return s_GetProductInfoMethod.Invoke(cache, new object[] { productIdString });
            }
            catch
            {
                return null;
            }
        }

        public static bool TryDownloadAssetStoreImage(long productId, string rawUrl, Action<long, Texture2D> onDone)
        {
            if (productId <= 0 || string.IsNullOrEmpty(rawUrl) || onDone == null) return false;
            EnsureInitialized();
            if (s_DownloadImageAsyncMethod == null) return false;

            try
            {
                object cache = ResolveService(s_AssetStoreCacheType, "m_AssetStoreCache");
                if (cache == null) return false;
                s_DownloadImageAsyncMethod.Invoke(cache, new object[] { productId, rawUrl, onDone });
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static List<SelectedImportCandidate> GetMultiSelectedAssetStoreCandidates()
        {
            var result = new List<SelectedImportCandidate>();
            EnsureInitialized();
            if (s_PageManagerGetSelectionMethod == null || s_PackageDatabaseGetPackageMethod == null) return result;

            try
            {
                object pageManager = ResolveService(s_PageManagerType, "m_PageManager");
                object db = ResolveService(s_PackageDatabaseType, "m_PackageDatabase");
                if (pageManager == null || db == null) return result;

                object selection = s_PageManagerGetSelectionMethod.Invoke(pageManager, null);
                if (!(selection is IEnumerable pairs)) return result;

                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (object pair in pairs)
                {
                    if (pair == null) continue;
                    Type pt = pair.GetType();
                    string uniqueId = (FindFieldInHierarchy(pt, "packageUniqueId", isStatic: false)?.GetValue(pair) as string)
                        ?? (FindPropertyInHierarchy(pt, "packageUniqueId", isStatic: false)?.GetValue(pair) as string);
                    if (string.IsNullOrEmpty(uniqueId) || !seen.Add(uniqueId)) continue;

                    object pkg = s_PackageDatabaseGetPackageMethod.Invoke(db, new object[] { uniqueId });
                    if (pkg == null) continue;

                    var pAcc = GetPackageAccessors(pkg.GetType());
                    string displayName = pAcc.DisplayName?.GetValue(pkg) as string;
                    if (string.IsNullOrEmpty(displayName))
                    {
                        displayName = pAcc.Name?.GetValue(pkg) as string ?? uniqueId;
                    }

                    object rawProductId = pAcc.ProductId?.GetValue(pkg);
                    if (rawProductId == null && pAcc.Product != null)
                    {
                        object product = pAcc.Product.GetValue(pkg);
                        if (product != null)
                        {
                            rawProductId = GetProductAccessors(product.GetType()).Id?.GetValue(product);
                        }
                    }

                    long productId = ParseLong(rawProductId);
                    if (productId <= 0 && long.TryParse(uniqueId, out long parsedUid) && parsedUid > 0)
                    {
                        productId = parsedUid;
                    }

                    string productIdStr = productId > 0 ? productId.ToString() : string.Empty;
                    string localPath = !string.IsNullOrEmpty(productIdStr) ? TryGetAssetStoreLocalPath(productIdStr) : string.Empty;

                    if (string.IsNullOrEmpty(localPath))
                    {
                        // Fallback: check primary version's localPath
                        var versionsProp = FindPropertyInHierarchy(pkg.GetType(), "versions", isStatic: false);
                        object versions = versionsProp?.GetValue(pkg);
                        if (versions != null)
                        {
                            object primaryVer = FindPropertyInHierarchy(versions.GetType(), "primary", isStatic: false)?.GetValue(versions);
                            if (primaryVer != null)
                            {
                                string verLocal = FindPropertyInHierarchy(primaryVer.GetType(), "localPath", isStatic: false)?.GetValue(primaryVer) as string;
                                if (!string.IsNullOrEmpty(verLocal) && verLocal.EndsWith(".unitypackage", StringComparison.OrdinalIgnoreCase))
                                {
                                    localPath = verLocal;
                                }
                            }
                        }
                    }

                    bool isDownloaded = !string.IsNullOrEmpty(localPath) && File.Exists(localPath);
                    bool canDownload = productId > 0;
                    if (!isDownloaded && !canDownload) continue;

                    result.Add(new SelectedImportCandidate
                    {
                        UniqueId = uniqueId,
                        ProductId = productIdStr,
                        DisplayName = displayName,
                        LocalPath = isDownloaded ? localPath : string.Empty,
                        IsDownloaded = isDownloaded,
                        CanDownload = canDownload
                    });
                }
            }
            catch
            {
            }

            return result;
        }

        public static string TryGetAssetStoreLocalPath(string productIdString)
        {
            if (string.IsNullOrEmpty(productIdString)) return string.Empty;
            EnsureInitialized();
            if (s_GetLocalInfoMethod == null) return string.Empty;

            try
            {
                object cache = ResolveService(s_AssetStoreCacheType, "m_AssetStoreCache");
                if (cache == null) return string.Empty;

                object localInfo = s_GetLocalInfoMethod.Invoke(cache, new object[] { productIdString });
                if (localInfo == null) return string.Empty;

                Type lt = localInfo.GetType();
                string path = (FindFieldInHierarchy(lt, "packagePath", isStatic: false)?.GetValue(localInfo) as string)
                    ?? (FindPropertyInHierarchy(lt, "packagePath", isStatic: false)?.GetValue(localInfo) as string);
                return path ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        public static bool TryStartPackageDownload(string packageUniqueId)
        {
            if (string.IsNullOrEmpty(packageUniqueId)) return false;
            EnsureInitialized();
            if (s_PackageDatabaseGetPackageMethod == null) return false;

            try
            {
                object db = ResolveService(s_PackageDatabaseType, "m_PackageDatabase");
                if (db == null) return false;

                object pkg = s_PackageDatabaseGetPackageMethod.Invoke(db, new object[] { packageUniqueId });
                if (pkg == null) return false;

                if (s_PackageDatabaseDownloadMethod != null)
                {
                    var ps = s_PackageDatabaseDownloadMethod.GetParameters();
                    if (ps.Length == 1 && ps[0].ParameterType.IsInstanceOfType(pkg))
                    {
                        s_PackageDatabaseDownloadMethod.Invoke(db, new object[] { pkg });
                        return true;
                    }
                }

                if (s_DownloadManagerDownloadMethod != null)
                {
                    object dm = ResolveService(s_AssetStoreDownloadManagerType, "m_AssetStoreDownloadManager");
                    if (dm != null)
                    {
                        var ps = s_DownloadManagerDownloadMethod.GetParameters();
                        if (ps.Length == 1 && ps[0].ParameterType.IsInstanceOfType(pkg))
                        {
                            s_DownloadManagerDownloadMethod.Invoke(dm, new object[] { pkg });
                            return true;
                        }
                    }
                }
            }
            catch
            {
            }

            return false;
        }

        public static void GetDownloadStatus(
            string productIdString,
            out bool isInProgress,
            out bool isPaused,
            out bool isPendingOrDecrypting,
            out float progress01,
            out string errorMessage)
        {
            isInProgress = false;
            isPaused = false;
            isPendingOrDecrypting = false;
            progress01 = 0f;
            errorMessage = string.Empty;
            if (string.IsNullOrEmpty(productIdString)) return;

            EnsureInitialized();
            if (s_DownloadManagerGetOpMethod == null) return;

            try
            {
                object dm = ResolveService(s_AssetStoreDownloadManagerType, "m_AssetStoreDownloadManager");
                if (dm == null) return;

                object op = s_DownloadManagerGetOpMethod.Invoke(dm, new object[] { productIdString });
                if (op == null) return;

                Type ot = op.GetType();
                object inProgObj = FindPropertyInHierarchy(ot, "isInProgress", isStatic: false)?.GetValue(op);
                if (inProgObj is bool b) isInProgress = b;

                object pausedObj = FindPropertyInHierarchy(ot, "isInPause", isStatic: false)?.GetValue(op);
                if (pausedObj is bool pa) isPaused = pa;

                string stateName = FindPropertyInHierarchy(ot, "state", isStatic: false)?.GetValue(op)?.ToString() ?? string.Empty;
                if (!string.IsNullOrEmpty(stateName))
                {
                    if (stateName.IndexOf("Pause", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        isPaused = true;
                    }
                    else if (stateName.IndexOf("Download", StringComparison.OrdinalIgnoreCase) >= 0
                        || stateName.IndexOf("Decrypt", StringComparison.OrdinalIgnoreCase) >= 0
                        || stateName.IndexOf("Resume", StringComparison.OrdinalIgnoreCase) >= 0
                        || stateName.IndexOf("Request", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        isPendingOrDecrypting = true;
                    }
                }

                object progObj = FindPropertyInHierarchy(ot, "progressPercentage", isStatic: false)?.GetValue(op);
                if (progObj is float f) progress01 = f;
                else if (progObj is double d) progress01 = (float)d;
                if (progress01 > 1.001f) progress01 /= 100f;
                progress01 = Mathf.Clamp01(progress01);

                errorMessage = FindPropertyInHierarchy(ot, "errorMessage", isStatic: false)?.GetValue(op) as string ?? string.Empty;
            }
            catch
            {
            }
        }

        public static List<DownloadQueueEntry> GetActiveDownloadQueue()
        {
            var list = new List<DownloadQueueEntry>();
            EnsureInitialized();
            if (s_DownloadOpsField == null) return list;

            try
            {
                object dm = ResolveService(s_AssetStoreDownloadManagerType, "m_AssetStoreDownloadManager");
                if (dm == null) return list;

                object opsObj = s_DownloadOpsField.GetValue(dm);
                if (opsObj == null) return list;

                var rawOps = new List<object>();
                if (opsObj is IDictionary dict)
                {
                    foreach (DictionaryEntry de in dict)
                    {
                        if (de.Value != null) rawOps.Add(de.Value);
                    }
                }
                else if (opsObj is IEnumerable en)
                {
                    foreach (object item in en)
                    {
                        if (item != null) rawOps.Add(item);
                    }
                }

                for (int i = 0; i < rawOps.Count; i++)
                {
                    object op = rawOps[i];
                    Type ot = op.GetType();

                    bool isInProgress = FindPropertyInHierarchy(ot, "isInProgress", isStatic: false)?.GetValue(op) is bool p && p;
                    bool isPaused = FindPropertyInHierarchy(ot, "isInPause", isStatic: false)?.GetValue(op) is bool pa && pa;
                    string stateName = FindPropertyInHierarchy(ot, "state", isStatic: false)?.GetValue(op)?.ToString() ?? string.Empty;

                    bool isActiveState = isInProgress || isPaused
                        || stateName.IndexOf("Download", StringComparison.OrdinalIgnoreCase) >= 0
                        || stateName.IndexOf("Decrypt", StringComparison.OrdinalIgnoreCase) >= 0
                        || stateName.IndexOf("Pause", StringComparison.OrdinalIgnoreCase) >= 0
                        || stateName.IndexOf("Resume", StringComparison.OrdinalIgnoreCase) >= 0;

                    if (!isActiveState) continue;

                    string uid = FindPropertyInHierarchy(ot, "packageUniqueId", isStatic: false)?.GetValue(op) as string ?? string.Empty;
                    object rawPid = FindFieldInHierarchy(ot, "m_ProductId", isStatic: false)?.GetValue(op);
                    string pid = rawPid != null ? rawPid.ToString() : uid;
                    if (string.IsNullOrEmpty(uid)) uid = pid;

                    float prog = 0f;
                    object progObj = FindPropertyInHierarchy(ot, "progressPercentage", isStatic: false)?.GetValue(op);
                    if (progObj is float f) prog = f;
                    else if (progObj is double d) prog = (float)d;
                    if (prog > 1.001f) prog /= 100f;
                    prog = Mathf.Clamp01(prog);

                    long dlBytes = ParseLong(FindFieldInHierarchy(ot, "m_DownloadedBytes", isStatic: false)?.GetValue(op));
                    long totalBytes = ParseLong(FindFieldInHierarchy(ot, "m_TotalBytes", isStatic: false)?.GetValue(op));
                    string err = FindPropertyInHierarchy(ot, "errorMessage", isStatic: false)?.GetValue(op) as string ?? string.Empty;

                    string displayName = pid;
                    if (TryGetPackageSortInfo(uid, out _, out string resolvedName, out _) && !string.IsNullOrEmpty(resolvedName))
                    {
                        displayName = resolvedName;
                    }

                    list.Add(new DownloadQueueEntry
                    {
                        ProductId = pid,
                        PackageUniqueId = uid,
                        DisplayName = displayName,
                        StateName = string.IsNullOrEmpty(stateName) ? (isPaused ? "Paused" : "Downloading") : stateName,
                        Progress01 = prog,
                        DownloadedBytes = dlBytes,
                        TotalBytes = totalBytes,
                        IsInProgress = isInProgress,
                        IsPaused = isPaused,
                        ErrorMessage = err
                    });
                }

                // Active downloading first, then requested/queued, then paused
                list.Sort((a, b) =>
                {
                    int rankA = a.IsPaused ? 2 : (a.Progress01 > 0.001f ? 0 : 1);
                    int rankB = b.IsPaused ? 2 : (b.Progress01 > 0.001f ? 0 : 1);
                    int cmp = rankA.CompareTo(rankB);
                    if (cmp != 0) return cmp;
                    return StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName);
                });
            }
            catch
            {
            }

            return list;
        }

        public static bool TryPauseDownload(string productId)
        {
            EnsureInitialized();
            return InvokeDownloadControl(s_PauseDownloadMethod, productId);
        }

        public static bool TryResumeDownload(string productId)
        {
            EnsureInitialized();
            return InvokeDownloadControl(s_ResumeDownloadMethod, productId);
        }

        public static bool TryAbortDownload(string productId)
        {
            EnsureInitialized();
            return InvokeDownloadControl(s_AbortDownloadMethod, productId);
        }

        public static bool TryAbortAllDownloads()
        {
            EnsureInitialized();
            if (s_AbortAllDownloadsMethod == null) return false;
            try
            {
                object dm = ResolveService(s_AssetStoreDownloadManagerType, "m_AssetStoreDownloadManager");
                if (dm == null) return false;
                s_AbortAllDownloadsMethod.Invoke(dm, null);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool InvokeDownloadControl(MethodInfo method, string productId)
        {
            if (method == null || string.IsNullOrEmpty(productId)) return false;
            try
            {
                object dm = ResolveService(s_AssetStoreDownloadManagerType, "m_AssetStoreDownloadManager");
                if (dm == null) return false;

                var pType = method.GetParameters()[0].ParameterType;
                object arg;
                if (pType == typeof(string))
                {
                    arg = productId;
                }
                else if (pType == typeof(long))
                {
                    if (!long.TryParse(productId, out long parsed)) return false;
                    arg = parsed;
                }
                else if (pType == typeof(int))
                {
                    if (!int.TryParse(productId, out int parsedInt)) return false;
                    arg = parsedInt;
                }
                else
                {
                    return false;
                }
                method.Invoke(dm, new[] { arg });
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static MethodInfo FindSingleParamMethod(Type t, string name)
        {
            MethodInfo longCandidate = null;
            MethodInfo intCandidate = null;
            MethodInfo fallback = null;
            foreach (var m in t.GetMethods(AnyInstance))
            {
                if (m.Name != name) continue;
                var ps = m.GetParameters();
                if (ps.Length != 1) continue;
                Type pt = ps[0].ParameterType;
                if (pt == typeof(string)) return m;
                if (pt == typeof(long) && longCandidate == null) longCandidate = m;
                else if (pt == typeof(int) && intCandidate == null) intCandidate = m;
                else if (fallback == null) fallback = m;
            }
            return longCandidate ?? intCandidate ?? fallback;
        }

        public static void RequestProductDetailsFetch(string packageUniqueId)
        {
            if (string.IsNullOrEmpty(packageUniqueId)) return;
            if (!s_RequestedDetailsIds.Add(packageUniqueId)) return;

            EnsureInitialized();
            if (s_AddToFetchDetailsQueueMethod == null) return;

            try
            {
                object queue = ResolveService(s_AssetStoreCallQueueType, "m_AssetStoreCallQueue");
                if (queue == null) return;
                s_AddToFetchDetailsQueueMethod.Invoke(queue, new object[] { packageUniqueId });
            }
            catch
            {
            }
        }

        public static void ClearRequestedDetails()
        {
            s_RequestedDetailsIds.Clear();
        }

        public static void SubscribePackageEvents(Action onDataUpdated, Action onFiltersChanged = null)
        {
            EnsureInitialized();
            UnsubscribePackageEvents();
            s_OnDataUpdated = onDataUpdated;
            s_OnFiltersChanged = onFiltersChanged;
            if (s_OnDataUpdated == null && s_OnFiltersChanged == null) return;

            try
            {
                object pageManager = ResolveService(s_PageManagerType, "m_PageManager");
                if (pageManager != null)
                {
                    HookEventOrField(pageManager, "onVisualStateChange", isFilterEvent: false);
                    HookEventOrField(pageManager, "onListRebuild", isFilterEvent: false);
                    HookEventOrField(pageManager, "onListUpdate", isFilterEvent: false);
                    HookEventOrField(pageManager, "onSelectionChanged", isFilterEvent: false);
                    if (s_OnFiltersChanged != null)
                    {
                        HookEventOrField(pageManager, "onFiltersChange", isFilterEvent: true);
                    }
                }

                object db = ResolveService(s_PackageDatabaseType, "m_PackageDatabase");
                if (db != null)
                {
                    HookEventOrField(db, "onPackagesChanged", isFilterEvent: false);
                }

                object asc = ResolveService(s_AssetStoreCacheType, "m_AssetStoreCache");
                if (asc != null)
                {
                    HookEventOrField(asc, "onProductInfoChanged", isFilterEvent: false);
                }

                object dm = ResolveService(s_AssetStoreDownloadManagerType, "m_AssetStoreDownloadManager");
                if (dm != null)
                {
                    HookEventOrField(dm, "onDownloadFinalized", isFilterEvent: false);
                    HookEventOrField(dm, "onDownloadPaused", isFilterEvent: false);
                    HookEventOrField(dm, "onDownloadError", isFilterEvent: false);
                }
            }
            catch
            {
            }
        }

        public static void UnsubscribePackageEvents()
        {
            for (int i = 0; i < s_Subscriptions.Count; i++)
            {
                var sub = s_Subscriptions[i];
                try
                {
                    if (sub.EventInfo != null)
                    {
                        sub.EventInfo.RemoveEventHandler(sub.Target, sub.Handler);
                    }
                    else if (sub.DelegateField != null)
                    {
                        var existing = sub.DelegateField.GetValue(sub.Target) as Delegate;
                        if (existing != null)
                        {
                            sub.DelegateField.SetValue(sub.Target, Delegate.Remove(existing, sub.Handler));
                        }
                    }
                }
                catch
                {
                }
            }
            s_Subscriptions.Clear();
            s_OnDataUpdated = null;
            s_OnFiltersChanged = null;
        }

        private static void HookEventOrField(object target, string memberName, bool isFilterEvent)
        {
            if (target == null || string.IsNullOrEmpty(memberName)) return;
            try
            {
                var t = target.GetType();

                var ev = FindEventInHierarchy(t, memberName);
                if (ev != null && ev.EventHandlerType != null)
                {
                    var handler = CreateForwardingDelegate(ev.EventHandlerType, isFilterEvent);
                    if (handler != null)
                    {
                        ev.AddEventHandler(target, handler);
                        s_Subscriptions.Add(new EventSubscription
                        {
                            Target = target,
                            EventInfo = ev,
                            Handler = handler
                        });
                    }
                    return;
                }

                var fld = FindFieldInHierarchy(t, memberName, isStatic: false);
                if (fld != null && typeof(Delegate).IsAssignableFrom(fld.FieldType))
                {
                    var handler = CreateForwardingDelegate(fld.FieldType, isFilterEvent);
                    if (handler != null)
                    {
                        var existing = fld.GetValue(target) as Delegate;
                        fld.SetValue(target, Delegate.Combine(existing, handler));
                        s_Subscriptions.Add(new EventSubscription
                        {
                            Target = target,
                            DelegateField = fld,
                            Handler = handler
                        });
                    }
                }
            }
            catch
            {
            }
        }

        private static Delegate CreateForwardingDelegate(Type delegateType, bool isFilterEvent)
        {
            var invoke = delegateType.GetMethod("Invoke");
            if (invoke == null || invoke.ReturnType != typeof(void)) return null;

            var parameters = invoke.GetParameters();
            for (int i = 0; i < parameters.Length; i++)
            {
                if (parameters[i].ParameterType.IsByRef || parameters[i].ParameterType.IsPointer)
                {
                    return null;
                }
            }

            var selfType = typeof(PackageManagerReflection);

            if (parameters.Length == 0)
            {
                var m = selfType.GetMethod(isFilterEvent ? nameof(OnFilterEvent0) : nameof(OnEvent0), AnyStatic);
                return m != null ? Delegate.CreateDelegate(delegateType, m) : null;
            }
            if (parameters.Length == 1)
            {
                var m = selfType.GetMethod(isFilterEvent ? nameof(OnFilterEvent1) : nameof(OnEvent1), AnyStatic);
                return m != null ? Delegate.CreateDelegate(delegateType, m.MakeGenericMethod(parameters[0].ParameterType)) : null;
            }
            if (parameters.Length == 2)
            {
                var m = selfType.GetMethod(isFilterEvent ? nameof(OnFilterEvent2) : nameof(OnEvent2), AnyStatic);
                return m != null ? Delegate.CreateDelegate(delegateType, m.MakeGenericMethod(parameters[0].ParameterType, parameters[1].ParameterType)) : null;
            }
            if (parameters.Length == 3)
            {
                var m = selfType.GetMethod(isFilterEvent ? nameof(OnFilterEvent3) : nameof(OnEvent3), AnyStatic);
                return m != null ? Delegate.CreateDelegate(delegateType, m.MakeGenericMethod(parameters[0].ParameterType, parameters[1].ParameterType, parameters[2].ParameterType)) : null;
            }
            return null;
        }

        private static void OnEvent0() => s_OnDataUpdated?.Invoke();
        private static void OnEvent1<T1>(T1 _) => s_OnDataUpdated?.Invoke();
        private static void OnEvent2<T1, T2>(T1 _, T2 __) => s_OnDataUpdated?.Invoke();
        private static void OnEvent3<T1, T2, T3>(T1 _, T2 __, T3 ___) => s_OnDataUpdated?.Invoke();
        private static void OnFilterEvent0() => s_OnFiltersChanged?.Invoke();
        private static void OnFilterEvent1<T1>(T1 _) => s_OnFiltersChanged?.Invoke();
        private static void OnFilterEvent2<T1, T2>(T1 _, T2 __) => s_OnFiltersChanged?.Invoke();
        private static void OnFilterEvent3<T1, T2, T3>(T1 _, T2 __, T3 ___) => s_OnFiltersChanged?.Invoke();

        #region Publisher Sort Helpers

        public static ToolbarMenu FindOrderingMenu(VisualElement windowRoot)
        {
            if (windowRoot == null) return null;
            EnsureInitialized();

            try
            {
                if (PackageManagerToolbarType != null && s_ToolbarOrderingMenuProp != null)
                {
                    VisualElement toolbar = FindFirstElementOfType(windowRoot, PackageManagerToolbarType);
                    if (toolbar != null)
                    {
                        var menu = s_ToolbarOrderingMenuProp.GetValue(toolbar) as ToolbarMenu;
                        if (menu != null) return menu;
                    }
                }
            }
            catch
            {
            }

            return windowRoot.Q<ToolbarMenu>("toolbarOrderingMenu");
        }

        public static bool TryGetCurrentUnityOrder(out string orderKey)
        {
            orderKey = string.Empty;
            EnsureInitialized();
            if (s_PageManagerGetCurrentPageMethod == null) return false;

            try
            {
                object pageManager = ResolveService(s_PageManagerType, "m_PageManager");
                if (pageManager == null) return false;

                object page = s_PageManagerGetCurrentPageMethod.Invoke(pageManager, null);
                if (page == null) return false;

                object filters = FindPropertyInHierarchy(page.GetType(), "filters", isStatic: false)?.GetValue(page);
                if (filters == null) return false;

                Type ft = filters.GetType();
                string orderBy = FindPropertyInHierarchy(ft, "orderBy", isStatic: false)?.GetValue(filters) as string ?? string.Empty;
                object revObj = FindFieldInHierarchy(ft, "isReverseOrder", isStatic: false)?.GetValue(filters)
                    ?? FindPropertyInHierarchy(ft, "isReverseOrder", isStatic: false)?.GetValue(filters);
                bool rev = revObj is bool b && b;
                orderKey = orderBy + "|" + rev;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void RequestCurrentPageRebuild()
        {
            EnsureInitialized();
            if (s_PageManagerGetCurrentPageMethod == null) return;

            try
            {
                object pageManager = ResolveService(s_PageManagerType, "m_PageManager");
                if (pageManager == null) return;
                object page = s_PageManagerGetCurrentPageMethod.Invoke(pageManager, null);
                if (page == null) return;

                var rebuild = page.GetType().GetMethod("Rebuild", AnyInstance, null, Type.EmptyTypes, null);
                rebuild?.Invoke(page, null);
            }
            catch
            {
            }
        }

        public static string GetVisualStateUniqueId(object visualState)
        {
            if (visualState == null) return string.Empty;
            EnsureInitialized();
            try
            {
                if (s_VisualStateUniqueIdField != null
                    && s_VisualStateUniqueIdField.DeclaringType != null
                    && s_VisualStateUniqueIdField.DeclaringType.IsInstanceOfType(visualState))
                {
                    return s_VisualStateUniqueIdField.GetValue(visualState) as string ?? string.Empty;
                }
                Type vt = visualState.GetType();
                return (FindFieldInHierarchy(vt, "packageUniqueId", isStatic: false)?.GetValue(visualState) as string)
                    ?? (FindPropertyInHierarchy(vt, "packageUniqueId", isStatic: false)?.GetValue(visualState) as string)
                    ?? (FindPropertyInHierarchy(vt, "uniqueId", isStatic: false)?.GetValue(visualState) as string)
                    ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        public static bool TrySortCurrentPageVisualStates(Comparison<object> comparison)
        {
            if (comparison == null) return false;
            EnsureInitialized();
            if (s_PageManagerGetCurrentPageMethod == null) return false;

            try
            {
                object pageManager = ResolveService(s_PageManagerType, "m_PageManager");
                if (pageManager == null) return false;
                object page = s_PageManagerGetCurrentPageMethod.Invoke(pageManager, null);
                if (page == null) return false;

                object vsList = FindFieldInHierarchy(page.GetType(), "m_VisualStateList", isStatic: false)?.GetValue(page);
                if (vsList == null) return false;

                var orderedField = FindFieldInHierarchy(vsList.GetType(), "m_OrderedVisualStates", isStatic: false);
                if (orderedField == null) return false;

                var list = orderedField.GetValue(vsList) as IList;
                if (list == null || list.Count <= 1) return false;

                if (!SortIListInPlace(list, comparison)) return false;

                var setupLookup = vsList.GetType().GetMethod("SetupLookupTable", AnyInstance, null, Type.EmptyTypes, null);
                setupLookup?.Invoke(vsList, null);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool SortIListInPlace(IList list, Comparison<object> comparison)
        {
            if (list == null || list.Count <= 1 || comparison == null) return false;

            var copy = new List<object>(list.Count);
            for (int i = 0; i < list.Count; i++) copy.Add(list[i]);
            copy.Sort(comparison);

            bool changed = false;
            for (int i = 0; i < list.Count; i++)
            {
                if (!ReferenceEquals(list[i], copy[i]))
                {
                    changed = true;
                    break;
                }
            }
            if (!changed) return false;

            for (int i = 0; i < copy.Count; i++)
            {
                list[i] = copy[i];
            }
            return true;
        }

        public static bool TryGetPackageSortInfo(string packageUniqueId, out string publisherName, out string displayName, out bool needsDetailsFetch)
        {
            publisherName = string.Empty;
            displayName = packageUniqueId ?? string.Empty;
            needsDetailsFetch = false;
            if (string.IsNullOrEmpty(packageUniqueId)) return false;

            EnsureInitialized();
            EnsurePublisherCacheLoaded();

            if (s_PackageDatabaseGetPackageMethod == null) return false;

            try
            {
                object db = ResolveService(s_PackageDatabaseType, "m_PackageDatabase");
                if (db == null) return false;

                object pkg = s_PackageDatabaseGetPackageMethod.Invoke(db, new object[] { packageUniqueId });
                if (pkg == null) return false;

                var pAcc = GetPackageAccessors(pkg.GetType());
                string name = pAcc.Name?.GetValue(pkg) as string ?? string.Empty;
                displayName = pAcc.DisplayName?.GetValue(pkg) as string ?? string.Empty;
                publisherName = pAcc.PublisherName?.GetValue(pkg) as string ?? string.Empty;

                object rawProductId = pAcc.ProductId?.GetValue(pkg);
                if (rawProductId == null && pAcc.Product != null)
                {
                    object product = pAcc.Product.GetValue(pkg);
                    if (product != null)
                    {
                        rawProductId = GetProductAccessors(product.GetType()).Id?.GetValue(product);
                    }
                }
                long productId = ParseLong(rawProductId);
                if (productId <= 0 && long.TryParse(packageUniqueId, out long parsedUid) && parsedUid > 0)
                {
                    productId = parsedUid;
                }
                string productIdStr = productId > 0 ? productId.ToString() : string.Empty;

                if (string.IsNullOrEmpty(publisherName) && !string.IsNullOrEmpty(productIdStr))
                {
                    object cachedProductInfo = TryGetCachedProductInfo(productIdStr);
                    if (cachedProductInfo != null)
                    {
                        var pubField = FindFieldInHierarchy(cachedProductInfo.GetType(), "publisherName", isStatic: false);
                        var pubProp = FindPropertyInHierarchy(cachedProductInfo.GetType(), "publisherName", isStatic: false);
                        publisherName = (pubField?.GetValue(cachedProductInfo) as string)
                            ?? (pubProp?.GetValue(cachedProductInfo) as string)
                            ?? string.Empty;
                    }
                }

                if (string.IsNullOrEmpty(publisherName) && !string.IsNullOrEmpty(productIdStr))
                {
                    if (s_PublisherCache.TryGetValue(productIdStr, out string cachedPub))
                    {
                        publisherName = cachedPub;
                    }
                }

                if (string.IsNullOrEmpty(publisherName) && !string.IsNullOrEmpty(productIdStr))
                {
                    string localPath = TryGetAssetStoreLocalPath(productIdStr);
                    publisherName = ExtractPublisherFromAssetStorePath(localPath);
                }

                if (string.IsNullOrEmpty(publisherName))
                {
                    // UPM package fallback: primary version's author or well-known prefix
                    object versions = FindPropertyInHierarchy(pkg.GetType(), "versions", isStatic: false)?.GetValue(pkg);
                    object primary = versions != null ? FindPropertyInHierarchy(versions.GetType(), "primary", isStatic: false)?.GetValue(versions) : null;
                    if (primary != null)
                    {
                        if (string.IsNullOrEmpty(displayName))
                        {
                            displayName = FindPropertyInHierarchy(primary.GetType(), "displayName", isStatic: false)?.GetValue(primary) as string ?? string.Empty;
                        }
                        publisherName = FindPropertyInHierarchy(primary.GetType(), "author", isStatic: false)?.GetValue(primary) as string ?? string.Empty;
                    }

                    if (string.IsNullOrEmpty(publisherName))
                    {
                        if (name.StartsWith("com.unity.", StringComparison.OrdinalIgnoreCase)) publisherName = "Unity Technologies";
                        else if (name.StartsWith("com.vrchat.", StringComparison.OrdinalIgnoreCase)) publisherName = "VRChat";
                    }
                }

                if (string.IsNullOrEmpty(displayName))
                {
                    displayName = !string.IsNullOrEmpty(name) ? name : packageUniqueId;
                }

                if (!string.IsNullOrEmpty(productIdStr) && !string.IsNullOrEmpty(publisherName)
                    && !string.Equals(publisherName, "Unknown publisher", StringComparison.OrdinalIgnoreCase))
                {
                    RememberPublisher(productIdStr, publisherName);
                }

                needsDetailsFetch = productId > 0 && string.IsNullOrEmpty(publisherName);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string ExtractPublisherFromAssetStorePath(string localPath)
        {
            if (string.IsNullOrEmpty(localPath)) return string.Empty;
            try
            {
                string norm = localPath.Replace('\\', '/');
                const string marker = "Asset Store-5.x/";
                int idx = norm.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                if (idx < 0) return string.Empty;
                int start = idx + marker.Length;
                int slash = norm.IndexOf('/', start);
                if (slash > start)
                {
                    return norm.Substring(start, slash - start).Trim();
                }
            }
            catch
            {
            }
            return string.Empty;
        }

        private static string PublisherCacheFilePath =>
            Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Library", "PackageManagerQOLCache", "publishers.json"));

        private static void EnsurePublisherCacheLoaded()
        {
            if (s_PublisherCacheLoaded) return;
            s_PublisherCacheLoaded = true;

            try
            {
                string path = PublisherCacheFilePath;
                if (!File.Exists(path)) return;
                var data = JsonUtility.FromJson<PublisherCacheData>(File.ReadAllText(path));
                if (data?.Keys == null || data.Values == null) return;
                int count = Mathf.Min(data.Keys.Count, data.Values.Count);
                for (int i = 0; i < count; i++)
                {
                    if (!string.IsNullOrEmpty(data.Keys[i]) && !string.IsNullOrEmpty(data.Values[i]))
                    {
                        s_PublisherCache[data.Keys[i]] = data.Values[i];
                    }
                }
            }
            catch
            {
            }
        }

        private static void RememberPublisher(string productIdStr, string publisherName)
        {
            if (s_PublisherCache.TryGetValue(productIdStr, out string existing)
                && string.Equals(existing, publisherName, StringComparison.Ordinal))
            {
                return;
            }

            s_PublisherCache[productIdStr] = publisherName;
            s_PublisherCacheDirty = true;
            if (!s_PublisherSaveScheduled)
            {
                s_PublisherSaveScheduled = true;
                EditorApplication.delayCall += FlushPublisherCache;
            }
        }

        public static void ClearPublisherCache()
        {
            s_PublisherCache.Clear();
            s_PublisherCacheDirty = false;
            s_PublisherCacheLoaded = false;
        }

        public static void FlushPublisherCache()
        {
            s_PublisherSaveScheduled = false;
            if (!s_PublisherCacheDirty) return;
            s_PublisherCacheDirty = false;

            try
            {
                string path = PublisherCacheFilePath;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var data = new PublisherCacheData();
                foreach (var kv in s_PublisherCache)
                {
                    data.Keys.Add(kv.Key);
                    data.Values.Add(kv.Value);
                }
                string tmpPath = path + ".tmp";
                File.WriteAllText(tmpPath, JsonUtility.ToJson(data));
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
                File.Move(tmpPath, path);
            }
            catch
            {
            }
        }

        #endregion

        public static bool TryExtractSelectedDetailsData(VisualElement windowRoot, out PackageDetailsData data)
        {
            data = default;
            EnsureInitialized();
            if (windowRoot == null) return false;

            try
            {
                object pkg = null;
                object ver = null;

                if (PackageDetailsHeaderType != null)
                {
                    VisualElement header = FindFirstElementOfType(windowRoot, PackageDetailsHeaderType);
                    if (header != null)
                    {
                        pkg = s_HeaderPackageField?.GetValue(header);
                        ver = s_HeaderVersionField?.GetValue(header);
                    }
                }

                if (ver == null && PackageDetailsTabViewType != null)
                {
                    VisualElement tabView = FindFirstElementOfType(windowRoot, PackageDetailsTabViewType);
                    if (tabView != null)
                    {
                        ver = s_TabViewVersionField?.GetValue(tabView);
                    }
                }

                if (pkg == null && ver != null)
                {
                    var pkgProp = FindPropertyInHierarchy(ver.GetType(), "package", isStatic: false);
                    pkg = pkgProp?.GetValue(ver);
                }

                if (pkg == null && ver == null) return false;

                if (pkg != null)
                {
                    var pAcc = GetPackageAccessors(pkg.GetType());
                    data.UniqueId = pAcc.UniqueId?.GetValue(pkg) as string ?? string.Empty;
                    data.PackageName = pAcc.Name?.GetValue(pkg) as string ?? string.Empty;
                    data.DisplayName = pAcc.DisplayName?.GetValue(pkg) as string ?? string.Empty;
                    data.Description = FindPropertyInHierarchy(pkg.GetType(), "productDescription", isStatic: false)?.GetValue(pkg) as string ?? string.Empty;
                    data.ReleaseNotes = FindPropertyInHierarchy(pkg.GetType(), "latestReleaseNotes", isStatic: false)?.GetValue(pkg) as string ?? string.Empty;

                    object rawProductId = pAcc.ProductId?.GetValue(pkg);
                    object rawImages = pAcc.Images?.GetValue(pkg);

                    if (pAcc.Product != null)
                    {
                        object product = pAcc.Product.GetValue(pkg);
                        if (product != null)
                        {
                            var prodAcc = GetProductAccessors(product.GetType());
                            if (rawProductId == null) rawProductId = prodAcc.Id?.GetValue(product);
                            if (rawImages == null) rawImages = prodAcc.Images?.GetValue(product);
                            if (string.IsNullOrEmpty(data.Description))
                            {
                                data.Description = FindPropertyInHierarchy(product.GetType(), "description", isStatic: false)?.GetValue(product) as string ?? string.Empty;
                            }
                        }
                    }

                    data.ProductId = ParseLong(rawProductId);
                    if (data.ProductId <= 0 && long.TryParse(data.UniqueId, out long parsedUid) && parsedUid > 0)
                    {
                        data.ProductId = parsedUid;
                    }

                    if (rawImages is IEnumerable imagesEnum)
                    {
                        ExtractHeroImageUrl(
                            imagesEnum,
                            out data.HeroRawImageUrl,
                            out data.HeroNormalizedImageUrl,
                            out data.HeroFallbackRawImageUrl,
                            out data.HeroFallbackNormalizedImageUrl);
                    }

                    if (data.ProductId > 0)
                    {
                        object cachedProductInfo = TryGetCachedProductInfo(data.ProductId.ToString());
                        if (cachedProductInfo != null)
                        {
                            Type cpiType = cachedProductInfo.GetType();
                            if (string.IsNullOrEmpty(data.HeroRawImageUrl))
                            {
                                var imgField = FindFieldInHierarchy(cpiType, "images", isStatic: false);
                                var imgProp = FindPropertyInHierarchy(cpiType, "images", isStatic: false);
                                object cachedImages = imgField?.GetValue(cachedProductInfo) ?? imgProp?.GetValue(cachedProductInfo);
                                if (cachedImages is IEnumerable cachedEnum)
                                {
                                    ExtractHeroImageUrl(
                                        cachedEnum,
                                        out data.HeroRawImageUrl,
                                        out data.HeroNormalizedImageUrl,
                                        out data.HeroFallbackRawImageUrl,
                                        out data.HeroFallbackNormalizedImageUrl);
                                }
                            }

                            if (string.IsNullOrEmpty(data.Description))
                            {
                                data.Description = (FindFieldInHierarchy(cpiType, "description", isStatic: false)?.GetValue(cachedProductInfo) as string)
                                    ?? (FindPropertyInHierarchy(cpiType, "description", isStatic: false)?.GetValue(cachedProductInfo) as string)
                                    ?? string.Empty;
                            }
                            if (string.IsNullOrEmpty(data.Category))
                            {
                                data.Category = (FindFieldInHierarchy(cpiType, "category", isStatic: false)?.GetValue(cachedProductInfo) as string)
                                    ?? (FindPropertyInHierarchy(cpiType, "category", isStatic: false)?.GetValue(cachedProductInfo) as string)
                                    ?? string.Empty;
                            }
                            if (string.IsNullOrEmpty(data.ReleaseNotes))
                            {
                                data.ReleaseNotes = (FindFieldInHierarchy(cpiType, "publishNotes", isStatic: false)?.GetValue(cachedProductInfo) as string)
                                    ?? (FindPropertyInHierarchy(cpiType, "publishNotes", isStatic: false)?.GetValue(cachedProductInfo) as string)
                                    ?? string.Empty;
                            }
                        }
                    }
                }

                if (ver != null)
                {
                    Type vt = ver.GetType();
                    if (string.IsNullOrEmpty(data.Category))
                    {
                        data.Category = FindPropertyInHierarchy(vt, "category", isStatic: false)?.GetValue(ver) as string ?? string.Empty;
                    }
                    if (string.IsNullOrEmpty(data.Description))
                    {
                        data.Description = FindPropertyInHierarchy(vt, "description", isStatic: false)?.GetValue(ver) as string ?? string.Empty;
                    }

                    object depsObj = FindPropertyInHierarchy(vt, "dependencies", isStatic: false)?.GetValue(ver);
                    if (depsObj is IEnumerable depsEnum)
                    {
                        var deps = new List<string>();
                        foreach (object dep in depsEnum)
                        {
                            if (dep == null) continue;
                            Type dt = dep.GetType();
                            string depName = (FindFieldInHierarchy(dt, "name", isStatic: false)?.GetValue(dep) as string)
                                ?? (FindPropertyInHierarchy(dt, "name", isStatic: false)?.GetValue(dep) as string);
                            if (!string.IsNullOrEmpty(depName)) deps.Add(depName);
                        }
                        if (deps.Count > 0) data.Dependencies = deps;
                    }

                    var supVerProp = FindPropertyInHierarchy(vt, "supportedVersion", isStatic: false);
                    object supVer = supVerProp?.GetValue(ver);
                    if (supVer != null)
                    {
                        data.MinSupportedUnityVersion = supVer.ToString();
                    }

                    var supVersProp = FindPropertyInHierarchy(vt, "supportedVersions", isStatic: false);
                    object supVers = supVersProp?.GetValue(ver);
                    if (supVers is IEnumerable supVersEnum)
                    {
                        var list = new List<string>();
                        foreach (object item in supVersEnum)
                        {
                            if (item == null) continue;
                            string s = item.ToString();
                            if (!string.IsNullOrEmpty(s)) list.Add(s);
                        }
                        if (list.Count > 0)
                        {
                            data.SupportedUnityVersions = list;
                        }
                    }
                }

                return !string.IsNullOrEmpty(data.UniqueId) || !string.IsNullOrEmpty(data.HeroRawImageUrl)
                    || !string.IsNullOrEmpty(data.MinSupportedUnityVersion) || (data.SupportedUnityVersions != null && data.SupportedUnityVersions.Count > 0);
            }
            catch
            {
                return false;
            }
        }

        public static void TrySelectDetailsTab(VisualElement windowRoot, string tabId)
        {
            if (windowRoot == null || string.IsNullOrEmpty(tabId)) return;
            EnsureInitialized();
            if (PackageDetailsTabViewType == null || s_TabViewSelectTabMethod == null) return;

            try
            {
                VisualElement tabView = FindFirstElementOfType(windowRoot, PackageDetailsTabViewType);
                if (tabView != null)
                {
                    s_TabViewSelectTabMethod.Invoke(tabView, new object[] { tabId });
                }
            }
            catch
            {
            }
        }

        private static VisualElement FindFirstElementOfType(VisualElement root, Type targetType)
        {
            VisualElement found = null;
            root.Query<VisualElement>().ForEach(ve =>
            {
                if (found == null && targetType.IsInstanceOfType(ve))
                {
                    found = ve;
                }
            });
            return found;
        }

        private static void ExtractHeroImageUrl(
            IEnumerable images,
            out string rawUrl,
            out string normalizedUrl,
            out string fallbackRawUrl,
            out string fallbackNormalizedUrl)
        {
            rawUrl = string.Empty;
            normalizedUrl = string.Empty;
            fallbackRawUrl = string.Empty;
            fallbackNormalizedUrl = string.Empty;

            string mainUrl = string.Empty;
            string mainThumb = string.Empty;
            string screenshotUrl = string.Empty;
            string screenshotThumb = string.Empty;
            string otherThumb = string.Empty;

            foreach (object img in images)
            {
                if (img == null) continue;
                var acc = GetImageAccessors(img.GetType());
                string url = (acc.UrlField?.GetValue(img) as string) ?? (acc.UrlProp?.GetValue(img) as string);
                string thumb = (acc.ThumbnailUrlField?.GetValue(img) as string) ?? (acc.ThumbnailUrlProp?.GetValue(img) as string);

                object imgType = acc.TypeField?.GetValue(img) ?? acc.TypeProp?.GetValue(img);
                string typeName = imgType != null ? imgType.ToString() : string.Empty;
                bool isMain = string.Equals(typeName, "Main", StringComparison.OrdinalIgnoreCase)
                    || (imgType != null && SafeToInt(imgType) == 0);
                bool isScreenshot = string.Equals(typeName, "Screenshot", StringComparison.OrdinalIgnoreCase)
                    || (imgType != null && SafeToInt(imgType) == 1);

                bool validUrl = IsValidImageUrl(url);
                bool validThumb = IsValidImageUrl(thumb);

                if (isMain)
                {
                    if (string.IsNullOrEmpty(mainUrl) && validUrl) mainUrl = url;
                    if (string.IsNullOrEmpty(mainThumb) && validThumb) mainThumb = thumb;
                }
                else if (isScreenshot)
                {
                    if (string.IsNullOrEmpty(screenshotUrl) && validUrl) screenshotUrl = url;
                    if (string.IsNullOrEmpty(screenshotThumb) && validThumb) screenshotThumb = thumb;
                }
                else
                {
                    if (string.IsNullOrEmpty(otherThumb) && validThumb) otherThumb = thumb;
                }
            }

            if (!string.IsNullOrEmpty(mainUrl)) rawUrl = mainUrl;
            else if (!string.IsNullOrEmpty(mainThumb)) rawUrl = mainThumb;
            else if (!string.IsNullOrEmpty(screenshotUrl)) rawUrl = screenshotUrl;
            else if (!string.IsNullOrEmpty(screenshotThumb)) rawUrl = screenshotThumb;
            else if (!string.IsNullOrEmpty(otherThumb)) rawUrl = otherThumb;

            if (!string.IsNullOrEmpty(rawUrl))
            {
                normalizedUrl = NormalizeUrl(rawUrl);
            }

            string[] fallbacks = { mainThumb, screenshotUrl, screenshotThumb, otherThumb };
            for (int i = 0; i < fallbacks.Length; i++)
            {
                string cand = fallbacks[i];
                if (!string.IsNullOrEmpty(cand) && !string.Equals(cand, rawUrl, StringComparison.Ordinal))
                {
                    fallbackRawUrl = cand;
                    fallbackNormalizedUrl = NormalizeUrl(cand);
                    break;
                }
            }
        }

        private static int SafeToInt(object value)
        {
            try { return Convert.ToInt32(value); }
            catch { return -1; }
        }

        private static void ExtractBestImageUrl(IEnumerable images, out string rawUrl, out string normalizedUrl)
        {
            rawUrl = string.Empty;
            normalizedUrl = string.Empty;

            string fallbackRaw = string.Empty;
            foreach (object img in images)
            {
                if (img == null) continue;
                var acc = GetImageAccessors(img.GetType());
                string thumb = (acc.ThumbnailUrlField?.GetValue(img) as string) ?? (acc.ThumbnailUrlProp?.GetValue(img) as string);
                string url = (acc.UrlField?.GetValue(img) as string) ?? (acc.UrlProp?.GetValue(img) as string);
                string candidate = IsValidImageUrl(thumb) ? thumb : (IsValidImageUrl(url) ? url : string.Empty);
                if (string.IsNullOrEmpty(candidate)) continue;

                object imgType = acc.TypeField?.GetValue(img) ?? acc.TypeProp?.GetValue(img);
                bool isMain = imgType != null && (string.Equals(imgType.ToString(), "Main", StringComparison.OrdinalIgnoreCase) || SafeToInt(imgType) == 0);
                if (isMain)
                {
                    rawUrl = candidate;
                    normalizedUrl = NormalizeUrl(candidate);
                    return;
                }

                if (string.IsNullOrEmpty(fallbackRaw))
                {
                    fallbackRaw = candidate;
                }
            }

            if (!string.IsNullOrEmpty(fallbackRaw))
            {
                rawUrl = fallbackRaw;
                normalizedUrl = NormalizeUrl(fallbackRaw);
            }
        }

        public static bool IsValidImageUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            string norm = NormalizeUrl(url);
            if (!Uri.TryCreate(norm, UriKind.Absolute, out Uri uri)) return false;
            if (!string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return !string.IsNullOrEmpty(uri.Host) && uri.AbsolutePath.Length > 1;
        }

        public static string NormalizeUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return string.Empty;
            string trimmed = url.Trim();
            if (trimmed.IndexOf("//d2ujflorbtfzji.cloudfront.net/", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                trimmed = trimmed.Replace("//d2ujflorbtfzji.cloudfront.net/", "//assetstorev1-prd-cdn.unity3d.com/");
            }
            if (trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                return "https:" + trimmed;
            }
            if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                return "https://" + trimmed.Substring(7);
            }
            return trimmed;
        }

        private static PropertyInfo FindPropertyInHierarchy(Type type, string name, bool isStatic)
        {
            if (type == null || string.IsNullOrEmpty(name)) return null;
            var key = (type, name, isStatic);
            if (s_PropertyLookupCache.TryGetValue(key, out PropertyInfo cached))
            {
                return cached;
            }

            BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly
                | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
            PropertyInfo found = null;
            for (Type cur = type; cur != null; cur = cur.BaseType)
            {
                var p = cur.GetProperty(name, flags);
                if (p != null)
                {
                    found = p;
                    break;
                }
            }
            s_PropertyLookupCache[key] = found;
            return found;
        }

        private static FieldInfo FindFieldInHierarchy(Type type, string name, bool isStatic)
        {
            if (type == null || string.IsNullOrEmpty(name)) return null;
            var key = (type, name, isStatic);
            if (s_FieldLookupCache.TryGetValue(key, out FieldInfo cached))
            {
                return cached;
            }

            BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly
                | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
            FieldInfo found = null;
            for (Type cur = type; cur != null; cur = cur.BaseType)
            {
                var f = cur.GetField(name, flags);
                if (f != null)
                {
                    found = f;
                    break;
                }
            }
            s_FieldLookupCache[key] = found;
            return found;
        }

        private static EventInfo FindEventInHierarchy(Type type, string name)
        {
            if (type == null || string.IsNullOrEmpty(name)) return null;
            var key = (type, name);
            if (s_EventLookupCache.TryGetValue(key, out EventInfo cached))
            {
                return cached;
            }

            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            EventInfo found = null;
            for (Type cur = type; cur != null; cur = cur.BaseType)
            {
                var ev = cur.GetEvent(name, flags);
                if (ev != null)
                {
                    found = ev;
                    break;
                }
            }
            s_EventLookupCache[key] = found;
            return found;
        }

        private static long ParseLong(object value)
        {
            if (value == null) return 0;
            if (value is long l) return l;
            if (value is int i) return i;
            return long.TryParse(value.ToString(), out long parsed) ? parsed : 0;
        }

        private static PackageTypeAccessors GetPackageAccessors(Type t)
        {
            if (!s_PackageAccessors.TryGetValue(t, out var acc))
            {
                acc = new PackageTypeAccessors
                {
                    UniqueId = FindPropertyInHierarchy(t, "uniqueId", isStatic: false),
                    Name = FindPropertyInHierarchy(t, "name", isStatic: false),
                    DisplayName = FindPropertyInHierarchy(t, "displayName", isStatic: false),
                    PublisherName = FindPropertyInHierarchy(t, "publisherName", isStatic: false),
                    ProductId = FindPropertyInHierarchy(t, "productId", isStatic: false),
                    Images = FindPropertyInHierarchy(t, "images", isStatic: false),
                    Product = FindPropertyInHierarchy(t, "product", isStatic: false)
                };
                s_PackageAccessors[t] = acc;
            }
            return acc;
        }

        private static ProductTypeAccessors GetProductAccessors(Type t)
        {
            if (!s_ProductAccessors.TryGetValue(t, out var acc))
            {
                acc = new ProductTypeAccessors
                {
                    Id = FindPropertyInHierarchy(t, "id", isStatic: false),
                    Images = FindPropertyInHierarchy(t, "images", isStatic: false)
                };
                s_ProductAccessors[t] = acc;
            }
            return acc;
        }

        private static VersionTypeAccessors GetVersionAccessors(Type t)
        {
            if (!s_VersionAccessors.TryGetValue(t, out var acc))
            {
                acc = new VersionTypeAccessors
                {
                    DisplayName = FindPropertyInHierarchy(t, "displayName", isStatic: false),
                    VersionString = FindPropertyInHierarchy(t, "versionString", isStatic: false),
                    Author = FindPropertyInHierarchy(t, "author", isStatic: false),
                    ResolvedPath = FindPropertyInHierarchy(t, "resolvedPath", isStatic: false),
                    ResolvedPathField = FindFieldInHierarchy(t, "m_ResolvedPath", isStatic: false),
                    LocalPath = FindPropertyInHierarchy(t, "localPath", isStatic: false),
                    SourcePath = FindPropertyInHierarchy(t, "sourcePath", isStatic: false)
                };
                s_VersionAccessors[t] = acc;
            }
            return acc;
        }

        private static ImageTypeAccessors GetImageAccessors(Type t)
        {
            if (!s_ImageAccessors.TryGetValue(t, out var acc))
            {
                acc = new ImageTypeAccessors
                {
                    ThumbnailUrlField = FindFieldInHierarchy(t, "thumbnailUrl", isStatic: false),
                    ThumbnailUrlProp = FindPropertyInHierarchy(t, "thumbnailUrl", isStatic: false),
                    UrlField = FindFieldInHierarchy(t, "url", isStatic: false),
                    UrlProp = FindPropertyInHierarchy(t, "url", isStatic: false),
                    TypeField = FindFieldInHierarchy(t, "type", isStatic: false),
                    TypeProp = FindPropertyInHierarchy(t, "type", isStatic: false)
                };
                s_ImageAccessors[t] = acc;
            }
            return acc;
        }
    }
}
#endif
