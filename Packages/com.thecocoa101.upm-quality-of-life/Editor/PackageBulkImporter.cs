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
        private sealed class BulkImportState
        {
            public bool Active;
            public int TotalCount;
            public int CompletedCount;
            public int FailedCount;
            public string CurrentDisplayName;
            public string WaitingDownloadProductId;
            public string WaitingDownloadDisplayName;
            public double WaitingDownloadStartTime;
            public List<BulkImportItem> Queue = new List<BulkImportItem>();
            public List<string> DoneNames = new List<string>();
            public List<string> FailedNames = new List<string>();
        }

        private static BulkImportState s_State;
        private static BulkImportState s_LastFinishedState;
        private static bool s_UpdateHooked;
        private static bool s_ImportingNow;
        private static double s_ImportStartTime;
        private static double s_NextStepTime;
        private static float s_LastDownloadProgress = -1f;

        public static event Action StateChanged;

        static PackageBulkImporter()
        {
            LoadState();
            if (IsRunning)
            {
                // Domain Reload 後に残りのキューを自動再開する
                s_State.CurrentDisplayName = string.Empty;
                SaveState();
                s_NextStepTime = EditorApplication.timeSinceStartup + 0.5;
                HookUpdate();
            }
        }

        public static bool IsRunning => s_State != null && s_State.Active;

        public static int PendingCount
        {
            get
            {
                if (!IsRunning) return 0;
                int count = s_State.Queue != null ? s_State.Queue.Count : 0;
                if (s_ImportingNow || !string.IsNullOrEmpty(s_State.WaitingDownloadProductId)) count++;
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
                if (!string.IsNullOrEmpty(src.WaitingDownloadProductId))
                {
                    int pct = Mathf.Clamp(Mathf.RoundToInt(s_LastDownloadProgress * 100f), 0, 100);
                    string detail = s_LastDownloadProgress >= 0f ? $"Downloading ({pct}%)" : "Downloading...";
                    items.Add(new BulkQueueSnapshotItem
                    {
                        DisplayName = src.WaitingDownloadDisplayName,
                        Detail = detail,
                        Status = BulkItemStatus.Active
                    });
                }
                else if (!string.IsNullOrEmpty(src.CurrentDisplayName))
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

            if (src.FailedNames != null)
            {
                for (int i = 0; i < src.FailedNames.Count; i++)
                {
                    items.Add(new BulkQueueSnapshotItem
                    {
                        DisplayName = src.FailedNames[i],
                        Detail = "Failed / Skipped",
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

                int currentIndex = Mathf.Clamp(s_State.CompletedCount + s_State.FailedCount + (s_ImportingNow ? 0 : 1), 1, Mathf.Max(1, s_State.TotalCount));

                if (!string.IsNullOrEmpty(s_State.WaitingDownloadProductId))
                {
                    int pct = Mathf.Clamp(Mathf.RoundToInt(s_LastDownloadProgress * 100f), 0, 100);
                    string pctText = s_LastDownloadProgress >= 0f ? $" ({pct}%)" : string.Empty;
                    return $"Downloading {currentIndex} / {s_State.TotalCount}{pctText}: {s_State.WaitingDownloadDisplayName}";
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

            if (items.Count == 0) return;

            s_LastFinishedState = null;
            s_State = new BulkImportState
            {
                Active = true,
                TotalCount = items.Count,
                CompletedCount = 0,
                FailedCount = 0,
                CurrentDisplayName = string.Empty,
                WaitingDownloadProductId = string.Empty,
                WaitingDownloadDisplayName = string.Empty,
                WaitingDownloadStartTime = 0,
                Queue = items
            };

            s_ImportingNow = false;
            s_LastDownloadProgress = -1f;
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
            s_LastDownloadProgress = -1f;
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
                return;
            }

            double now = EditorApplication.timeSinceStartup;

            if (s_ImportingNow)
            {
                // ImportPackage がコールバックを発火せず同期完了した場合のセーフティ解除
                if (now - s_ImportStartTime > 2.0)
                {
                    UnhookImportCallbacks();
                    s_ImportingNow = false;
                    s_NextStepTime = now + 0.2;
                }
                return;
            }

            if (now < s_NextStepTime) return;

            // 1. ダウンロード待機中のパッケージを確認
            if (!string.IsNullOrEmpty(s_State.WaitingDownloadProductId))
            {
                string pid = s_State.WaitingDownloadProductId;
                string displayName = s_State.WaitingDownloadDisplayName;

                string downloadedPath = PackageManagerReflection.TryGetAssetStoreLocalPath(pid);
                if (!string.IsNullOrEmpty(downloadedPath) && File.Exists(downloadedPath))
                {
                    s_State.WaitingDownloadProductId = string.Empty;
                    s_State.WaitingDownloadDisplayName = string.Empty;
                    s_LastDownloadProgress = -1f;
                    RunSilentImport(displayName, downloadedPath);
                    return;
                }

                PackageManagerReflection.GetDownloadStatus(pid, out bool inProgress, out float progress, out string errorMsg);
                if (inProgress)
                {
                    if (Mathf.Abs(progress - s_LastDownloadProgress) >= 0.02f)
                    {
                        s_LastDownloadProgress = progress;
                        StateChanged?.Invoke();
                    }
                    s_NextStepTime = now + 0.3;
                    return;
                }

                // ダウンロード開始直後の反映待ち猶予（3秒）を過ぎても進行していなければ失敗扱いで次へ
                if (!string.IsNullOrEmpty(errorMsg) || (now - s_State.WaitingDownloadStartTime > 3.0))
                {
                    s_State.FailedCount++;
                    s_State.FailedNames.Add(displayName);
                    s_State.WaitingDownloadProductId = string.Empty;
                    s_State.WaitingDownloadDisplayName = string.Empty;
                    s_LastDownloadProgress = -1f;
                    SaveState();
                    StateChanged?.Invoke();
                    s_NextStepTime = now + 0.1;
                }
                else
                {
                    s_NextStepTime = now + 0.3;
                }
                return;
            }

            // 2. 次のパッケージを取り出して処理
            if (s_State.Queue != null && s_State.Queue.Count > 0)
            {
                BulkImportItem item = s_State.Queue[0];
                s_State.Queue.RemoveAt(0);

                string localPath = item.LocalPath;
                if (string.IsNullOrEmpty(localPath) || !File.Exists(localPath))
                {
                    localPath = PackageManagerReflection.TryGetAssetStoreLocalPath(item.ProductId);
                }

                if (!string.IsNullOrEmpty(localPath) && File.Exists(localPath))
                {
                    RunSilentImport(item.DisplayName, localPath);
                    return;
                }

                if (item.AllowDownload && !string.IsNullOrEmpty(item.UniqueId) && !string.IsNullOrEmpty(item.ProductId))
                {
                    bool started = PackageManagerReflection.TryStartPackageDownload(item.UniqueId);
                    if (started)
                    {
                        s_State.WaitingDownloadProductId = item.ProductId;
                        s_State.WaitingDownloadDisplayName = item.DisplayName;
                        s_State.WaitingDownloadStartTime = now;
                        s_LastDownloadProgress = 0f;
                        SaveState();
                        StateChanged?.Invoke();
                        s_NextStepTime = now + 0.4;
                        return;
                    }
                }

                s_State.FailedCount++;
                s_State.FailedNames.Add(item.DisplayName);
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

            string summary = failed > 0
                ? $"[PackageManagerQOL] Bulk silent import finished: {imported} imported, {failed} failed."
                : $"[PackageManagerQOL] Bulk silent import finished: {imported} imported.";
            Debug.Log(summary);
        }

        private static void RunSilentImport(string displayName, string localPath)
        {
            // Domain Reload が同期的に起きても二重インポートしないよう、実行前に状態を永続化する
            s_State.CompletedCount++;
            s_State.CurrentDisplayName = displayName;
            SaveState();

            s_ImportingNow = true;
            s_ImportStartTime = EditorApplication.timeSinceStartup;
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
                if (s_State != null)
                {
                    s_State.CompletedCount = Mathf.Max(0, s_State.CompletedCount - 1);
                    s_State.FailedCount++;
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
            if (s_State != null)
            {
                if (!string.IsNullOrEmpty(s_State.CurrentDisplayName))
                {
                    s_State.DoneNames.Add(s_State.CurrentDisplayName);
                }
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
            if (s_State != null)
            {
                s_State.CompletedCount = Mathf.Max(0, s_State.CompletedCount - 1);
                s_State.FailedCount++;
                if (!string.IsNullOrEmpty(s_State.CurrentDisplayName))
                {
                    s_State.FailedNames.Add(s_State.CurrentDisplayName);
                }
                s_State.CurrentDisplayName = string.Empty;
                SaveState();
            }
            s_NextStepTime = EditorApplication.timeSinceStartup + 0.3;
            StateChanged?.Invoke();
        }

        private static void OnImportCancelled(string packageName)
        {
            UnhookImportCallbacks();
            s_ImportingNow = false;
            if (s_State != null)
            {
                s_State.CompletedCount = Mathf.Max(0, s_State.CompletedCount - 1);
                s_State.FailedCount++;
                if (!string.IsNullOrEmpty(s_State.CurrentDisplayName))
                {
                    s_State.FailedNames.Add(s_State.CurrentDisplayName);
                }
                s_State.CurrentDisplayName = string.Empty;
                SaveState();
            }
            s_NextStepTime = EditorApplication.timeSinceStartup + 0.3;
            StateChanged?.Invoke();
        }

        private static void FinishAndClear()
        {
            UnhookImportCallbacks();
            UnhookUpdate();
            s_ImportingNow = false;
            s_LastDownloadProgress = -1f;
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
                }
            }
            catch
            {
                s_State = null;
            }
        }
    }
}
#endif
