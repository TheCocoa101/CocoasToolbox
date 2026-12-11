#if UNITY_EDITOR
// 複数選択パッケージの一括サイレントインポート（Domain Reload 耐性あり・確認ダイアログなし）。
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace PackageManagerQOL
{
    internal enum BulkItemStatus
    {
        Active = 0,
        Queued = 1,
        Done = 2,
        Failed = 3
    }

    internal struct BulkQueueSnapshotItem
    {
        public string DisplayName;
        public string Detail;
        public BulkItemStatus Status;
    }

    [InitializeOnLoad]
    internal static class PackageBulkImporter
    {
        private const string SessionStateKey = "PackageManagerQOL.BulkImportState";

        [Serializable]
        private sealed class BulkImportItem
        {
            public string UniqueId;
            public string ProductId;
            public string DisplayName;
            public string LocalPath;
            public bool AllowDownload;
        }

        [Serializable]
        private sealed class BulkFailedItem
        {
            public BulkImportItem Item;
            public string DisplayName;
            public string Reason;
        }

        [Serializable]
        private sealed class BulkImportState
        {
            public bool Active;
            public bool WasCancelled;
            public int TotalCount;
            public int CompletedCount;
            public int FailedCount;
            public bool HasInFlightImport;
            public BulkImportItem CurrentItem;
            public string CurrentDisplayName;
            public bool HasWaitingDownload;
            public BulkImportItem WaitingDownloadItem;
            public string WaitingDownloadProductId;
            public string WaitingDownloadDisplayName;
            public double WaitingDownloadStartTime;
            public double WaitingDownloadLastActiveTime;
            public bool WaitingDownloadSeenActive;
            public List<BulkImportItem> Queue = new List<BulkImportItem>();
            public List<string> DoneNames = new List<string>();
            public List<BulkFailedItem> FailedItems = new List<BulkFailedItem>();
        }

        private static BulkImportState s_State;
        private static BulkImportState s_LastFinishedState;
        private static bool s_UpdateHooked;
        private static bool s_ImportingNow;
        private static double s_ImportIdleStartTime = -1.0;
        private static double s_NextStepTime;
        private static float s_LastDownloadProgress = -1f;
        private static bool s_WaitingDownloadPaused;

        public static event Action StateChanged;

        static PackageBulkImporter()
        {
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
            LoadState();
            if (IsRunning)
            {
                // Domain Reload 中に進行中だったインポートはスクリプトコンパイルに伴う完了として確定する
                if (s_State.HasInFlightImport)
                {
                    if (!string.IsNullOrEmpty(s_State.CurrentDisplayName))
                    {
                        s_State.CompletedCount++;
                        s_State.DoneNames.Add(s_State.CurrentDisplayName);
                    }
                    s_State.HasInFlightImport = false;
                    s_State.CurrentItem = null;
                    s_State.CurrentDisplayName = string.Empty;
                }

                double now = EditorApplication.timeSinceStartup;
                if (s_State.WaitingDownloadStartTime > now) s_State.WaitingDownloadStartTime = now;
                if (s_State.WaitingDownloadLastActiveTime > now || s_State.WaitingDownloadLastActiveTime <= 0)
                {
                    s_State.WaitingDownloadLastActiveTime = now;
                }

                SaveState();
                s_NextStepTime = now + 0.5;
                HookUpdate();
            }
        }

        private static void OnBeforeAssemblyReload()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
            UnhookImportCallbacks();
            UnhookUpdate();
        }

        public static bool IsRunning => s_State != null && s_State.Active;

        public static bool CanRetryFailed =>
            !IsRunning
            && s_LastFinishedState != null
            && s_LastFinishedState.FailedItems != null
            && s_LastFinishedState.FailedItems.Count > 0;

        public static int LastFailedCount =>
            s_LastFinishedState != null && s_LastFinishedState.FailedItems != null
                ? s_LastFinishedState.FailedItems.Count
                : 0;

        public static int PendingCount
        {
            get
            {
                if (!IsRunning) return 0;
                int count = s_State.Queue != null ? s_State.Queue.Count : 0;
                if (s_ImportingNow || s_State.HasInFlightImport || (s_State.HasWaitingDownload && !string.IsNullOrEmpty(s_State.WaitingDownloadProductId)))
                {
                    count++;
                }
                return count;
            }
        }

        public static List<BulkQueueSnapshotItem> GetQueueSnapshot(out bool isRunning, out int completedCount, out int failedCount, out int totalCount)
        {
            var items = new List<BulkQueueSnapshotItem>();
            BulkImportState src = IsRunning ? s_State : s_LastFinishedState;
            isRunning = IsRunning;

            if (src == null)
            {
                completedCount = 0;
                failedCount = 0;
                totalCount = 0;
                return items;
            }

            completedCount = src.CompletedCount;
            failedCount = src.FailedCount;
            totalCount = src.TotalCount;

            if (isRunning)
            {
                if (src.HasWaitingDownload && !string.IsNullOrEmpty(src.WaitingDownloadProductId))
                {
                    int pct = Mathf.Clamp(Mathf.RoundToInt(s_LastDownloadProgress * 100f), 0, 100);
                    string detail;
                    if (s_WaitingDownloadPaused)
                    {
                        detail = s_LastDownloadProgress >= 0f ? $"Download Paused ({pct}%)" : "Download Paused";
                    }
                    else
                    {
                        detail = s_LastDownloadProgress >= 0f ? $"Downloading ({pct}%)" : "Downloading...";
                    }
                    items.Add(new BulkQueueSnapshotItem
                    {
                        DisplayName = src.WaitingDownloadDisplayName,
                        Detail = detail,
                        Status = BulkItemStatus.Active
                    });
                }
                else if (src.HasInFlightImport && !string.IsNullOrEmpty(src.CurrentDisplayName))
                {
                    items.Add(new BulkQueueSnapshotItem
                    {
                        DisplayName = src.CurrentDisplayName,
                        Detail = "Importing silently...",
                        Status = BulkItemStatus.Active
                    });
                }

                if (src.Queue != null)
                {
                    for (int i = 0; i < src.Queue.Count; i++)
                    {
                        var q = src.Queue[i];
                        items.Add(new BulkQueueSnapshotItem
                        {
                            DisplayName = q.DisplayName,
                            Detail = string.IsNullOrEmpty(q.LocalPath) ? "Queued (Download & Import)" : "Queued (Silent Import)",
                            Status = BulkItemStatus.Queued
                        });
                    }
                }
            }

            if (src.DoneNames != null)
            {
                for (int i = 0; i < src.DoneNames.Count; i++)
                {
                    items.Add(new BulkQueueSnapshotItem
                    {
                        DisplayName = src.DoneNames[i],
                        Detail = "Imported",
                        Status = BulkItemStatus.Done
                    });
                }
            }

            if (src.FailedItems != null)
            {
                for (int i = 0; i < src.FailedItems.Count; i++)
                {
                    var f = src.FailedItems[i];
                    items.Add(new BulkQueueSnapshotItem
                    {
                        DisplayName = !string.IsNullOrEmpty(f.DisplayName) ? f.DisplayName : (f.Item != null ? f.Item.DisplayName : "Unknown"),
                        Detail = !string.IsNullOrEmpty(f.Reason) ? f.Reason : "Failed / Skipped",
                        Status = BulkItemStatus.Failed
                    });
                }
            }

            return items;
        }

        public static void ClearHistory()
        {
            s_LastFinishedState = null;
            StateChanged?.Invoke();
        }

        public static string StatusSummary
        {
            get
            {
                if (!IsRunning) return string.Empty;

                int currentIndex = Mathf.Clamp(s_State.CompletedCount + s_State.FailedCount + 1, 1, Mathf.Max(1, s_State.TotalCount));

                if (s_State.HasWaitingDownload && !string.IsNullOrEmpty(s_State.WaitingDownloadProductId))
                {
                    int pct = Mathf.Clamp(Mathf.RoundToInt(s_LastDownloadProgress * 100f), 0, 100);
                    string pctText = s_LastDownloadProgress >= 0f ? $" ({pct}%)" : string.Empty;
                    string verb = s_WaitingDownloadPaused ? "Paused" : "Downloading";
                    return $"{verb} {currentIndex} / {s_State.TotalCount}{pctText}: {s_State.WaitingDownloadDisplayName}";
                }

                string name = !string.IsNullOrEmpty(s_State.CurrentDisplayName)
                    ? s_State.CurrentDisplayName
                    : (s_State.Queue != null && s_State.Queue.Count > 0 ? s_State.Queue[0].DisplayName : string.Empty);

                return $"Importing {currentIndex} / {s_State.TotalCount}: {name}";
            }
        }

        public static void StartBulkImport(List<SelectedImportCandidate> candidates, bool includeNotDownloaded)
        {
            if (candidates == null || candidates.Count == 0) return;
            if (IsRunning) return;

            var items = new List<BulkImportItem>();
            for (int i = 0; i < candidates.Count; i++)
            {
                var c = candidates[i];
                if (!c.IsDownloaded && (!includeNotDownloaded || !c.CanDownload)) continue;

                items.Add(new BulkImportItem
                {
                    UniqueId = c.UniqueId,
                    ProductId = c.ProductId,
                    DisplayName = c.DisplayName,
                    LocalPath = c.LocalPath,
                    AllowDownload = includeNotDownloaded && c.CanDownload
                });
            }

            StartQueueInternal(items);
        }

        public static void RetryFailed()
        {
            if (!CanRetryFailed) return;

            var retryItems = new List<BulkImportItem>();
            var failed = s_LastFinishedState.FailedItems;
            for (int i = 0; i < failed.Count; i++)
            {
                var item = failed[i].Item;
                if (item == null) continue;
                retryItems.Add(new BulkImportItem
                {
                    UniqueId = item.UniqueId,
                    ProductId = item.ProductId,
                    DisplayName = !string.IsNullOrEmpty(item.DisplayName) ? item.DisplayName : failed[i].DisplayName,
                    LocalPath = item.LocalPath,
                    AllowDownload = item.AllowDownload
                });
            }

            StartQueueInternal(retryItems);
        }

        private static void StartQueueInternal(List<BulkImportItem> items)
        {
            if (items == null || items.Count == 0) return;
            if (IsRunning) return;

            s_LastFinishedState = null;
            s_State = new BulkImportState
            {
                Active = true,
                WasCancelled = false,
                TotalCount = items.Count,
                CompletedCount = 0,
                FailedCount = 0,
                HasInFlightImport = false,
                CurrentItem = null,
                CurrentDisplayName = string.Empty,
                HasWaitingDownload = false,
                WaitingDownloadItem = null,
                WaitingDownloadProductId = string.Empty,
                WaitingDownloadDisplayName = string.Empty,
                WaitingDownloadStartTime = 0,
                WaitingDownloadLastActiveTime = 0,
                WaitingDownloadSeenActive = false,
                Queue = items,
                DoneNames = new List<string>(),
                FailedItems = new List<BulkFailedItem>()
            };

            s_ImportingNow = false;
            s_ImportIdleStartTime = -1.0;
            s_LastDownloadProgress = -1f;
            s_WaitingDownloadPaused = false;
            s_NextStepTime = EditorApplication.timeSinceStartup + 0.05;
            SaveState();
            HookUpdate();
            StateChanged?.Invoke();
        }

        public static void Cancel()
        {
            UnhookImportCallbacks();
            UnhookUpdate();
            s_ImportingNow = false;
            s_ImportIdleStartTime = -1.0;
            s_LastDownloadProgress = -1f;
            s_WaitingDownloadPaused = false;

            if (s_State != null)
            {
                s_State.Active = false;
                s_State.WasCancelled = true;

                if (s_State.HasWaitingDownload && !string.IsNullOrEmpty(s_State.WaitingDownloadDisplayName))
                {
                    RecordFailure(s_State, s_State.WaitingDownloadItem, s_State.WaitingDownloadDisplayName, "Cancelled");
                }
                s_State.HasWaitingDownload = false;
                s_State.WaitingDownloadItem = null;
                s_State.WaitingDownloadProductId = string.Empty;
                s_State.WaitingDownloadDisplayName = string.Empty;

                if (s_State.HasInFlightImport && !string.IsNullOrEmpty(s_State.CurrentDisplayName))
                {
                    RecordFailure(s_State, s_State.CurrentItem, s_State.CurrentDisplayName, "Cancelled");
                }
                s_State.HasInFlightImport = false;
                s_State.CurrentItem = null;
                s_State.CurrentDisplayName = string.Empty;

                if (s_State.Queue != null)
                {
                    for (int i = 0; i < s_State.Queue.Count; i++)
                    {
                        var q = s_State.Queue[i];
                        RecordFailure(s_State, q, q.DisplayName, "Cancelled");
                    }
                    s_State.Queue.Clear();
                }

                s_LastFinishedState = s_State;
            }

            s_State = null;
            SessionState.EraseString(SessionStateKey);
            StateChanged?.Invoke();
        }

        [MenuItem("Tools/Package Manager QOL/Cancel Bulk Import", false, 50)]
        private static void CancelMenu()
        {
            Cancel();
        }

        [MenuItem("Tools/Package Manager QOL/Cancel Bulk Import", true)]
        private static bool CancelMenuValidate()
        {
            return IsRunning;
        }

        private static void HookUpdate()
        {
            if (s_UpdateHooked) return;
            s_UpdateHooked = true;
            EditorApplication.update += OnUpdate;
        }

        private static void UnhookUpdate()
        {
            if (!s_UpdateHooked) return;
            s_UpdateHooked = false;
            EditorApplication.update -= OnUpdate;
        }

        private static void OnUpdate()
        {
            if (!IsRunning)
            {
                UnhookUpdate();
                return;
            }

            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                s_ImportIdleStartTime = -1.0;
                return;
            }

            double now = EditorApplication.timeSinceStartup;

            if (s_ImportingNow)
            {
                // ImportPackage がコールバックを発火せず同期完了した場合のセーフティ解除（アイドル時間のみで計測）
                if (s_ImportIdleStartTime < 0.0)
                {
                    s_ImportIdleStartTime = now;
                }
                else if (now - s_ImportIdleStartTime > 3.0)
                {
                    UnhookImportCallbacks();
                    s_ImportingNow = false;
                    s_ImportIdleStartTime = -1.0;
                    if (s_State != null && s_State.HasInFlightImport)
                    {
                        if (!string.IsNullOrEmpty(s_State.CurrentDisplayName))
                        {
                            s_State.CompletedCount++;
                            s_State.DoneNames.Add(s_State.CurrentDisplayName);
                        }
                        s_State.HasInFlightImport = false;
                        s_State.CurrentItem = null;
                        s_State.CurrentDisplayName = string.Empty;
                        SaveState();
                        StateChanged?.Invoke();
                    }
                    s_NextStepTime = now + 0.2;
                }
                return;
            }

            if (now < s_NextStepTime) return;

            // 1. ダウンロード待機中のパッケージを確認
            if (s_State.HasWaitingDownload && !string.IsNullOrEmpty(s_State.WaitingDownloadProductId))
            {
                string pid = s_State.WaitingDownloadProductId;
                string displayName = s_State.WaitingDownloadDisplayName;
                BulkImportItem waitingItem = s_State.WaitingDownloadItem;

                PackageManagerReflection.GetDownloadStatus(
                    pid,
                    out bool inProgress,
                    out bool isPaused,
                    out bool isPendingOrDecrypting,
                    out float progress,
                    out string errorMsg);

                if (!string.IsNullOrEmpty(errorMsg))
                {
                    ClearWaitingDownloadState();
                    RecordFailure(s_State, waitingItem, displayName, "Download failed: " + errorMsg);
                    Debug.LogWarning($"[PackageManagerQOL] Bulk import download failed for '{displayName}': {errorMsg}");
                    SaveState();
                    StateChanged?.Invoke();
                    s_NextStepTime = now + 0.1;
                    return;
                }

                if (inProgress || isPendingOrDecrypting)
                {
                    s_State.WaitingDownloadSeenActive = true;
                    s_State.WaitingDownloadLastActiveTime = now;
                    bool changed = s_WaitingDownloadPaused || Mathf.Abs(progress - s_LastDownloadProgress) >= 0.02f;
                    s_WaitingDownloadPaused = false;
                    if (changed)
                    {
                        s_LastDownloadProgress = progress;
                        StateChanged?.Invoke();
                    }
                    s_NextStepTime = now + 0.3;
                    return;
                }

                if (isPaused)
                {
                    s_State.WaitingDownloadSeenActive = true;
                    s_State.WaitingDownloadLastActiveTime = now;
                    bool changed = !s_WaitingDownloadPaused || Mathf.Abs(progress - s_LastDownloadProgress) >= 0.02f;
                    s_WaitingDownloadPaused = true;
                    if (changed)
                    {
                        s_LastDownloadProgress = progress;
                        StateChanged?.Invoke();
                    }
                    s_NextStepTime = now + 0.5;
                    return;
                }

                // ダウンロード・復号が完了していればローカルの .unitypackage を確認してインポートへ進む
                string downloadedPath = PackageManagerReflection.TryGetAssetStoreLocalPath(pid);
                if (IsValidPackageFile(downloadedPath))
                {
                    ClearWaitingDownloadState();
                    if (waitingItem == null)
                    {
                        waitingItem = new BulkImportItem
                        {
                            ProductId = pid,
                            DisplayName = displayName,
                            LocalPath = downloadedPath,
                            AllowDownload = true
                        };
                    }
                    else
                    {
                        waitingItem.LocalPath = downloadedPath;
                    }
                    RunSilentImport(waitingItem, downloadedPath);
                    return;
                }

                // 開始直後は 12 秒、進行終了後のファイル反映待ちは 6 秒の猶予を設ける
                double refTime = s_State.WaitingDownloadSeenActive
                    ? s_State.WaitingDownloadLastActiveTime
                    : s_State.WaitingDownloadStartTime;
                double timeoutSec = s_State.WaitingDownloadSeenActive ? 6.0 : 12.0;

                if (now - refTime > timeoutSec)
                {
                    string reason = s_State.WaitingDownloadSeenActive
                        ? "Downloaded file not found on disk"
                        : "Download timed out or aborted";
                    ClearWaitingDownloadState();
                    RecordFailure(s_State, waitingItem, displayName, reason);
                    Debug.LogWarning($"[PackageManagerQOL] Bulk import skipped '{displayName}': {reason}.");
                    SaveState();
                    StateChanged?.Invoke();
                    s_NextStepTime = now + 0.1;
                }
                else
                {
                    s_NextStepTime = now + 0.35;
                }
                return;
            }

            // 2. 次のパッケージを取り出して処理
            if (s_State.Queue != null && s_State.Queue.Count > 0)
            {
                BulkImportItem item = s_State.Queue[0];
                s_State.Queue.RemoveAt(0);

                string localPath = item.LocalPath;
                if (!IsValidPackageFile(localPath))
                {
                    localPath = PackageManagerReflection.TryGetAssetStoreLocalPath(item.ProductId);
                }

                if (IsValidPackageFile(localPath))
                {
                    item.LocalPath = localPath;
                    RunSilentImport(item, localPath);
                    return;
                }

                if (item.AllowDownload && !string.IsNullOrEmpty(item.UniqueId) && !string.IsNullOrEmpty(item.ProductId))
                {
                    bool started = PackageManagerReflection.TryStartPackageDownload(item.UniqueId);
                    if (started)
                    {
                        s_State.HasWaitingDownload = true;
                        s_State.WaitingDownloadItem = item;
                        s_State.WaitingDownloadProductId = item.ProductId;
                        s_State.WaitingDownloadDisplayName = item.DisplayName;
                        s_State.WaitingDownloadStartTime = now;
                        s_State.WaitingDownloadLastActiveTime = now;
                        s_State.WaitingDownloadSeenActive = false;
                        s_WaitingDownloadPaused = false;
                        s_LastDownloadProgress = 0f;
                        SaveState();
                        StateChanged?.Invoke();
                        s_NextStepTime = now + 0.4;
                        return;
                    }

                    RecordFailure(s_State, item, item.DisplayName, "Could not start download");
                    Debug.LogWarning($"[PackageManagerQOL] Could not start download for '{item.DisplayName}'.");
                    SaveState();
                    StateChanged?.Invoke();
                    s_NextStepTime = now + 0.1;
                    return;
                }

                RecordFailure(s_State, item, item.DisplayName, "Package file missing on disk");
                Debug.LogWarning($"[PackageManagerQOL] Package file missing on disk for '{item.DisplayName}'.");
                SaveState();
                StateChanged?.Invoke();
                s_NextStepTime = now + 0.1;
                return;
            }

            // 3. 全件完了
            int imported = s_State.CompletedCount;
            int failed = s_State.FailedCount;
            s_LastFinishedState = s_State;
            s_LastFinishedState.Active = false;
            FinishAndClear();

            if (failed > 0)
            {
                Debug.LogWarning($"[PackageManagerQOL] Bulk silent import finished: {imported} imported, {failed} failed. Open Queue popover to inspect or retry failed items.");
            }
            else
            {
                Debug.Log($"[PackageManagerQOL] Bulk silent import finished: {imported} imported.");
            }
        }

        private static bool IsValidPackageFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                if (!File.Exists(path)) return false;
                return new FileInfo(path).Length > 0;
            }
            catch
            {
                return false;
            }
        }

        private static void ClearWaitingDownloadState()
        {
            if (s_State != null)
            {
                s_State.HasWaitingDownload = false;
                s_State.WaitingDownloadItem = null;
                s_State.WaitingDownloadProductId = string.Empty;
                s_State.WaitingDownloadDisplayName = string.Empty;
                s_State.WaitingDownloadSeenActive = false;
            }
            s_LastDownloadProgress = -1f;
            s_WaitingDownloadPaused = false;
        }

        private static void RecordFailure(BulkImportState state, BulkImportItem item, string displayName, string reason)
        {
            if (state == null) return;
            if (state.FailedItems == null) state.FailedItems = new List<BulkFailedItem>();
            state.FailedCount++;
            state.FailedItems.Add(new BulkFailedItem
            {
                Item = item,
                DisplayName = !string.IsNullOrEmpty(displayName) ? displayName : (item != null ? item.DisplayName : "Unknown"),
                Reason = !string.IsNullOrEmpty(reason) ? reason : "Failed"
            });
        }

        private static void RunSilentImport(BulkImportItem item, string localPath)
        {
            string displayName = item != null ? item.DisplayName : Path.GetFileNameWithoutExtension(localPath);

            // Domain Reload が同期的に起きても二重インポートしないよう、実行前に状態を永続化する
            s_State.HasInFlightImport = true;
            s_State.CurrentItem = item;
            s_State.CurrentDisplayName = displayName;
            SaveState();

            s_ImportingNow = true;
            s_ImportIdleStartTime = -1.0;
            HookImportCallbacks();
            StateChanged?.Invoke();

            try
            {
                AssetDatabase.ImportPackage(localPath, interactive: false);
            }
            catch (Exception ex)
            {
                UnhookImportCallbacks();
                s_ImportingNow = false;
                s_ImportIdleStartTime = -1.0;
                if (s_State != null)
                {
                    s_State.HasInFlightImport = false;
                    RecordFailure(s_State, s_State.CurrentItem ?? item, displayName, "Import error: " + ex.Message);
                    s_State.CurrentItem = null;
                    s_State.CurrentDisplayName = string.Empty;
                    SaveState();
                }
                Debug.LogWarning($"[PackageManagerQOL] Failed to import '{displayName}': {ex.Message}");
                s_NextStepTime = EditorApplication.timeSinceStartup + 0.25;
                StateChanged?.Invoke();
            }
        }

        private static void HookImportCallbacks()
        {
            UnhookImportCallbacks();
            AssetDatabase.importPackageCompleted += OnImportCompleted;
            AssetDatabase.importPackageFailed += OnImportFailed;
            AssetDatabase.importPackageCancelled += OnImportCancelled;
        }

        private static void UnhookImportCallbacks()
        {
            AssetDatabase.importPackageCompleted -= OnImportCompleted;
            AssetDatabase.importPackageFailed -= OnImportFailed;
            AssetDatabase.importPackageCancelled -= OnImportCancelled;
        }

        private static void OnImportCompleted(string packageName)
        {
            UnhookImportCallbacks();
            s_ImportingNow = false;
            s_ImportIdleStartTime = -1.0;
            if (s_State != null && s_State.HasInFlightImport)
            {
                s_State.HasInFlightImport = false;
                s_State.CompletedCount++;
                if (!string.IsNullOrEmpty(s_State.CurrentDisplayName))
                {
                    s_State.DoneNames.Add(s_State.CurrentDisplayName);
                }
                s_State.CurrentItem = null;
                s_State.CurrentDisplayName = string.Empty;
                SaveState();
            }
            s_NextStepTime = EditorApplication.timeSinceStartup + 0.35;
            StateChanged?.Invoke();
        }

        private static void OnImportFailed(string packageName, string errorMessage)
        {
            UnhookImportCallbacks();
            s_ImportingNow = false;
            s_ImportIdleStartTime = -1.0;
            if (s_State != null && s_State.HasInFlightImport)
            {
                string displayName = s_State.CurrentDisplayName;
                string reason = !string.IsNullOrEmpty(errorMessage) ? "Import failed: " + errorMessage : "Import failed";
                s_State.HasInFlightImport = false;
                RecordFailure(s_State, s_State.CurrentItem, displayName, reason);
                s_State.CurrentItem = null;
                s_State.CurrentDisplayName = string.Empty;
                SaveState();
                Debug.LogWarning($"[PackageManagerQOL] Failed to import '{displayName}': {reason}");
            }
            s_NextStepTime = EditorApplication.timeSinceStartup + 0.3;
            StateChanged?.Invoke();
        }

        private static void OnImportCancelled(string packageName)
        {
            UnhookImportCallbacks();
            s_ImportingNow = false;
            s_ImportIdleStartTime = -1.0;
            if (s_State != null && s_State.HasInFlightImport)
            {
                string displayName = s_State.CurrentDisplayName;
                s_State.HasInFlightImport = false;
                RecordFailure(s_State, s_State.CurrentItem, displayName, "Import cancelled");
                s_State.CurrentItem = null;
                s_State.CurrentDisplayName = string.Empty;
                SaveState();
                Debug.LogWarning($"[PackageManagerQOL] Import cancelled for '{displayName}'.");
            }
            s_NextStepTime = EditorApplication.timeSinceStartup + 0.3;
            StateChanged?.Invoke();
        }

        private static void FinishAndClear()
        {
            UnhookImportCallbacks();
            UnhookUpdate();
            s_ImportingNow = false;
            s_ImportIdleStartTime = -1.0;
            s_LastDownloadProgress = -1f;
            s_WaitingDownloadPaused = false;
            s_State = null;
            SessionState.EraseString(SessionStateKey);
            StateChanged?.Invoke();
        }

        private static void SaveState()
        {
            if (s_State == null)
            {
                SessionState.EraseString(SessionStateKey);
                return;
            }
            try
            {
                SessionState.SetString(SessionStateKey, JsonUtility.ToJson(s_State));
            }
            catch
            {
            }
        }

        private static void LoadState()
        {
            try
            {
                string json = SessionState.GetString(SessionStateKey, string.Empty);
                if (!string.IsNullOrEmpty(json))
                {
                    s_State = JsonUtility.FromJson<BulkImportState>(json);
                    if (s_State != null)
                    {
                        if (s_State.Queue == null) s_State.Queue = new List<BulkImportItem>();
                        if (s_State.DoneNames == null) s_State.DoneNames = new List<string>();
                        if (s_State.FailedItems == null) s_State.FailedItems = new List<BulkFailedItem>();

                        if (!s_State.Active || (s_State.TotalCount <= 0 && s_State.Queue.Count == 0 && !s_State.HasInFlightImport && !s_State.HasWaitingDownload))
                        {
                            s_State = null;
                            SessionState.EraseString(SessionStateKey);
                        }
                    }
                }
            }
            catch
            {
                s_State = null;
                SessionState.EraseString(SessionStateKey);
            }
        }
    }
}
#endif
