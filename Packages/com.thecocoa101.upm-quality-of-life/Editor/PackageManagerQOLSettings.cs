#if UNITY_EDITOR
// Package Manager QOL 拡張の設定管理（EditorPrefs キャッシュ + Preferences 画面）。
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace PackageManagerQOL
{
    public enum IconFitMode
    {
        Auto = 0,
        Crop = 1,
        Fit = 2
    }

    public enum PublisherSortMode
    {
        None = 0,
        PublisherAsc = 1,
        PublisherDesc = 2
    }

    internal static class PackageManagerQOLSettings
    {
        private const string PrefPrefix = "PackageManagerQOL.v2.";
        private const string KeyEnabled = PrefPrefix + "Enabled";
        private const string KeyIconSize = PrefPrefix + "IconSize";
        private const string KeyFitMode = PrefPrefix + "FitMode";
        private const string KeyMultiLine = PrefPrefix + "MultiLineNames";
        private const string KeyMaxNameLines = PrefPrefix + "MaxNameLines";
        private const string KeyShowUpmIcons = PrefPrefix + "ShowUpmIcons";
        private const string KeyShowFallbackBadges = PrefPrefix + "ShowFallbackBadges";
        private const string KeyMaxMemoryCacheCount = PrefPrefix + "MaxMemoryCacheCount";
        private const string KeyShowOverviewHeroImage = PrefPrefix + "ShowOverviewHeroImage";
        private const string KeyShowUnityVersionBadge = PrefPrefix + "ShowUnityVersionBadge";
        private const string KeyShowRenderPipelineBadge = PrefPrefix + "ShowRenderPipelineBadge.v2";
        private const string KeyPublisherSort = PrefPrefix + "PublisherSort";

        public const int MinIconSize = 20;
        public const int MaxIconSize = 96;
        public const int DefaultIconSize = 56;
        public const float DefaultUnityRowHeight = 25f;

        private static bool s_Initialized;
        private static bool s_Enabled = true;
        private static int s_IconSize = DefaultIconSize;
        private static IconFitMode s_FitMode = IconFitMode.Auto;
        private static bool s_MultiLineNames = true;
        private static int s_MaxNameLines = 2;
        private static bool s_ShowUpmIcons = true;
        private static bool s_ShowFallbackBadges = false;
        private static int s_MaxMemoryCacheCount = 256;
        private static bool s_ShowOverviewHeroImage = true;
        private static bool s_ShowUnityVersionBadge = true;
        private static bool s_ShowRenderPipelineBadge = false;
        private static PublisherSortMode s_PublisherSort = PublisherSortMode.None;

        public static event Action Changed;
        public static event Action CacheClearRequested;

        private static void EnsureLoaded()
        {
            if (s_Initialized) return;
            s_Initialized = true;
            s_Enabled = EditorPrefs.GetBool(KeyEnabled, true);
            s_IconSize = Mathf.Clamp(EditorPrefs.GetInt(KeyIconSize, DefaultIconSize), MinIconSize, MaxIconSize);
            s_FitMode = (IconFitMode)Mathf.Clamp(EditorPrefs.GetInt(KeyFitMode, (int)IconFitMode.Auto), 0, 2);
            s_MultiLineNames = EditorPrefs.GetBool(KeyMultiLine, true);
            s_MaxNameLines = Mathf.Clamp(EditorPrefs.GetInt(KeyMaxNameLines, 2), 2, 4);
            s_ShowUpmIcons = EditorPrefs.GetBool(KeyShowUpmIcons, true);
            s_ShowFallbackBadges = EditorPrefs.GetBool(KeyShowFallbackBadges, false);
            s_MaxMemoryCacheCount = Mathf.Clamp(EditorPrefs.GetInt(KeyMaxMemoryCacheCount, 256), 64, 1024);
            s_ShowOverviewHeroImage = EditorPrefs.GetBool(KeyShowOverviewHeroImage, true);
            s_ShowUnityVersionBadge = EditorPrefs.GetBool(KeyShowUnityVersionBadge, true);
            s_ShowRenderPipelineBadge = EditorPrefs.GetBool(KeyShowRenderPipelineBadge, false);
            s_PublisherSort = (PublisherSortMode)Mathf.Clamp(EditorPrefs.GetInt(KeyPublisherSort, 0), 0, 2);
        }

        public static bool Enabled
        {
            get { EnsureLoaded(); return s_Enabled; }
            set
            {
                EnsureLoaded();
                if (s_Enabled == value) return;
                s_Enabled = value;
                EditorPrefs.SetBool(KeyEnabled, value);
                NotifyChanged();
            }
        }

        public static int IconSize
        {
            get { EnsureLoaded(); return s_IconSize; }
            set
            {
                EnsureLoaded();
                int clamped = Mathf.Clamp(value, MinIconSize, MaxIconSize);
                if (s_IconSize == clamped) return;
                s_IconSize = clamped;
                EditorPrefs.SetInt(KeyIconSize, clamped);
                NotifyChanged();
            }
        }

        public static IconFitMode FitMode
        {
            get { EnsureLoaded(); return s_FitMode; }
            set
            {
                EnsureLoaded();
                var clamped = (IconFitMode)Mathf.Clamp((int)value, 0, 2);
                if (s_FitMode == clamped) return;
                s_FitMode = clamped;
                EditorPrefs.SetInt(KeyFitMode, (int)clamped);
                NotifyChanged();
            }
        }

        public static bool MultiLineNames
        {
            get { EnsureLoaded(); return s_MultiLineNames; }
            set
            {
                EnsureLoaded();
                if (s_MultiLineNames == value) return;
                s_MultiLineNames = value;
                EditorPrefs.SetBool(KeyMultiLine, value);
                NotifyChanged();
            }
        }

        public static int MaxNameLines
        {
            get { EnsureLoaded(); return s_MaxNameLines; }
            set
            {
                EnsureLoaded();
                int clamped = Mathf.Clamp(value, 2, 4);
                if (s_MaxNameLines == clamped) return;
                s_MaxNameLines = clamped;
                EditorPrefs.SetInt(KeyMaxNameLines, clamped);
                NotifyChanged();
            }
        }

        public static bool ShowUpmIcons
        {
            get { EnsureLoaded(); return s_ShowUpmIcons; }
            set
            {
                EnsureLoaded();
                if (s_ShowUpmIcons == value) return;
                s_ShowUpmIcons = value;
                EditorPrefs.SetBool(KeyShowUpmIcons, value);
                NotifyChanged();
            }
        }

        public static bool ShowFallbackBadges
        {
            get { EnsureLoaded(); return s_ShowFallbackBadges; }
            set
            {
                EnsureLoaded();
                if (s_ShowFallbackBadges == value) return;
                s_ShowFallbackBadges = value;
                EditorPrefs.SetBool(KeyShowFallbackBadges, value);
                NotifyChanged();
            }
        }

        public static int MaxMemoryCacheCount
        {
            get { EnsureLoaded(); return s_MaxMemoryCacheCount; }
            set
            {
                EnsureLoaded();
                int clamped = Mathf.Clamp(value, 64, 1024);
                if (s_MaxMemoryCacheCount == clamped) return;
                s_MaxMemoryCacheCount = clamped;
                EditorPrefs.SetInt(KeyMaxMemoryCacheCount, clamped);
                NotifyChanged();
            }
        }

        public static bool ShowOverviewHeroImage
        {
            get { EnsureLoaded(); return s_ShowOverviewHeroImage; }
            set
            {
                EnsureLoaded();
                if (s_ShowOverviewHeroImage == value) return;
                s_ShowOverviewHeroImage = value;
                EditorPrefs.SetBool(KeyShowOverviewHeroImage, value);
                NotifyChanged();
            }
        }

        public static bool ShowUnityVersionBadge
        {
            get { EnsureLoaded(); return s_ShowUnityVersionBadge; }
            set
            {
                EnsureLoaded();
                if (s_ShowUnityVersionBadge == value) return;
                s_ShowUnityVersionBadge = value;
                EditorPrefs.SetBool(KeyShowUnityVersionBadge, value);
                NotifyChanged();
            }
        }

        public static bool ShowRenderPipelineBadge
        {
            get { EnsureLoaded(); return s_ShowRenderPipelineBadge; }
            set
            {
                EnsureLoaded();
                if (s_ShowRenderPipelineBadge == value) return;
                s_ShowRenderPipelineBadge = value;
                EditorPrefs.SetBool(KeyShowRenderPipelineBadge, value);
                NotifyChanged();
            }
        }

        public static PublisherSortMode PublisherSort
        {
            get { EnsureLoaded(); return s_PublisherSort; }
            set
            {
                EnsureLoaded();
                var clamped = (PublisherSortMode)Mathf.Clamp((int)value, 0, 2);
                if (s_PublisherSort == clamped) return;
                s_PublisherSort = clamped;
                EditorPrefs.SetInt(KeyPublisherSort, (int)clamped);
                NotifyChanged();
            }
        }

        public static float GetTargetRowHeight()
        {
            EnsureLoaded();
            if (!s_Enabled) return DefaultUnityRowHeight;
            int textHeight = s_MultiLineNames ? (s_MaxNameLines * 15 + 6) : (int)DefaultUnityRowHeight;
            return Mathf.Max(DefaultUnityRowHeight, Mathf.Max(s_IconSize + 1, textHeight));
        }

        public static void RequestCacheClear()
        {
            CacheClearRequested?.Invoke();
        }

        public static void ResetToDefaults()
        {
            EnsureLoaded();
            s_Enabled = true;
            s_IconSize = DefaultIconSize;
            s_FitMode = IconFitMode.Auto;
            s_MultiLineNames = true;
            s_MaxNameLines = 2;
            s_ShowUpmIcons = true;
            s_ShowFallbackBadges = false;
            s_MaxMemoryCacheCount = 256;
            s_ShowOverviewHeroImage = true;
            s_ShowUnityVersionBadge = true;
            s_ShowRenderPipelineBadge = false;
            s_PublisherSort = PublisherSortMode.None;

            EditorPrefs.SetBool(KeyEnabled, s_Enabled);
            EditorPrefs.SetInt(KeyIconSize, s_IconSize);
            EditorPrefs.SetInt(KeyFitMode, (int)s_FitMode);
            EditorPrefs.SetBool(KeyMultiLine, s_MultiLineNames);
            EditorPrefs.SetInt(KeyMaxNameLines, s_MaxNameLines);
            EditorPrefs.SetBool(KeyShowUpmIcons, s_ShowUpmIcons);
            EditorPrefs.SetBool(KeyShowFallbackBadges, s_ShowFallbackBadges);
            EditorPrefs.SetInt(KeyMaxMemoryCacheCount, s_MaxMemoryCacheCount);
            EditorPrefs.SetBool(KeyShowOverviewHeroImage, s_ShowOverviewHeroImage);
            EditorPrefs.SetBool(KeyShowUnityVersionBadge, s_ShowUnityVersionBadge);
            EditorPrefs.SetBool(KeyShowRenderPipelineBadge, s_ShowRenderPipelineBadge);
            EditorPrefs.SetInt(KeyPublisherSort, (int)s_PublisherSort);
            NotifyChanged();
        }

        /// <summary>UPM パッケージ配置およびフォルダ移動に強い形で PackageManagerQOL.uss を探して読み込む。</summary>
        public static StyleSheet FindStyleSheet()
        {
            var upmSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>("Packages/com.thecocoa101.upm-quality-of-life/Editor/PackageManagerQOL.uss");
            if (upmSheet != null) return upmSheet;

            string[] scriptGuids = AssetDatabase.FindAssets("PackageManagerQOLSettings t:MonoScript");
            for (int i = 0; i < scriptGuids.Length; i++)
            {
                string scriptPath = AssetDatabase.GUIDToAssetPath(scriptGuids[i]);
                if (Path.GetFileName(scriptPath) != "PackageManagerQOLSettings.cs") continue;
                string dir = Path.GetDirectoryName(scriptPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    string ussPath = (dir + "/PackageManagerQOL.uss").Replace('\\', '/');
                    var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(ussPath);
                    if (sheet != null) return sheet;
                }
            }

            string[] ussGuids = AssetDatabase.FindAssets("PackageManagerQOL t:StyleSheet");
            for (int i = 0; i < ussGuids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(ussGuids[i]);
                if (Path.GetFileName(path) == "PackageManagerQOL.uss")
                {
                    var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
                    if (sheet != null) return sheet;
                }
            }
            return null;
        }

        private static void NotifyChanged()
        {
            Changed?.Invoke();
        }

        [MenuItem("Tools/Cocoa's Toolbox/UPM Quality of Life")]
        private static void OpenPreferencesMenu()
        {
            SettingsService.OpenUserPreferences("Preferences/Package Manager QOL");
        }

        private static string s_FeedbackMessage;
        private static double s_FeedbackExpireTime;
        private static double s_NextStatsRefreshTime;
        private static int s_CachedMemIcons;
        private static int s_CachedHeroIcons;
        private static int s_CachedDiskFiles;
        private static long s_CachedDiskBytes;

        private static readonly GUIContent s_EnableContent = new GUIContent(
            "Enable QOL Enhancement",
            "Master toggle for all Package Manager QOL UI enhancements.");
        private static readonly GUIContent s_IconSizeContent = new GUIContent(
            "Icon Size (px)",
            "Square preview icon size in Package Manager list rows.");
        private static readonly GUIContent s_FitModeContent = new GUIContent(
            "Icon Aspect Fit",
            "Auto/Crop fills the square thumbnail cleanly; Fit letterboxes the full image.");
        private static readonly GUIContent s_ShowUpmIconsContent = new GUIContent(
            "Show UPM Package Icons",
            "Display icons from .icon.png, package.json, local assets, or built-in Unity Editor icons.");
        private static readonly GUIContent s_ShowFallbackBadgesContent = new GUIContent(
            "Show 2-Letter Badges (Fallback)",
            "Generate color-coded 2-letter monogram badges when no icon is available.");
        private static readonly GUIContent s_MultiLineContent = new GUIContent(
            "Multi-line Package Names",
            "Wrap long package names across multiple lines instead of truncating on one line.");
        private static readonly GUIContent s_MaxLinesContent = new GUIContent(
            "Max Name Lines",
            "Maximum number of lines for wrapped package names.");
        private static readonly GUIContent s_PublisherSortContent = new GUIContent(
            "Publisher Sort",
            "Sort packages by Publisher name (with products sorted A-Z inside each publisher).");
        private static readonly GUIContent s_OverviewHeroContent = new GUIContent(
            "Show 1st Image in Overview",
            "Show the first Images-tab preview at the top of the Overview tab (click to jump to Images).");
        private static readonly GUIContent s_UnityVerBadgeContent = new GUIContent(
            "Unity Version Check",
            "Show compatibility badge comparing supported Unity versions against this project.");
        private static readonly GUIContent s_RpBadgeContent = new GUIContent(
            "RP Check (Incomplete)",
            "Experimental: inspect package metadata and description for BiRP / URP / HDRP compatibility.");
        private static readonly GUIContent s_MaxMemCacheContent = new GUIContent(
            "Max Cached Icons in RAM",
            "Maximum number of downsampled preview icons kept in GPU/RAM LRU cache.");

        private static void RefreshCacheStatsIfNeeded(bool force)
        {
            double now = EditorApplication.timeSinceStartup;
            if (!force && now < s_NextStatsRefreshTime) return;
            s_NextStatsRefreshTime = now + 2.0;
            PackageIconProvider.GetCacheStats(out s_CachedMemIcons, out s_CachedHeroIcons, out s_CachedDiskFiles, out s_CachedDiskBytes);
        }

        private static string FormatBytesShort(long bytes)
        {
            if (bytes < 1024L) return bytes + " B";
            if (bytes < 1024L * 1024L) return (bytes / 1024f).ToString("0.0") + " KB";
            return (bytes / (1024f * 1024f)).ToString("0.00") + " MB";
        }

        private static void SetFeedback(string message)
        {
            s_FeedbackMessage = message;
            s_FeedbackExpireTime = EditorApplication.timeSinceStartup + 4.0;
        }

        [SettingsProvider]
        private static SettingsProvider CreateSettingsProvider()
        {
            return new SettingsProvider("Preferences/Package Manager QOL", SettingsScope.User)
            {
                label = "Package Manager QOL",
                keywords = new HashSet<string>(new[]
                {
                    "Package", "Package Manager", "UPM", "Icon", "Preview", "Thumbnail",
                    "Multi-line", "QOL", "Publisher", "Sort", "Bulk", "Import", "Queue",
                    "Compatibility", "Render Pipeline", "Cache", "Cocoa"
                }),
                guiHandler = _ =>
                {
                    EditorGUILayout.Space(6);
                    EditorGUILayout.LabelField("Package Manager QOL", EditorStyles.boldLabel);
                    EditorGUILayout.HelpBox(
                        "Enhances the Unity Package Manager with preview icons, multi-line package names, Overview hero previews, Unity version compatibility indicators, Publisher sorting, and Bulk Silent Import. Editor-only extension with zero impact on game builds.",
                        MessageType.Info);
                    EditorGUILayout.Space(4);

                    Enabled = EditorGUILayout.Toggle(s_EnableContent, Enabled);

                    using (new EditorGUI.DisabledScope(!Enabled))
                    {
                        EditorGUILayout.Space(4);
                        EditorGUILayout.LabelField("Preview Icons", EditorStyles.boldLabel);
                        IconSize = EditorGUILayout.IntSlider(s_IconSizeContent, IconSize, MinIconSize, MaxIconSize);

                        EditorGUILayout.BeginHorizontal();
                        EditorGUILayout.PrefixLabel("Size Presets");
                        if (GUILayout.Button("32px")) IconSize = 32;
                        if (GUILayout.Button("48px")) IconSize = 48;
                        if (GUILayout.Button("56px")) IconSize = 56;
                        if (GUILayout.Button("72px")) IconSize = 72;
                        EditorGUILayout.EndHorizontal();

                        FitMode = (IconFitMode)EditorGUILayout.EnumPopup(s_FitModeContent, FitMode);
                        ShowUpmIcons = EditorGUILayout.Toggle(s_ShowUpmIconsContent, ShowUpmIcons);
                        ShowFallbackBadges = EditorGUILayout.Toggle(s_ShowFallbackBadgesContent, ShowFallbackBadges);

                        EditorGUILayout.Space(6);
                        EditorGUILayout.LabelField("Package Names", EditorStyles.boldLabel);
                        MultiLineNames = EditorGUILayout.Toggle(s_MultiLineContent, MultiLineNames);
                        using (new EditorGUI.DisabledScope(!MultiLineNames))
                        {
                            MaxNameLines = EditorGUILayout.IntSlider(s_MaxLinesContent, MaxNameLines, 2, 4);
                        }

                        EditorGUILayout.Space(6);
                        EditorGUILayout.LabelField("Sorting", EditorStyles.boldLabel);
                        PublisherSort = (PublisherSortMode)EditorGUILayout.EnumPopup(s_PublisherSortContent, PublisherSort);

                        EditorGUILayout.Space(6);
                        EditorGUILayout.LabelField("Overview & Details", EditorStyles.boldLabel);
                        ShowOverviewHeroImage = EditorGUILayout.Toggle(s_OverviewHeroContent, ShowOverviewHeroImage);
                        ShowUnityVersionBadge = EditorGUILayout.Toggle(s_UnityVerBadgeContent, ShowUnityVersionBadge);
                        ShowRenderPipelineBadge = EditorGUILayout.Toggle(s_RpBadgeContent, ShowRenderPipelineBadge);

                        EditorGUILayout.Space(6);
                        EditorGUILayout.LabelField("Memory & Cache", EditorStyles.boldLabel);
                        MaxMemoryCacheCount = EditorGUILayout.IntSlider(s_MaxMemCacheContent, MaxMemoryCacheCount, 64, 1024);

                        RefreshCacheStatsIfNeeded(force: false);
                        EditorGUILayout.LabelField(
                            "Current Cache",
                            $"RAM: {s_CachedMemIcons} icons, {s_CachedHeroIcons} hero previews  |  Disk: {s_CachedDiskFiles} files ({FormatBytesShort(s_CachedDiskBytes)})",
                            EditorStyles.miniLabel);
                    }

                    if (PackageBulkImporter.IsRunning || PackageBulkImporter.CanRetryFailed)
                    {
                        EditorGUILayout.Space(6);
                        EditorGUILayout.LabelField("Bulk Silent Import", EditorStyles.boldLabel);
                        if (PackageBulkImporter.IsRunning)
                        {
                            EditorGUILayout.HelpBox(PackageBulkImporter.StatusSummary, MessageType.Info);
                            if (GUILayout.Button("Cancel Bulk Import"))
                            {
                                PackageBulkImporter.Cancel();
                                SetFeedback("Bulk silent import cancelled.");
                            }
                        }
                        else if (PackageBulkImporter.CanRetryFailed)
                        {
                            EditorGUILayout.HelpBox(
                                $"Last bulk import has {PackageBulkImporter.LastFailedCount} failed/cancelled item(s).",
                                MessageType.Warning);
                            EditorGUILayout.BeginHorizontal();
                            if (GUILayout.Button($"Retry Failed ({PackageBulkImporter.LastFailedCount})"))
                            {
                                PackageBulkImporter.RetryFailed();
                            }
                            if (GUILayout.Button("Clear History"))
                            {
                                PackageBulkImporter.ClearHistory();
                            }
                            EditorGUILayout.EndHorizontal();
                        }
                    }

                    EditorGUILayout.Space(8);
                    EditorGUILayout.BeginHorizontal();
                    if (GUILayout.Button("Open Package Manager"))
                    {
                        EditorApplication.ExecuteMenuItem("Window/Package Manager");
                    }
                    if (GUILayout.Button("Clear Icon Cache"))
                    {
                        RequestCacheClear();
                        RefreshCacheStatsIfNeeded(force: true);
                        SetFeedback("Icon and publisher cache cleared.");
                    }
                    if (GUILayout.Button("Reset to Defaults"))
                    {
                        ResetToDefaults();
                        SetFeedback("Settings reset to defaults.");
                    }
                    EditorGUILayout.EndHorizontal();

                    if (!string.IsNullOrEmpty(s_FeedbackMessage) && EditorApplication.timeSinceStartup < s_FeedbackExpireTime)
                    {
                        EditorGUILayout.Space(4);
                        EditorGUILayout.HelpBox(s_FeedbackMessage, MessageType.None);
                    }
                }
            };
        }
    }
}
#endif
