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
                if (s_FitMode == value) return;
                s_FitMode = value;
                EditorPrefs.SetInt(KeyFitMode, (int)value);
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
                if (s_PublisherSort == value) return;
                s_PublisherSort = value;
                EditorPrefs.SetInt(KeyPublisherSort, (int)value);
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

        [SettingsProvider]
        private static SettingsProvider CreateSettingsProvider()
        {
            return new SettingsProvider("Preferences/Package Manager QOL", SettingsScope.User)
            {
                label = "Package Manager QOL",
                keywords = new HashSet<string>(new[]
                {
                    "Package", "Package Manager", "UPM", "Icon", "Preview", "Thumbnail", "Multi-line", "QOL"
                }),
                guiHandler = _ =>
                {
                    EditorGUILayout.Space(6);
                    EditorGUILayout.LabelField("Package Manager QOL", EditorStyles.boldLabel);
                    EditorGUILayout.HelpBox(
                        "Enhances the Unity Package Manager with preview icons, multi-line package names, Overview hero previews, and Unity version compatibility indicators. Editor-only extension with zero impact on game builds.",
                        MessageType.Info);
                    EditorGUILayout.Space(4);

                    Enabled = EditorGUILayout.Toggle("Enable QOL Enhancement", Enabled);

                    using (new EditorGUI.DisabledScope(!Enabled))
                    {
                        EditorGUILayout.Space(4);
                        EditorGUILayout.LabelField("Preview Icons", EditorStyles.boldLabel);
                        IconSize = EditorGUILayout.IntSlider("Icon Size (px)", IconSize, MinIconSize, MaxIconSize);

                        EditorGUILayout.BeginHorizontal();
                        EditorGUILayout.PrefixLabel("Size Presets");
                        if (GUILayout.Button("32px")) IconSize = 32;
                        if (GUILayout.Button("48px")) IconSize = 48;
                        if (GUILayout.Button("56px")) IconSize = 56;
                        if (GUILayout.Button("72px")) IconSize = 72;
                        EditorGUILayout.EndHorizontal();

                        FitMode = (IconFitMode)EditorGUILayout.EnumPopup("Icon Aspect Fit", FitMode);
                        ShowUpmIcons = EditorGUILayout.Toggle("Show UPM Package Icons", ShowUpmIcons);
                        ShowFallbackBadges = EditorGUILayout.Toggle("Show 2-Letter Badges (Fallback)", ShowFallbackBadges);

                        EditorGUILayout.Space(6);
                        EditorGUILayout.LabelField("Package Names", EditorStyles.boldLabel);
                        MultiLineNames = EditorGUILayout.Toggle("Multi-line Package Names", MultiLineNames);
                        using (new EditorGUI.DisabledScope(!MultiLineNames))
                        {
                            MaxNameLines = EditorGUILayout.IntSlider("Max Name Lines", MaxNameLines, 2, 4);
                        }

                        EditorGUILayout.Space(6);
                        EditorGUILayout.LabelField("Sorting", EditorStyles.boldLabel);
                        PublisherSort = (PublisherSortMode)EditorGUILayout.EnumPopup("Publisher Sort", PublisherSort);

                        EditorGUILayout.Space(6);
                        EditorGUILayout.LabelField("Overview & Details", EditorStyles.boldLabel);
                        ShowOverviewHeroImage = EditorGUILayout.Toggle("Show 1st Image in Overview", ShowOverviewHeroImage);
                        ShowUnityVersionBadge = EditorGUILayout.Toggle("Unity Version Check", ShowUnityVersionBadge);
                        ShowRenderPipelineBadge = EditorGUILayout.Toggle("RP Check (Incomplete)", ShowRenderPipelineBadge);

                        EditorGUILayout.Space(6);
                        EditorGUILayout.LabelField("Memory & Cache", EditorStyles.boldLabel);
                        MaxMemoryCacheCount = EditorGUILayout.IntSlider("Max Cached Icons in RAM", MaxMemoryCacheCount, 64, 1024);
                    }

                    EditorGUILayout.Space(8);
                    EditorGUILayout.BeginHorizontal();
                    if (GUILayout.Button("Clear Icon Cache"))
                    {
                        RequestCacheClear();
                    }
                    if (GUILayout.Button("Reset to Defaults"))
                    {
                        ResetToDefaults();
                    }
                    EditorGUILayout.EndHorizontal();
                }
            };
        }
    }
}
#endif
