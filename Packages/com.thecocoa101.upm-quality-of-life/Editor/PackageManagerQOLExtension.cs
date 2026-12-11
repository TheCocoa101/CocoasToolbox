#if UNITY_EDITOR
// Package Manager ウィンドウをバックグラウンドで自動拡張するメインコントローラー。
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace PackageManagerQOL
{
    [InitializeOnLoad]
    internal static class PackageManagerQOLExtension
    {
        private const string LegacyIconFrameName = "pmqol-icon-frame";
        private const string IconImageName = "pmqol-icon-image";
        private const string ToolbarButtonName = "pmqol-toolbar-btn";
        private const string PopoverName = "pmqol-popover";
        private const string QueueButtonName = "pmqol-queue-btn";
        private const string QueuePopoverName = "pmqol-queue-popover";
        private const string OverviewHeroContainerName = "pmqol-overview-hero-container";
        private const string OverviewHeroImageName = "pmqol-overview-hero-image";
        private const string CompatBadgeName = "pmqol-compat-badge";
        private const string RpBadgeName = "pmqol-rp-badge";
        private const string RpFallbackRowName = "pmqol-rp-fallback-row";
        private const string BulkImportPanelName = "pmqol-bulk-panel";
        private const string PublisherLabelName = "pmqol-publisher-label";
        private const double WindowScanIntervalSec = 0.5;
        private const double BackgroundWindowScanIntervalSec = 4.0;
        private const int ActiveItemsPruneThreshold = 512;

        private static readonly Regex s_UnityVersionRegex = new Regex(@"(\d+)\.(\d+)(?:\.(\d+))?", RegexOptions.Compiled);
        private static readonly Regex s_HtmlTagRegex = new Regex("<[^>]+>", RegexOptions.Compiled);
        private static readonly Regex s_AllRpRegex = new Regex(@"\b(all\s+(unity\s+)?(render\s+)?pipelines?|every\s+render\s+pipeline|any\s+render\s+pipeline|render\s+pipeline\s+independent|pipeline[- ]independent|works?\s+(with|in)\s+all\s+(unity\s+)?(render\s+)?pipelines?)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex s_BiRpRegex = new Regex(@"\b(bi-?rp|built-?in(\s+render)?(\s+pipeline|\s+rp)?|standard(\s+render)?\s+pipeline|legacy(\s+render)?\s+pipeline)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex s_UrpRegex = new Regex(@"\b(urp|universal(\s+render)?\s+pipeline|lwrp)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex s_HdrpRegex = new Regex(@"\b(hdrp|high[- ]definition(\s+render)?\s+pipeline)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex s_NotBiRpRegex = new Regex(@"(not\s+(supported|compatible|available|included|for|working)|does\s+not\s+support|doesn't\s+support|no\s+support\s+for|unsupported|without\s+support\s+for)\b[^.\n;]{0,40}\b(bi-?rp|built-?in(\s+render)?(\s+pipeline|\s+rp)?|standard(\s+render)?\s+pipeline)\b|\b(bi-?rp|built-?in(\s+render)?(\s+pipeline|\s+rp)?|standard(\s+render)?\s+pipeline)\b[^.\n;]{0,30}\b(not\s+supported|is\s+not\s+supported|unsupported|not\s+compatible|not\s+included)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex s_NotUrpRegex = new Regex(@"(not\s+(supported|compatible|available|included|for|working)|does\s+not\s+support|doesn't\s+support|no\s+support\s+for|unsupported|without\s+support\s+for)\b[^.\n;]{0,40}\b(urp|universal(\s+render)?\s+pipeline)\b|\b(urp|universal(\s+render)?\s+pipeline)\b[^.\n;]{0,30}\b(not\s+supported|is\s+not\s+supported|unsupported|not\s+compatible|not\s+included)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex s_NotHdrpRegex = new Regex(@"(not\s+(supported|compatible|available|included|for|working)|does\s+not\s+support|doesn't\s+support|no\s+support\s+for|unsupported|without\s+support\s+for)\b[^.\n;]{0,40}\b(hdrp|high[- ]definition(\s+render)?\s+pipeline)\b|\b(hdrp|high[- ]definition(\s+render)?\s+pipeline)\b[^.\n;]{0,30}\b(not\s+supported|is\s+not\s+supported|unsupported|not\s+compatible|not\s+included)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex s_BiRpOnlyRegex = new Regex(@"\b(bi-?rp|built-?in(\s+render)?(\s+pipeline|\s+rp)?|standard(\s+render)?\s+pipeline)\s+only\b|\bonly\s+(for|supports?|compatible\s+with)\s+(bi-?rp|built-?in(\s+render)?(\s+pipeline|\s+rp)?)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex s_UrpOnlyRegex = new Regex(@"\b(urp|universal(\s+render)?\s+pipeline)\s+only\b|\bonly\s+(for|supports?|compatible\s+with)\s+(urp|universal(\s+render)?\s+pipeline)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex s_HdrpOnlyRegex = new Regex(@"\b(hdrp|high[- ]definition(\s+render)?\s+pipeline)\s+only\b|\bonly\s+(for|supports?|compatible\s+with)\s+(hdrp|high[- ]definition(\s+render)?\s+pipeline)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private enum RenderPipelineKind
        {
            BiRP = 0,
            URP = 1,
            HDRP = 2,
            CustomSRP = 3
        }

        private enum CompatLevel
        {
            None = 0,
            Supported = 1,
            Caution = 2,
            Incompatible = 3
        }

        private struct UnityVer : IComparable<UnityVer>
        {
            public int Major;
            public int Minor;
            public int Patch;

            public int CompareTo(UnityVer other)
            {
                int c = Major.CompareTo(other.Major);
                if (c != 0) return c;
                c = Minor.CompareTo(other.Minor);
                if (c != 0) return c;
                return Patch.CompareTo(other.Patch);
            }

            public override string ToString()
            {
                return Major + "." + Minor + "." + Patch;
            }
        }

        private sealed class WindowSession
        {
            public EditorWindow Window;
            public VisualElement Root;
            public ToolbarButton ToolbarButton;
            public VisualElement Popover;
            public ToolbarButton QueueButton;
            public VisualElement QueuePopover;
            public ScrollView QueueScroll;
            public Toggle EnableToggle;
            public SliderInt IconSizeSlider;
            public VisualElement PresetRow;
            public EnumField FitModeField;
            public Toggle MultiLineToggle;
            public SliderInt MaxLinesSlider;
            public Toggle UpmIconsToggle;
            public Toggle FallbackBadgesToggle;
            public Toggle OverviewHeroToggle;
            public Toggle UnityVersionBadgeToggle;
            public Toggle RenderPipelineBadgeToggle;
            public EnumField SortModeField;
            public EventCallback<MouseDownEvent> RootMouseDownCallback;
            public EventCallback<KeyDownEvent> RootKeyDownCallback;
            public string LastQueueRenderSignature;
            public bool RefreshScheduled;
            public bool EventsSubscribed;
        }

        private sealed class ListViewHookRecord
        {
            public WeakReference<ListView> Target;
            public Action<VisualElement, int> OriginalBind;
            public Action<VisualElement, int> WrappedBind;
            public EventCallback<DetachFromPanelEvent> DetachCallback;
        }

        private sealed class OverviewHookRecord
        {
            public WeakReference<VisualElement> Target;
            public EventCallback<GeometryChangedEvent> GeometryCallback;
            public EventCallback<DetachFromPanelEvent> DetachCallback;
        }

        private static readonly Dictionary<int, WindowSession> s_Sessions = new Dictionary<int, WindowSession>();
        private static readonly Dictionary<int, ListViewHookRecord> s_HookedListViews = new Dictionary<int, ListViewHookRecord>();
        private static readonly Dictionary<int, OverviewHookRecord> s_HookedOverviewElements = new Dictionary<int, OverviewHookRecord>();
        private static readonly Dictionary<string, List<WeakReference<VisualElement>>> s_ActiveItemsByUniqueId =
            new Dictionary<string, List<WeakReference<VisualElement>>>(StringComparer.Ordinal);

        private static StyleSheet s_StyleSheet;
        private static double s_NextScanTime;
        private static double s_NextBackgroundScanTime;
        private static string s_LastUnityOrderKey = string.Empty;
        private static PublisherSortMode s_LastAppliedPublisherSort = PublisherSortMode.None;

        static PackageManagerQOLExtension()
        {
            PackageManagerReflection.EnsureInitialized();
            PackageManagerQOLSettings.Changed += OnSettingsChanged;
            PackageManagerQOLSettings.CacheClearRequested += OnCacheClearRequested;
            PackageIconProvider.IconReady += OnIconReady;
            PackageIconProvider.OverviewHeroReady += OnOverviewHeroReady;
            PackageBulkImporter.StateChanged += OnBulkImportStateChanged;
            AssemblyReloadEvents.beforeAssemblyReload += Cleanup;
            EditorApplication.update += OnEditorUpdate;
            EditorApplication.delayCall += ScanForPackageManagerWindows;
        }

        private static void Cleanup()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= Cleanup;
            EditorApplication.update -= OnEditorUpdate;
            PackageManagerQOLSettings.Changed -= OnSettingsChanged;
            PackageManagerQOLSettings.CacheClearRequested -= OnCacheClearRequested;
            PackageIconProvider.IconReady -= OnIconReady;
            PackageIconProvider.OverviewHeroReady -= OnOverviewHeroReady;
            PackageBulkImporter.StateChanged -= OnBulkImportStateChanged;
            PackageManagerReflection.UnsubscribePackageEvents();
            PackageManagerReflection.FlushPublisherCache();

            foreach (var kv in s_Sessions)
            {
                CleanupSession(kv.Value);
            }
            s_Sessions.Clear();

            foreach (var kv in s_HookedListViews)
            {
                var rec = kv.Value;
                if (rec.Target != null && rec.Target.TryGetTarget(out var lv))
                {
                    if (lv.bindItem == rec.WrappedBind)
                    {
                        lv.bindItem = rec.OriginalBind;
                    }
                    if (rec.DetachCallback != null)
                    {
                        lv.UnregisterCallback(rec.DetachCallback);
                    }
                }
            }
            s_HookedListViews.Clear();

            foreach (var kv in s_HookedOverviewElements)
            {
                var rec = kv.Value;
                if (rec.Target != null && rec.Target.TryGetTarget(out var el))
                {
                    if (rec.GeometryCallback != null) el.UnregisterCallback(rec.GeometryCallback);
                    if (rec.DetachCallback != null) el.UnregisterCallback(rec.DetachCallback);
                }
            }
            s_HookedOverviewElements.Clear();
            s_ActiveItemsByUniqueId.Clear();
        }

        private static void CleanupSession(WindowSession session)
        {
            if (session == null || session.Root == null) return;
            if (session.RootMouseDownCallback != null)
            {
                session.Root.UnregisterCallback(session.RootMouseDownCallback, TrickleDown.TrickleDown);
                session.RootMouseDownCallback = null;
            }
            if (session.RootKeyDownCallback != null)
            {
                session.Root.UnregisterCallback(session.RootKeyDownCallback, TrickleDown.TrickleDown);
                session.RootKeyDownCallback = null;
            }
        }

        private static void OnEditorUpdate()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now < s_NextScanTime) return;
            s_NextScanTime = now + WindowScanIntervalSec;

            // 既に閉じられたウィンドウのセッションを掃除
            if (s_Sessions.Count > 0)
            {
                List<int> deadIds = null;
                foreach (var kv in s_Sessions)
                {
                    if (kv.Value.Window == null || kv.Value.Root == null || kv.Value.Root.panel == null)
                    {
                        if (deadIds == null) deadIds = new List<int>();
                        deadIds.Add(kv.Key);
                    }
                }
                if (deadIds != null)
                {
                    for (int i = 0; i < deadIds.Count; i++)
                    {
                        if (s_Sessions.TryGetValue(deadIds[i], out var deadSess))
                        {
                            CleanupSession(deadSess);
                        }
                        s_Sessions.Remove(deadIds[i]);
                    }
                    if (s_Sessions.Count == 0)
                    {
                        PackageManagerReflection.UnsubscribePackageEvents();
                        s_ActiveItemsByUniqueId.Clear();
                    }
                }

                // ダウンロード進行中または Queue ポップオーバー表示中は 0.5 秒ごとに進捗を更新
                foreach (var kv in s_Sessions)
                {
                    var sess = kv.Value;
                    if (sess.Window == null || sess.Root == null || sess.Root.panel == null) continue;
                    UpdateQueueButtonAndPopover(sess);
                }
            }

            // フォーカス中ウィンドウの軽量チェック
            var focused = EditorWindow.focusedWindow;
            if (focused != null && PackageManagerReflection.PackageManagerWindowType != null
                && PackageManagerReflection.PackageManagerWindowType.IsInstanceOfType(focused))
            {
                AttachToWindowIfNeeded(focused);
                return;
            }

            // 未アタッチの PackageManagerWindow を低頻度で検出（非フォーカス時フォールバック）
            if (s_Sessions.Count == 0 && now >= s_NextBackgroundScanTime)
            {
                s_NextBackgroundScanTime = now + BackgroundWindowScanIntervalSec;
                ScanForPackageManagerWindows();
            }
        }

        private static void ScanForPackageManagerWindows()
        {
            PackageManagerReflection.EnsureInitialized();
            var winType = PackageManagerReflection.PackageManagerWindowType;
            if (winType == null) return;

            var windows = Resources.FindObjectsOfTypeAll(winType);
            if (windows == null || windows.Length == 0) return;

            for (int i = 0; i < windows.Length; i++)
            {
                if (windows[i] is EditorWindow ew)
                {
                    AttachToWindowIfNeeded(ew);
                }
            }
        }

        private static void AttachToWindowIfNeeded(EditorWindow window)
        {
            if (window == null) return;
            int id = window.GetInstanceID();
            if (s_Sessions.TryGetValue(id, out var existing))
            {
                if (existing.Window != null && existing.Root == window.rootVisualElement && existing.Root != null && existing.Root.panel != null)
                {
                    return;
                }
                CleanupSession(existing);
                s_Sessions.Remove(id);
            }

            VisualElement root = window.rootVisualElement;
            if (root == null) return;

            var session = new WindowSession
            {
                Window = window,
                Root = root
            };
            s_Sessions[id] = session;

            EnsureStyleSheetAttached(root);
            EnsureToolbarControls(session);
            HookListViews(session);

            if (!session.EventsSubscribed)
            {
                session.EventsSubscribed = true;
                PackageManagerReflection.TryGetCurrentUnityOrder(out s_LastUnityOrderKey);
                PackageManagerReflection.SubscribePackageEvents(ScheduleRefreshAllSessions, OnFiltersChanged);
            }

            ScheduleRefresh(session);
        }

        private static void EnsureStyleSheetAttached(VisualElement root)
        {
            if (s_StyleSheet == null)
            {
                s_StyleSheet = PackageManagerQOLSettings.FindStyleSheet();
            }
            if (s_StyleSheet != null && !root.styleSheets.Contains(s_StyleSheet))
            {
                root.styleSheets.Add(s_StyleSheet);
            }

            bool dark = EditorGUIUtility.isProSkin;
            root.EnableInClassList("pmqol-dark", dark);
            root.EnableInClassList("pmqol-light", !dark);
        }

        #region Toolbar Button & Popover UI

        private static void EnsureToolbarControls(WindowSession session)
        {
            VisualElement root = session.Root;
            if (root == null) return;

            if (session.ToolbarButton == null || session.ToolbarButton.panel == null)
            {
                var existingBtn = root.Q<ToolbarButton>(ToolbarButtonName);
                if (existingBtn != null)
                {
                    existingBtn.RemoveFromHierarchy();
                }

                VisualElement toolbarHost = FindToolbarHost(root);
                if (toolbarHost != null)
                {
                    var btn = new ToolbarButton(() => TogglePopover(session))
                    {
                        name = ToolbarButtonName,
                        tooltip = "Package Manager QOL: Configure preview icons, layout, and compatibility indicators"
                    };
                    btn.AddToClassList("pmqol-toolbar-button");
                    UpdateToolbarButtonLabel(btn);

                    // toolbarSettingsMenu の直前、または右端へ挿入
                    var settingsMenu = toolbarHost.Q("toolbarSettingsMenu");
                    if (settingsMenu != null && settingsMenu.parent != null)
                    {
                        int idx = settingsMenu.parent.IndexOf(settingsMenu);
                        settingsMenu.parent.Insert(idx, btn);
                    }
                    else
                    {
                        toolbarHost.Add(btn);
                    }
                    session.ToolbarButton = btn;
                }
            }

            if (session.QueueButton == null || session.QueueButton.panel == null)
            {
                var existingQueueBtn = root.Q<ToolbarButton>(QueueButtonName);
                if (existingQueueBtn != null)
                {
                    existingQueueBtn.RemoveFromHierarchy();
                }

                VisualElement toolbarHost = FindToolbarHost(root);
                if (toolbarHost != null)
                {
                    var qBtn = new ToolbarButton(() => ToggleQueuePopover(session))
                    {
                        name = QueueButtonName,
                        text = "Queue \u25BE",
                        tooltip = "View active Asset Store downloads and bulk silent import queue"
                    };
                    qBtn.AddToClassList("pmqol-toolbar-button");

                    if (session.ToolbarButton != null && session.ToolbarButton.parent != null)
                    {
                        int idx = session.ToolbarButton.parent.IndexOf(session.ToolbarButton);
                        session.ToolbarButton.parent.Insert(idx, qBtn);
                    }
                    else
                    {
                        toolbarHost.Add(qBtn);
                    }
                    session.QueueButton = qBtn;
                }
            }

            if (session.QueuePopover == null || session.QueuePopover.panel == null)
            {
                var existingQPop = root.Q(QueuePopoverName);
                if (existingQPop != null) existingQPop.RemoveFromHierarchy();

                session.QueuePopover = BuildQueuePopover(session);
                session.QueuePopover.style.display = DisplayStyle.None;
                session.LastQueueRenderSignature = null;
                root.Add(session.QueuePopover);
            }

            if (session.Popover == null || session.Popover.panel == null)
            {
                var existingPop = root.Q(PopoverName);
                if (existingPop != null)
                {
                    existingPop.RemoveFromHierarchy();
                }

                session.Popover = BuildPopover(session);
                session.Popover.style.display = DisplayStyle.None;
                root.Add(session.Popover);
            }

            if (session.RootMouseDownCallback == null)
            {
                session.RootMouseDownCallback = evt =>
                {
                    var target = evt.target as VisualElement;
                    if (session.Popover != null && session.Popover.style.display != DisplayStyle.None)
                    {
                        if (target == null || (!IsDescendantOf(target, session.Popover) && !IsDescendantOf(target, session.ToolbarButton)))
                        {
                            session.Popover.style.display = DisplayStyle.None;
                        }
                    }
                    if (session.QueuePopover != null && session.QueuePopover.style.display != DisplayStyle.None)
                    {
                        if (target == null || (!IsDescendantOf(target, session.QueuePopover) && !IsDescendantOf(target, session.QueueButton)))
                        {
                            session.QueuePopover.style.display = DisplayStyle.None;
                        }
                    }
                };
                root.RegisterCallback(session.RootMouseDownCallback, TrickleDown.TrickleDown);
            }

            if (session.RootKeyDownCallback == null)
            {
                session.RootKeyDownCallback = evt =>
                {
                    if (evt.keyCode != KeyCode.Escape) return;
                    bool closedAny = false;
                    if (session.Popover != null && session.Popover.style.display != DisplayStyle.None)
                    {
                        session.Popover.style.display = DisplayStyle.None;
                        closedAny = true;
                    }
                    if (session.QueuePopover != null && session.QueuePopover.style.display != DisplayStyle.None)
                    {
                        session.QueuePopover.style.display = DisplayStyle.None;
                        closedAny = true;
                    }
                    if (closedAny)
                    {
                        evt.StopPropagation();
                    }
                };
                root.RegisterCallback(session.RootKeyDownCallback, TrickleDown.TrickleDown);
            }
        }

        private static VisualElement FindToolbarHost(VisualElement root)
        {
            if (PackageManagerReflection.PackageManagerToolbarType != null)
            {
                VisualElement found = null;
                root.Query<VisualElement>().ForEach(ve =>
                {
                    if (found == null && PackageManagerReflection.PackageManagerToolbarType.IsInstanceOfType(ve))
                    {
                        found = ve;
                    }
                });
                if (found != null) return found;
            }
            return root.Q("packageManagerToolbar") ?? root.Q<Toolbar>();
        }

        private static VisualElement BuildPopover(WindowSession session)
        {
            var pop = new VisualElement { name = PopoverName };
            pop.AddToClassList("pmqol-popover");

            var header = new Label("Package Manager QOL");
            header.AddToClassList("pmqol-popover-header");
            pop.Add(header);

            session.EnableToggle = new Toggle("Enable Enhancement") { value = PackageManagerQOLSettings.Enabled };
            session.EnableToggle.AddToClassList("pmqol-popover-row");
            session.EnableToggle.RegisterValueChangedCallback(evt => PackageManagerQOLSettings.Enabled = evt.newValue);
            pop.Add(session.EnableToggle);

            session.IconSizeSlider = new SliderInt("Icon Size", PackageManagerQOLSettings.MinIconSize, PackageManagerQOLSettings.MaxIconSize)
            {
                value = PackageManagerQOLSettings.IconSize,
                showInputField = true
            };
            session.IconSizeSlider.AddToClassList("pmqol-popover-row");
            session.IconSizeSlider.RegisterValueChangedCallback(evt => PackageManagerQOLSettings.IconSize = evt.newValue);
            pop.Add(session.IconSizeSlider);

            var presetRow = new VisualElement();
            presetRow.AddToClassList("pmqol-preset-row");
            int[] presets = { 32, 48, 56, 72 };
            for (int i = 0; i < presets.Length; i++)
            {
                int size = presets[i];
                var pBtn = new Button(() => PackageManagerQOLSettings.IconSize = size) { text = size + "px" };
                pBtn.AddToClassList("pmqol-preset-btn");
                presetRow.Add(pBtn);
            }
            session.PresetRow = presetRow;
            pop.Add(presetRow);

            session.FitModeField = new EnumField("Aspect Fit", PackageManagerQOLSettings.FitMode);
            session.FitModeField.AddToClassList("pmqol-popover-row");
            session.FitModeField.RegisterValueChangedCallback(evt =>
            {
                if (evt.newValue is IconFitMode mode) PackageManagerQOLSettings.FitMode = mode;
            });
            pop.Add(session.FitModeField);

            session.MultiLineToggle = new Toggle("Multi-line Names") { value = PackageManagerQOLSettings.MultiLineNames };
            session.MultiLineToggle.AddToClassList("pmqol-popover-row");
            session.MultiLineToggle.RegisterValueChangedCallback(evt => PackageManagerQOLSettings.MultiLineNames = evt.newValue);
            pop.Add(session.MultiLineToggle);

            session.MaxLinesSlider = new SliderInt("Max Lines", 2, 4)
            {
                value = PackageManagerQOLSettings.MaxNameLines,
                showInputField = true
            };
            session.MaxLinesSlider.AddToClassList("pmqol-popover-row");
            session.MaxLinesSlider.RegisterValueChangedCallback(evt => PackageManagerQOLSettings.MaxNameLines = evt.newValue);
            pop.Add(session.MaxLinesSlider);

            session.UpmIconsToggle = new Toggle("UPM Package Icons") { value = PackageManagerQOLSettings.ShowUpmIcons };
            session.UpmIconsToggle.AddToClassList("pmqol-popover-row");
            session.UpmIconsToggle.RegisterValueChangedCallback(evt => PackageManagerQOLSettings.ShowUpmIcons = evt.newValue);
            pop.Add(session.UpmIconsToggle);

            session.FallbackBadgesToggle = new Toggle("2-Letter Badges") { value = PackageManagerQOLSettings.ShowFallbackBadges };
            session.FallbackBadgesToggle.AddToClassList("pmqol-popover-row");
            session.FallbackBadgesToggle.RegisterValueChangedCallback(evt => PackageManagerQOLSettings.ShowFallbackBadges = evt.newValue);
            pop.Add(session.FallbackBadgesToggle);

            session.OverviewHeroToggle = new Toggle("Overview 1st Image") { value = PackageManagerQOLSettings.ShowOverviewHeroImage };
            session.OverviewHeroToggle.AddToClassList("pmqol-popover-row");
            session.OverviewHeroToggle.RegisterValueChangedCallback(evt => PackageManagerQOLSettings.ShowOverviewHeroImage = evt.newValue);
            pop.Add(session.OverviewHeroToggle);

            session.UnityVersionBadgeToggle = new Toggle("Unity Version Check") { value = PackageManagerQOLSettings.ShowUnityVersionBadge };
            session.UnityVersionBadgeToggle.AddToClassList("pmqol-popover-row");
            session.UnityVersionBadgeToggle.RegisterValueChangedCallback(evt => PackageManagerQOLSettings.ShowUnityVersionBadge = evt.newValue);
            pop.Add(session.UnityVersionBadgeToggle);

            session.RenderPipelineBadgeToggle = new Toggle("RP Check (Incomplete)") { value = PackageManagerQOLSettings.ShowRenderPipelineBadge };
            session.RenderPipelineBadgeToggle.AddToClassList("pmqol-popover-row");
            session.RenderPipelineBadgeToggle.RegisterValueChangedCallback(evt => PackageManagerQOLSettings.ShowRenderPipelineBadge = evt.newValue);
            pop.Add(session.RenderPipelineBadgeToggle);

            session.SortModeField = new EnumField("Sort by Publisher", PackageManagerQOLSettings.PublisherSort);
            session.SortModeField.AddToClassList("pmqol-popover-row");
            session.SortModeField.RegisterValueChangedCallback(evt =>
            {
                if (evt.newValue is PublisherSortMode mode) SetPublisherSortMode(mode);
            });
            pop.Add(session.SortModeField);

            var footer = new VisualElement();
            footer.AddToClassList("pmqol-popover-footer");

            var clearBtn = new Button(PackageManagerQOLSettings.RequestCacheClear) { text = "Clear Cache" };
            var prefsBtn = new Button(() =>
            {
                pop.style.display = DisplayStyle.None;
                SettingsService.OpenUserPreferences("Preferences/Package Manager QOL");
            }) { text = "Preferences..." };

            footer.Add(clearBtn);
            footer.Add(prefsBtn);
            pop.Add(footer);

            SyncPopoverControls(session);
            return pop;
        }

        private static void TogglePopover(WindowSession session)
        {
            if (session.Popover == null) return;
            bool show = session.Popover.style.display == DisplayStyle.None;
            if (show)
            {
                if (session.QueuePopover != null) session.QueuePopover.style.display = DisplayStyle.None;
                SyncPopoverControls(session);
            }
            session.Popover.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private static VisualElement BuildQueuePopover(WindowSession session)
        {
            var pop = new VisualElement { name = QueuePopoverName };
            pop.AddToClassList("pmqol-queue-popover");

            var headerRow = new VisualElement();
            headerRow.AddToClassList("pmqol-queue-header-row");

            var title = new Label("Download & Import Queue");
            title.AddToClassList("pmqol-popover-header");
            title.style.marginBottom = 0;
            headerRow.Add(title);

            var closeBtn = new Button(() => pop.style.display = DisplayStyle.None) { text = "\u00D7" };
            closeBtn.AddToClassList("pmqol-queue-small-btn");
            headerRow.Add(closeBtn);
            pop.Add(headerRow);

            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.AddToClassList("pmqol-queue-scroll");
            pop.Add(scroll);
            session.QueueScroll = scroll;

            return pop;
        }

        private static void ToggleQueuePopover(WindowSession session)
        {
            if (session.QueuePopover == null) return;
            bool show = session.QueuePopover.style.display == DisplayStyle.None;
            if (show)
            {
                if (session.Popover != null) session.Popover.style.display = DisplayStyle.None;
                session.QueuePopover.style.display = DisplayStyle.Flex;
                session.LastQueueRenderSignature = null;
                UpdateQueueButtonAndPopover(session);
            }
            else
            {
                session.QueuePopover.style.display = DisplayStyle.None;
            }
        }

        private static string BuildQueueSignature(
            List<DownloadQueueEntry> downloads,
            List<BulkQueueSnapshotItem> bulkItems,
            bool bulkRunning,
            int bulkDone,
            int bulkFailed,
            int bulkTotal,
            bool canRetryFailed)
        {
            var sb = new StringBuilder(256);
            sb.Append(downloads.Count).Append('|')
              .Append(bulkRunning ? '1' : '0').Append('|')
              .Append(bulkDone).Append('/').Append(bulkFailed).Append('/').Append(bulkTotal).Append('|')
              .Append(canRetryFailed ? '1' : '0').Append('|');

            for (int i = 0; i < downloads.Count; i++)
            {
                var d = downloads[i];
                int pct = Mathf.Clamp(Mathf.RoundToInt(d.Progress01 * 100f), 0, 100);
                sb.Append(d.ProductId).Append(':')
                  .Append(d.StateName).Append(':')
                  .Append(d.IsPaused ? 'P' : 'A').Append(':')
                  .Append(pct).Append(':')
                  .Append(d.DownloadedBytes / 65536L).Append('/')
                  .Append(d.TotalBytes / 65536L).Append(':')
                  .Append(d.ErrorMessage).Append(';');
            }

            sb.Append('#');
            for (int i = 0; i < bulkItems.Count; i++)
            {
                var b = bulkItems[i];
                sb.Append((int)b.Status).Append(':')
                  .Append(b.DisplayName).Append(':')
                  .Append(b.Detail).Append(';');
            }
            return sb.ToString();
        }

        private static void UpdateQueueButtonAndPopover(WindowSession session)
        {
            if (session == null || session.Root == null) return;

            List<DownloadQueueEntry> downloads = PackageManagerReflection.GetActiveDownloadQueue();
            List<BulkQueueSnapshotItem> bulkItems = PackageBulkImporter.GetQueueSnapshot(
                out bool bulkRunning, out int bulkDone, out int bulkFailed, out int bulkTotal);
            bool canRetryFailed = PackageBulkImporter.CanRetryFailed;

            int activeCount = downloads.Count + PackageBulkImporter.PendingCount;

            if (session.QueueButton != null)
            {
                string nextText = activeCount > 0 ? $"Queue ({activeCount}) \u25BE" : "Queue \u25BE";
                if (!string.Equals(session.QueueButton.text, nextText, StringComparison.Ordinal))
                {
                    session.QueueButton.text = nextText;
                }
                session.QueueButton.EnableInClassList("pmqol-queue-btn-active", activeCount > 0);
            }

            if (session.QueuePopover == null || session.QueuePopover.style.display == DisplayStyle.None || session.QueueScroll == null)
            {
                return;
            }

            string signature = BuildQueueSignature(downloads, bulkItems, bulkRunning, bulkDone, bulkFailed, bulkTotal, canRetryFailed);
            if (string.Equals(session.LastQueueRenderSignature, signature, StringComparison.Ordinal)
                && session.QueueScroll.childCount > 0)
            {
                return;
            }
            session.LastQueueRenderSignature = signature;

            Vector2 savedScroll = session.QueueScroll.scrollOffset;
            session.QueueScroll.Clear();

            if (downloads.Count == 0 && bulkItems.Count == 0)
            {
                var empty = new Label("No active downloads or queued imports.");
                empty.AddToClassList("pmqol-queue-empty");
                session.QueueScroll.Add(empty);
                return;
            }

            // 1. Active Unity Asset Store Downloads
            if (downloads.Count > 0)
            {
                var secRow = new VisualElement();
                secRow.AddToClassList("pmqol-queue-section-row");

                var secTitle = new Label($"Active Downloads ({downloads.Count})");
                secTitle.AddToClassList("pmqol-queue-section-title");
                secRow.Add(secTitle);

                if (downloads.Count > 1)
                {
                    var abortAllBtn = new Button(() =>
                    {
                        PackageManagerReflection.TryAbortAllDownloads();
                        session.LastQueueRenderSignature = null;
                        ScheduleRefresh(session);
                    }) { text = "Cancel All" };
                    abortAllBtn.AddToClassList("pmqol-queue-small-btn");
                    secRow.Add(abortAllBtn);
                }
                session.QueueScroll.Add(secRow);

                for (int i = 0; i < downloads.Count; i++)
                {
                    var d = downloads[i];
                    var row = new VisualElement();
                    row.AddToClassList("pmqol-queue-row");

                    var top = new VisualElement();
                    top.AddToClassList("pmqol-queue-row-top");

                    var nameLbl = new Label(d.DisplayName) { tooltip = d.DisplayName };
                    nameLbl.AddToClassList("pmqol-queue-name");
                    top.Add(nameLbl);

                    string pid = d.ProductId;
                    if (d.IsPaused)
                    {
                        var resumeBtn = new Button(() =>
                        {
                            PackageManagerReflection.TryResumeDownload(pid);
                            session.LastQueueRenderSignature = null;
                            UpdateQueueButtonAndPopover(session);
                        }) { text = "Resume" };
                        resumeBtn.AddToClassList("pmqol-queue-small-btn");
                        top.Add(resumeBtn);
                    }
                    else
                    {
                        var pauseBtn = new Button(() =>
                        {
                            PackageManagerReflection.TryPauseDownload(pid);
                            session.LastQueueRenderSignature = null;
                            UpdateQueueButtonAndPopover(session);
                        }) { text = "Pause" };
                        pauseBtn.AddToClassList("pmqol-queue-small-btn");
                        top.Add(pauseBtn);
                    }

                    var cancelBtn = new Button(() =>
                    {
                        PackageManagerReflection.TryAbortDownload(pid);
                        session.LastQueueRenderSignature = null;
                        UpdateQueueButtonAndPopover(session);
                    }) { text = "\u00D7", tooltip = "Cancel download" };
                    cancelBtn.AddToClassList("pmqol-queue-small-btn");
                    top.Add(cancelBtn);

                    row.Add(top);

                    int pct = Mathf.Clamp(Mathf.RoundToInt(d.Progress01 * 100f), 0, 100);
                    string sizePart = d.TotalBytes > 0 ? $"  ({FormatBytes(d.DownloadedBytes)} / {FormatBytes(d.TotalBytes)})" : string.Empty;
                    string metaText = !string.IsNullOrEmpty(d.ErrorMessage)
                        ? $"Error: {d.ErrorMessage}"
                        : (d.IsPaused
                            ? $"Paused • {pct}%{sizePart}"
                            : $"{d.StateName} • {pct}%{sizePart}");
                    var meta = new Label(metaText) { tooltip = metaText };
                    meta.AddToClassList("pmqol-queue-meta");
                    row.Add(meta);

                    var barBg = new VisualElement();
                    barBg.AddToClassList("pmqol-queue-bar-bg");
                    var barFill = new VisualElement();
                    barFill.AddToClassList("pmqol-queue-bar-fill");
                    barFill.style.width = Length.Percent(pct);
                    barBg.Add(barFill);
                    row.Add(barBg);

                    session.QueueScroll.Add(row);
                }
            }

            // 2. Bulk Silent Import Queue
            if (bulkItems.Count > 0)
            {
                var secRow = new VisualElement();
                secRow.AddToClassList("pmqol-queue-section-row");

                string failSuffix = bulkFailed > 0 ? $", {bulkFailed} failed" : string.Empty;
                var secTitle = new Label($"Bulk Silent Import ({bulkDone}/{bulkTotal}{failSuffix})");
                secTitle.AddToClassList("pmqol-queue-section-title");
                secRow.Add(secTitle);

                var secButtons = new VisualElement();
                secButtons.style.flexDirection = FlexDirection.Row;

                if (bulkRunning)
                {
                    var cancelQBtn = new Button(() =>
                    {
                        PackageBulkImporter.Cancel();
                        session.LastQueueRenderSignature = null;
                        UpdateQueueButtonAndPopover(session);
                    }) { text = "Cancel" };
                    cancelQBtn.AddToClassList("pmqol-queue-small-btn");
                    secButtons.Add(cancelQBtn);
                }
                else
                {
                    if (canRetryFailed)
                    {
                        var retryBtn = new Button(() =>
                        {
                            PackageBulkImporter.RetryFailed();
                            session.LastQueueRenderSignature = null;
                            UpdateQueueButtonAndPopover(session);
                        }) { text = "Retry Failed", tooltip = "Retry all failed or cancelled packages" };
                        retryBtn.AddToClassList("pmqol-queue-small-btn");
                        secButtons.Add(retryBtn);
                    }

                    var clearBtn = new Button(() =>
                    {
                        PackageBulkImporter.ClearHistory();
                        session.LastQueueRenderSignature = null;
                        UpdateQueueButtonAndPopover(session);
                    }) { text = "Clear" };
                    clearBtn.AddToClassList("pmqol-queue-small-btn");
                    secButtons.Add(clearBtn);
                }

                secRow.Add(secButtons);
                session.QueueScroll.Add(secRow);

                for (int i = 0; i < bulkItems.Count; i++)
                {
                    var b = bulkItems[i];
                    var row = new VisualElement();
                    row.AddToClassList("pmqol-queue-row");

                    string sym = b.Status == BulkItemStatus.Active ? "\u25B6 "
                        : b.Status == BulkItemStatus.Queued ? "\u2026 "
                        : b.Status == BulkItemStatus.Done ? "\u25CB "
                        : "\u00D7 ";

                    var nameLbl = new Label(sym + b.DisplayName) { tooltip = b.DisplayName };
                    nameLbl.AddToClassList("pmqol-queue-name");
                    row.Add(nameLbl);

                    var meta = new Label(b.Detail) { tooltip = b.Detail };
                    meta.AddToClassList("pmqol-queue-meta");
                    row.Add(meta);

                    session.QueueScroll.Add(row);
                }
            }

            session.QueueScroll.scrollOffset = savedScroll;
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024L) return bytes + " B";
            if (bytes < 1024L * 1024L) return (bytes / 1024f).ToString("0.0") + " KB";
            if (bytes < 1024L * 1024L * 1024L) return (bytes / (1024f * 1024f)).ToString("0.0") + " MB";
            return (bytes / (1024f * 1024f * 1024f)).ToString("0.00") + " GB";
        }

        private static void SyncPopoverControls(WindowSession session)
        {
            bool enabled = PackageManagerQOLSettings.Enabled;
            bool multiLine = PackageManagerQOLSettings.MultiLineNames;

            session.EnableToggle?.SetValueWithoutNotify(enabled);
            session.IconSizeSlider?.SetValueWithoutNotify(PackageManagerQOLSettings.IconSize);
            session.FitModeField?.SetValueWithoutNotify(PackageManagerQOLSettings.FitMode);
            session.MultiLineToggle?.SetValueWithoutNotify(multiLine);
            session.MaxLinesSlider?.SetValueWithoutNotify(PackageManagerQOLSettings.MaxNameLines);
            session.UpmIconsToggle?.SetValueWithoutNotify(PackageManagerQOLSettings.ShowUpmIcons);
            session.FallbackBadgesToggle?.SetValueWithoutNotify(PackageManagerQOLSettings.ShowFallbackBadges);
            session.OverviewHeroToggle?.SetValueWithoutNotify(PackageManagerQOLSettings.ShowOverviewHeroImage);
            session.UnityVersionBadgeToggle?.SetValueWithoutNotify(PackageManagerQOLSettings.ShowUnityVersionBadge);
            session.RenderPipelineBadgeToggle?.SetValueWithoutNotify(PackageManagerQOLSettings.ShowRenderPipelineBadge);
            session.SortModeField?.SetValueWithoutNotify(PackageManagerQOLSettings.PublisherSort);

            session.IconSizeSlider?.SetEnabled(enabled);
            session.PresetRow?.SetEnabled(enabled);
            session.FitModeField?.SetEnabled(enabled);
            session.MultiLineToggle?.SetEnabled(enabled);
            session.MaxLinesSlider?.SetEnabled(enabled && multiLine);
            session.UpmIconsToggle?.SetEnabled(enabled);
            session.FallbackBadgesToggle?.SetEnabled(enabled);
            session.OverviewHeroToggle?.SetEnabled(enabled);
            session.UnityVersionBadgeToggle?.SetEnabled(enabled);
            session.RenderPipelineBadgeToggle?.SetEnabled(enabled);
            session.SortModeField?.SetEnabled(enabled);

            UpdateToolbarButtonLabel(session.ToolbarButton);
        }

        private static void UpdateToolbarButtonLabel(ToolbarButton btn)
        {
            if (btn == null) return;
            if (PackageBulkImporter.IsRunning)
            {
                btn.text = "Importing... \u25BE";
                return;
            }
            btn.text = PackageManagerQOLSettings.Enabled
                ? $"Icons: {PackageManagerQOLSettings.IconSize}px \u25BE"
                : "Icons: Off \u25BE";
        }

        private static bool IsDescendantOf(VisualElement element, VisualElement ancestor)
        {
            if (element == null || ancestor == null) return false;
            var cur = element;
            while (cur != null)
            {
                if (cur == ancestor) return true;
                cur = cur.parent;
            }
            return false;
        }

        #endregion

        #region ListView & ScrollView Enhancement

        private static void HookListViews(WindowSession session)
        {
            if (session.Root == null) return;

            session.Root.Query<ListView>().ForEach(listView =>
            {
                if (PackageManagerReflection.PackageListViewType != null
                    && !PackageManagerReflection.PackageListViewType.IsInstanceOfType(listView))
                {
                    return;
                }

                int hash = listView.GetHashCode();
                if (!s_HookedListViews.TryGetValue(hash, out var existing)
                    || existing.Target == null
                    || !existing.Target.TryGetTarget(out var existingLv)
                    || !ReferenceEquals(existingLv, listView)
                    || listView.bindItem != existing.WrappedBind)
                {
                    var originalBind = listView.bindItem;
                    Action<VisualElement, int> wrappedBind = (element, index) =>
                    {
                        originalBind?.Invoke(element, index);
                        EnhancePackageItem(element, isVirtualizedList: true);
                    };

                    var record = new ListViewHookRecord
                    {
                        Target = new WeakReference<ListView>(listView),
                        OriginalBind = originalBind,
                        WrappedBind = wrappedBind
                    };

                    EventCallback<DetachFromPanelEvent> detachCb = null;
                    detachCb = _ =>
                    {
                        if (listView.bindItem == wrappedBind)
                        {
                            listView.bindItem = originalBind;
                        }
                        listView.UnregisterCallback(detachCb);
                        if (s_HookedListViews.TryGetValue(hash, out var current) && ReferenceEquals(current, record))
                        {
                            s_HookedListViews.Remove(hash);
                        }
                    };
                    record.DetachCallback = detachCb;

                    listView.bindItem = wrappedBind;
                    listView.RegisterCallback(detachCb);
                    s_HookedListViews[hash] = record;
                }

                SyncListViewRowHeight(listView, forceRefreshItems: false);
            });
        }

        private static void SyncListViewRowHeight(ListView listView, bool forceRefreshItems)
        {
            if (listView == null) return;
            float targetHeight = PackageManagerQOLSettings.GetTargetRowHeight();
            if (Mathf.Abs(listView.fixedItemHeight - targetHeight) > 0.5f)
            {
                listView.fixedItemHeight = targetHeight;
                listView.Rebuild();
            }
            else if (forceRefreshItems)
            {
                listView.RefreshItems();
            }
        }

        private static void OnSettingsChanged()
        {
            PackageIconProvider.EnforceMemoryBudget();

            if (s_LastAppliedPublisherSort == PublisherSortMode.None
                && PackageManagerQOLSettings.Enabled
                && PackageManagerQOLSettings.PublisherSort != PublisherSortMode.None)
            {
                PackageManagerReflection.TryGetCurrentUnityOrder(out s_LastUnityOrderKey);
            }
            else if (s_LastAppliedPublisherSort != PublisherSortMode.None
                && (PackageManagerQOLSettings.PublisherSort == PublisherSortMode.None || !PackageManagerQOLSettings.Enabled))
            {
                s_LastAppliedPublisherSort = PublisherSortMode.None;
                PackageManagerReflection.RequestCurrentPageRebuild();
            }

            foreach (var kv in s_Sessions)
            {
                var session = kv.Value;
                if (session.Window == null || session.Root == null) continue;
                SyncPopoverControls(session);
                ScheduleRefresh(session);
            }
        }

        private static void OnFiltersChanged()
        {
            if (PackageManagerReflection.TryGetCurrentUnityOrder(out string currentOrderKey))
            {
                if (!string.IsNullOrEmpty(s_LastUnityOrderKey)
                    && !string.Equals(currentOrderKey, s_LastUnityOrderKey, StringComparison.Ordinal)
                    && PackageManagerQOLSettings.PublisherSort != PublisherSortMode.None)
                {
                    // ユーザーが Unity 標準の Sort 項目を選んだ場合は Publisher Sort を解除する
                    s_LastUnityOrderKey = currentOrderKey;
                    s_LastAppliedPublisherSort = PublisherSortMode.None;
                    PackageManagerQOLSettings.PublisherSort = PublisherSortMode.None;
                    return;
                }
                s_LastUnityOrderKey = currentOrderKey;
            }
            ScheduleRefreshAllSessions();
        }

        private static void SetPublisherSortMode(PublisherSortMode mode)
        {
            if (PackageManagerQOLSettings.PublisherSort == mode)
            {
                ScheduleRefreshAllSessions();
                return;
            }
            PackageManagerReflection.TryGetCurrentUnityOrder(out s_LastUnityOrderKey);
            PackageManagerQOLSettings.PublisherSort = mode;
        }

        private static void OnCacheClearRequested()
        {
            ClearActiveImageReferences();
            PackageIconProvider.ClearAllCaches(clearDiskCache: true);
            ScheduleRefreshAllSessions();
        }

        private static void ClearActiveImageReferences()
        {
            foreach (var kv in s_Sessions)
            {
                var root = kv.Value.Root;
                if (root == null) continue;
                root.Query<Image>(IconImageName).ForEach(img => img.image = null);
                var heroImg = root.Q<Image>(OverviewHeroImageName);
                if (heroImg != null) heroImg.image = null;
            }
        }

        private static void ScheduleRefreshAllSessions()
        {
            foreach (var kv in s_Sessions)
            {
                ScheduleRefresh(kv.Value);
            }
        }

        private static void ScheduleRefresh(WindowSession session)
        {
            if (session == null || session.Root == null || session.RefreshScheduled) return;
            session.RefreshScheduled = true;

            session.Root.schedule.Execute(() =>
            {
                session.RefreshScheduled = false;
                if (session.Window == null || session.Root == null) return;
                RefreshSession(session);
            });
        }

        private static void RefreshSession(WindowSession session)
        {
            EnsureStyleSheetAttached(session.Root);
            EnsureToolbarControls(session);
            EnhanceToolbarOrdering(session);
            HookListViews(session);

            // Publisher Sort が有効な場合はリスト順序を並べ替える
            ApplyPublisherSortIfActive(session);

            // 仮想化 ListView（My Assets など）の行高さと可視要素を更新
            session.Root.Query<ListView>().ForEach(listView =>
            {
                if (PackageManagerReflection.PackageListViewType == null
                    || PackageManagerReflection.PackageListViewType.IsInstanceOfType(listView))
                {
                    SyncListViewRowHeight(listView, forceRefreshItems: true);
                }
            });

            // 非仮想化 ScrollView（In Project / Unity Registry / Built-in など）の全 PackageItem を更新
            session.Root.Query<VisualElement>().ForEach(ve =>
            {
                if (PackageManagerReflection.IsPackageItem(ve))
                {
                    bool isInListView = ve.GetFirstAncestorOfType<ListView>() != null;
                    EnhancePackageItem(ve, isVirtualizedList: isInListView);
                }
            });

            // 右ペインの Overview タブ（1枚目画像 + Supported Unity Version 判定バッジ）を更新
            EnhanceOverviewTab(session);

            // 複数選択時の Bulk Silent Import パネルを更新
            EnhanceMultiSelectPanel(session);

            // ツールバーの Queue ボタンとポップオーバーを更新
            UpdateQueueButtonAndPopover(session);
        }

        private static void OnBulkImportStateChanged()
        {
            foreach (var kv in s_Sessions)
            {
                var session = kv.Value;
                if (session.Window == null || session.Root == null) continue;
                UpdateToolbarButtonLabel(session.ToolbarButton);
                EnhanceMultiSelectPanel(session);
                session.LastQueueRenderSignature = null;
                UpdateQueueButtonAndPopover(session);
                session.Window.Repaint();
            }
        }

        private static void EnhanceMultiSelectPanel(WindowSession session)
        {
            if (session == null || session.Root == null) return;
            VisualElement foldoutsContainer = session.Root.Q("multiSelectFoldoutsContainer");
            if (foldoutsContainer == null) return;

            VisualElement panel = foldoutsContainer.Q(BulkImportPanelName);

            if (!PackageManagerQOLSettings.Enabled && !PackageBulkImporter.IsRunning)
            {
                if (panel != null) panel.style.display = DisplayStyle.None;
                return;
            }

            if (PackageBulkImporter.IsRunning)
            {
                bool isNewPanel = panel == null;
                if (isNewPanel)
                {
                    panel = new VisualElement { name = BulkImportPanelName };
                    panel.AddToClassList("pmqol-bulk-panel");
                }
                else
                {
                    panel.Clear();
                }

                panel.style.display = DisplayStyle.Flex;

                var header = new Label("Bulk Silent Import");
                header.AddToClassList("pmqol-bulk-header");
                panel.Add(header);

                var status = new Label(PackageBulkImporter.StatusSummary);
                status.AddToClassList("pmqol-bulk-status");
                panel.Add(status);

                var actions = new VisualElement();
                actions.AddToClassList("pmqol-bulk-actions");
                var cancelBtn = new Button(PackageBulkImporter.Cancel) { text = "Cancel" };
                cancelBtn.AddToClassList("pmqol-bulk-btn-cancel");
                actions.Add(cancelBtn);

                var viewQueueBtn = new Button(() => ToggleQueuePopover(session)) { text = "View Queue" };
                viewQueueBtn.AddToClassList("pmqol-bulk-btn-secondary");
                actions.Add(viewQueueBtn);
                panel.Add(actions);

                if (isNewPanel)
                {
                    foldoutsContainer.Insert(0, panel);
                }
                return;
            }

            List<SelectedImportCandidate> candidates = PackageManagerReflection.GetMultiSelectedAssetStoreCandidates();
            if (candidates.Count == 0)
            {
                if (panel != null) panel.style.display = DisplayStyle.None;
                return;
            }

            int readyCount = 0;
            int needDownloadCount = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                if (candidates[i].IsDownloaded) readyCount++;
                else if (candidates[i].CanDownload) needDownloadCount++;
            }

            if (readyCount == 0 && needDownloadCount == 0)
            {
                if (panel != null) panel.style.display = DisplayStyle.None;
                return;
            }

            bool isNewCandidatePanel = panel == null;
            if (isNewCandidatePanel)
            {
                panel = new VisualElement { name = BulkImportPanelName };
                panel.AddToClassList("pmqol-bulk-panel");
            }
            else
            {
                panel.Clear();
            }

            panel.style.display = DisplayStyle.Flex;

            var title = new Label("Bulk Silent Import (No Dialog)");
            title.AddToClassList("pmqol-bulk-header");
            panel.Add(title);

            string summaryText = needDownloadCount > 0
                ? $"{readyCount} ready on disk, {needDownloadCount} not downloaded"
                : $"{readyCount} package(s) ready to import without confirmation dialog";
            var summary = new Label(summaryText);
            summary.AddToClassList("pmqol-bulk-summary");
            panel.Add(summary);

            var btnRow = new VisualElement();
            btnRow.AddToClassList("pmqol-bulk-actions");

            if (readyCount > 0)
            {
                var importReadyBtn = new Button(() => PackageBulkImporter.StartBulkImport(candidates, includeNotDownloaded: false))
                {
                    text = $"Silent Import Ready ({readyCount})"
                };
                importReadyBtn.AddToClassList("pmqol-bulk-btn-primary");
                btnRow.Add(importReadyBtn);
            }

            if (needDownloadCount > 0)
            {
                var dlImportAllBtn = new Button(() => PackageBulkImporter.StartBulkImport(candidates, includeNotDownloaded: true))
                {
                    text = $"Download & Silent Import All ({readyCount + needDownloadCount})"
                };
                dlImportAllBtn.AddToClassList(readyCount > 0 ? "pmqol-bulk-btn-secondary" : "pmqol-bulk-btn-primary");
                btnRow.Add(dlImportAllBtn);
            }

            panel.Add(btnRow);

            if (isNewCandidatePanel)
            {
                foldoutsContainer.Insert(0, panel);
            }
        }

        #region Sort by Publisher Name (Products Alphabetical)

        private static void EnhanceToolbarOrdering(WindowSession session)
        {
            if (session == null || session.Root == null) return;
            ToolbarMenu orderingMenu = PackageManagerReflection.FindOrderingMenu(session.Root);
            if (orderingMenu == null || orderingMenu.menu == null) return;

            if (!PackageManagerQOLSettings.Enabled)
            {
                if (!string.IsNullOrEmpty(orderingMenu.text) && orderingMenu.text.StartsWith("Sort: Publisher", StringComparison.Ordinal))
                {
                    orderingMenu.text = "Sort";
                }
                return;
            }

            const string ascLabel = "Publisher \u2191";
            const string descLabel = "Publisher \u2193";

            bool hasPublisherItems = false;
            var items = orderingMenu.menu.MenuItems();
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] is DropdownMenuAction act && act.name == ascLabel)
                {
                    hasPublisherItems = true;
                    break;
                }
            }

            if (!hasPublisherItems)
            {
                orderingMenu.menu.AppendSeparator();
                orderingMenu.menu.AppendAction(
                    ascLabel,
                    _ => SetPublisherSortMode(PublisherSortMode.PublisherAsc),
                    _ => !PackageManagerQOLSettings.Enabled
                        ? DropdownMenuAction.Status.Hidden
                        : (PackageManagerQOLSettings.PublisherSort == PublisherSortMode.PublisherAsc
                            ? DropdownMenuAction.Status.Checked
                            : DropdownMenuAction.Status.Normal));
                orderingMenu.menu.AppendAction(
                    descLabel,
                    _ => SetPublisherSortMode(PublisherSortMode.PublisherDesc),
                    _ => !PackageManagerQOLSettings.Enabled
                        ? DropdownMenuAction.Status.Hidden
                        : (PackageManagerQOLSettings.PublisherSort == PublisherSortMode.PublisherDesc
                            ? DropdownMenuAction.Status.Checked
                            : DropdownMenuAction.Status.Normal));
            }

            if (PackageManagerQOLSettings.PublisherSort != PublisherSortMode.None)
            {
                orderingMenu.style.display = DisplayStyle.Flex;
                orderingMenu.text = PackageManagerQOLSettings.PublisherSort == PublisherSortMode.PublisherAsc
                    ? "Sort: Publisher \u2191"
                    : "Sort: Publisher \u2193";
            }
        }

        private static void ApplyPublisherSortIfActive(WindowSession session)
        {
            if (session == null || session.Root == null) return;
            if (!PackageManagerQOLSettings.Enabled || PackageManagerQOLSettings.PublisherSort == PublisherSortMode.None)
            {
                return;
            }

            bool descending = PackageManagerQOLSettings.PublisherSort == PublisherSortMode.PublisherDesc;
            s_LastAppliedPublisherSort = PackageManagerQOLSettings.PublisherSort;

            int fetchBudget = 12;
            var sortCache = new Dictionary<string, (string pub, string name)>(StringComparer.Ordinal);

            (string pub, string name) GetSortKey(string uid)
            {
                if (string.IsNullOrEmpty(uid)) return (string.Empty, string.Empty);
                if (sortCache.TryGetValue(uid, out var cached)) return cached;

                PackageManagerReflection.TryGetPackageSortInfo(uid, out string pub, out string name, out bool needsFetch);
                if (needsFetch && fetchBudget > 0)
                {
                    fetchBudget--;
                    PackageManagerReflection.RequestProductDetailsFetch(uid);
                }

                var entry = (pub ?? string.Empty, name ?? uid);
                sortCache[uid] = entry;
                return entry;
            }

            int CompareByUniqueId(string uidA, string uidB)
            {
                var a = GetSortKey(uidA);
                var b = GetSortKey(uidB);

                bool emptyA = string.IsNullOrEmpty(a.pub);
                bool emptyB = string.IsNullOrEmpty(b.pub);
                if (emptyA != emptyB)
                {
                    // Publisher 不明の項目は昇順・降順にかかわらず常に末尾へ
                    return emptyA ? 1 : -1;
                }

                if (!emptyA)
                {
                    int pubCmp = StringComparer.OrdinalIgnoreCase.Compare(a.pub, b.pub);
                    if (pubCmp != 0) return descending ? -pubCmp : pubCmp;
                }

                // 同一 Publisher 内では製品名を常にアルファベット順 (A -> Z) でソート
                int nameCmp = StringComparer.OrdinalIgnoreCase.Compare(a.name, b.name);
                if (nameCmp != 0) return nameCmp;

                return StringComparer.Ordinal.Compare(uidA ?? string.Empty, uidB ?? string.Empty);
            }

            int CompareVisualStates(object vsA, object vsB)
            {
                string uidA = PackageManagerReflection.GetVisualStateUniqueId(vsA);
                string uidB = PackageManagerReflection.GetVisualStateUniqueId(vsB);
                return CompareByUniqueId(uidA, uidB);
            }

            // 1. PageManager の VisualStateList をソート（キーボード移動・Shift 選択の整合性を維持）
            PackageManagerReflection.TrySortCurrentPageVisualStates(CompareVisualStates);

            // 2. 仮想化 ListView（My Assets 等）の itemsSource をソート
            session.Root.Query<ListView>().ForEach(listView =>
            {
                if (PackageManagerReflection.PackageListViewType != null
                    && !PackageManagerReflection.PackageListViewType.IsInstanceOfType(listView))
                {
                    return;
                }

                if (listView.itemsSource != null && PackageManagerReflection.SortIListInPlace(listView.itemsSource, CompareVisualStates))
                {
                    listView.RefreshItems();
                }
            });

            // 3. 非仮想化 ScrollView（In Project / Unity Registry / Built-in 等）の PackageGroup 内をソート
            session.Root.Query<VisualElement>(name: "groupContainer").ForEach(groupContainer =>
            {
                var pkgItems = new List<VisualElement>();
                foreach (var child in groupContainer.Children())
                {
                    if (PackageManagerReflection.IsPackageItem(child))
                    {
                        pkgItems.Add(child);
                    }
                }
                if (pkgItems.Count <= 1) return;

                var keyedItems = new List<(VisualElement el, string uid)>(pkgItems.Count);
                for (int i = 0; i < pkgItems.Count; i++)
                {
                    string uid = PackageManagerReflection.TryExtractPackageUniqueId(pkgItems[i], out string extractedUid)
                        ? extractedUid
                        : string.Empty;
                    keyedItems.Add((pkgItems[i], uid));
                }

                keyedItems.Sort((a, b) => CompareByUniqueId(a.uid, b.uid));

                bool changed = false;
                for (int i = 0; i < pkgItems.Count; i++)
                {
                    if (pkgItems[i] != keyedItems[i].el)
                    {
                        changed = true;
                        break;
                    }
                }
                if (!changed) return;

                for (int i = 0; i < keyedItems.Count; i++)
                {
                    keyedItems[i].el.BringToFront();
                }
            });
        }

        #endregion

        private static void OnOverviewHeroReady(string uniqueId)
        {
            if (string.IsNullOrEmpty(uniqueId)) return;
            foreach (var kv in s_Sessions)
            {
                var session = kv.Value;
                if (session.Window == null || session.Root == null) continue;
                var heroContainer = session.Root.Q(OverviewHeroContainerName);
                if (heroContainer != null && string.Equals(heroContainer.userData as string, uniqueId, StringComparison.Ordinal))
                {
                    EnhanceOverviewTab(session);
                    session.Window.Repaint();
                }
            }
        }

        #region Overview Hero Image & Supported Unity Version Badge

        private static void EnhanceOverviewTab(WindowSession session)
        {
            if (session == null || session.Root == null) return;
            VisualElement overviewContent = session.Root.Q("packageOverviewContent");
            if (overviewContent == null) return;

            int ovHash = overviewContent.GetHashCode();
            if (!s_HookedOverviewElements.TryGetValue(ovHash, out var existingOv)
                || existingOv.Target == null
                || !existingOv.Target.TryGetTarget(out var existingEl)
                || !ReferenceEquals(existingEl, overviewContent))
            {
                EventCallback<GeometryChangedEvent> geoCb = _ =>
                {
                    var heroContainer = overviewContent.Q(OverviewHeroContainerName);
                    if (heroContainer == null || heroContainer.style.display == DisplayStyle.None) return;
                    var heroImg = heroContainer.Q<Image>(OverviewHeroImageName);
                    if (heroImg != null && heroImg.image is Texture2D tex)
                    {
                        ApplyHeroImageSize(overviewContent, heroContainer, tex);
                    }
                };

                var record = new OverviewHookRecord
                {
                    Target = new WeakReference<VisualElement>(overviewContent),
                    GeometryCallback = geoCb
                };

                EventCallback<DetachFromPanelEvent> detachCb = null;
                detachCb = _ =>
                {
                    overviewContent.UnregisterCallback(geoCb);
                    overviewContent.UnregisterCallback(detachCb);
                    if (s_HookedOverviewElements.TryGetValue(ovHash, out var current) && ReferenceEquals(current, record))
                    {
                        s_HookedOverviewElements.Remove(ovHash);
                    }
                };
                record.DetachCallback = detachCb;

                overviewContent.RegisterCallback(geoCb);
                overviewContent.RegisterCallback(detachCb);
                s_HookedOverviewElements[ovHash] = record;
            }

            bool hasDetails = PackageManagerReflection.TryExtractSelectedDetailsData(session.Root, out PackageDetailsData details);
            UpdateOverviewHeroImage(session, overviewContent, hasDetails, details);
            int maxSubmittedUnityMajor = UpdateUnityVersionCompatBadge(overviewContent, hasDetails, details);
            UpdateRenderPipelineCompatBadge(overviewContent, hasDetails, details, maxSubmittedUnityMajor);
        }

        private static void UpdateOverviewHeroImage(WindowSession session, VisualElement overviewContent, bool hasDetails, in PackageDetailsData details)
        {
            VisualElement heroContainer = overviewContent.Q(OverviewHeroContainerName);

            if (!PackageManagerQOLSettings.Enabled
                || !PackageManagerQOLSettings.ShowOverviewHeroImage
                || !hasDetails
                || string.IsNullOrEmpty(details.HeroRawImageUrl))
            {
                if (heroContainer != null)
                {
                    heroContainer.style.display = DisplayStyle.None;
                }
                return;
            }

            Image heroImage;
            if (heroContainer == null)
            {
                heroContainer = new VisualElement
                {
                    name = OverviewHeroContainerName,
                    tooltip = "Click to open the Images tab"
                };
                heroContainer.AddToClassList("pmqol-overview-hero-container");

                heroImage = new Image { name = OverviewHeroImageName };
                heroImage.AddToClassList("pmqol-overview-hero-image");
                heroContainer.Add(heroImage);

                heroContainer.RegisterCallback<ClickEvent>(evt =>
                {
                    VisualElement rootEl = (evt.currentTarget as VisualElement)?.panel?.visualTree ?? session.Root;
                    PackageManagerReflection.TrySelectDetailsTab(rootEl, "images");
                });

                VisualElement detailDescription = overviewContent.Q("detailDescription");
                if (detailDescription != null && detailDescription.parent != null)
                {
                    int idx = detailDescription.parent.IndexOf(detailDescription);
                    detailDescription.parent.Insert(idx, heroContainer);
                }
                else
                {
                    overviewContent.Insert(0, heroContainer);
                }
            }
            else
            {
                heroImage = heroContainer.Q<Image>(OverviewHeroImageName);
                if (heroImage == null)
                {
                    heroImage = new Image { name = OverviewHeroImageName };
                    heroImage.AddToClassList("pmqol-overview-hero-image");
                    heroContainer.Add(heroImage);
                }
            }

            heroContainer.userData = details.UniqueId;

            Texture2D tex = PackageIconProvider.GetOverviewHeroImage(details, out bool isDownloading);
            if (tex != null && tex.width > 0 && tex.height > 0)
            {
                heroContainer.style.display = DisplayStyle.Flex;
                ApplyHeroImageSize(overviewContent, heroContainer, tex);
                heroImage.image = tex;
                heroImage.scaleMode = ScaleMode.ScaleToFit;
            }
            else if (isDownloading)
            {
                heroContainer.style.display = DisplayStyle.Flex;
                heroContainer.style.width = 240f;
                heroContainer.style.height = 135f;
                heroImage.image = null;
            }
            else
            {
                heroContainer.style.display = DisplayStyle.None;
                heroImage.image = null;
            }
        }

        private static void ApplyHeroImageSize(VisualElement overviewContent, VisualElement heroContainer, Texture2D tex)
        {
            float aspect = (float)tex.width / Mathf.Max(1, tex.height);
            float availableW = overviewContent.resolvedStyle.width - 24f;
            if (float.IsNaN(availableW) || availableW < 240f) availableW = 420f;
            const float maxH = 220f;
            float w = Mathf.Min(availableW, maxH * aspect);
            float h = w / Mathf.Max(0.25f, aspect);
            heroContainer.style.width = w;
            heroContainer.style.height = h;
        }

        private static int UpdateUnityVersionCompatBadge(VisualElement overviewContent, bool hasDetails, in PackageDetailsData details)
        {
            VisualElement unityVersionsContainer = overviewContent.Q("detailUnityVersionsContainer");
            if (unityVersionsContainer == null) return 0;

            Label badge = unityVersionsContainer.Q<Label>(CompatBadgeName);

            if (!PackageManagerQOLSettings.Enabled
                || !PackageManagerQOLSettings.ShowUnityVersionBadge
                || unityVersionsContainer.resolvedStyle.display == DisplayStyle.None)
            {
                if (badge != null) badge.style.display = DisplayStyle.None;
                return 0;
            }

            VisualElement unityVersionsEl = overviewContent.Q("detailUnityVersions");
            string fallbackText = GetElementText(unityVersionsEl);
            string fallbackTooltip = unityVersionsEl != null ? unityVersionsEl.tooltip : string.Empty;

            CompatLevel level = EvaluateUnityCompatibility(
                Application.unityVersion,
                hasDetails,
                details,
                fallbackText,
                fallbackTooltip,
                out string labelText,
                out string tooltipText,
                out int maxSubmittedMajor);

            if (level == CompatLevel.None)
            {
                if (badge != null) badge.style.display = DisplayStyle.None;
                return maxSubmittedMajor;
            }

            if (badge == null)
            {
                badge = new Label { name = CompatBadgeName };
                badge.AddToClassList("pmqol-compat-badge");

                if (unityVersionsEl != null && unityVersionsEl.parent == unityVersionsContainer)
                {
                    int idx = unityVersionsContainer.IndexOf(unityVersionsEl);
                    unityVersionsContainer.Insert(idx + 1, badge);
                }
                else
                {
                    unityVersionsContainer.Add(badge);
                }
            }

            unityVersionsContainer.style.flexWrap = Wrap.Wrap;
            unityVersionsContainer.style.alignItems = Align.Center;

            badge.style.display = DisplayStyle.Flex;
            badge.text = labelText;
            badge.tooltip = tooltipText;
            badge.EnableInClassList("pmqol-compat-ok", level == CompatLevel.Supported);
            badge.EnableInClassList("pmqol-compat-warn", level == CompatLevel.Caution);
            badge.EnableInClassList("pmqol-compat-ng", level == CompatLevel.Incompatible);
            return maxSubmittedMajor;
        }

        private static void UpdateRenderPipelineCompatBadge(VisualElement overviewContent, bool hasDetails, in PackageDetailsData details, int maxSubmittedUnityMajor)
        {
            VisualElement unityVersionsContainer = overviewContent.Q("detailUnityVersionsContainer");
            VisualElement fallbackRow = overviewContent.Q(RpFallbackRowName);

            if (!PackageManagerQOLSettings.Enabled || !PackageManagerQOLSettings.ShowRenderPipelineBadge || !hasDetails)
            {
                if (unityVersionsContainer != null)
                {
                    var existing = unityVersionsContainer.Q<Label>(RpBadgeName);
                    if (existing != null) existing.style.display = DisplayStyle.None;
                }
                if (fallbackRow != null) fallbackRow.style.display = DisplayStyle.None;
                return;
            }

            VisualElement descEl = overviewContent.Q("detailDescription");
            string fallbackDesc = GetElementText(descEl);

            CompatLevel level = EvaluateRenderPipelineCompatibility(
                details,
                fallbackDesc,
                maxSubmittedUnityMajor,
                out string labelText,
                out string tooltipText,
                out bool isExplicitInfo);

            bool hasVisibleUnityContainer = unityVersionsContainer != null && unityVersionsContainer.resolvedStyle.display != DisplayStyle.None;

            if (hasVisibleUnityContainer)
            {
                if (fallbackRow != null) fallbackRow.style.display = DisplayStyle.None;

                Label rpBadge = unityVersionsContainer.Q<Label>(RpBadgeName);
                if (rpBadge == null)
                {
                    rpBadge = new Label { name = RpBadgeName };
                    rpBadge.AddToClassList("pmqol-compat-badge");

                    VisualElement anchor = unityVersionsContainer.Q(CompatBadgeName) ?? unityVersionsContainer.Q("detailUnityVersions");
                    if (anchor != null && anchor.parent == unityVersionsContainer)
                    {
                        int idx = unityVersionsContainer.IndexOf(anchor);
                        unityVersionsContainer.Insert(idx + 1, rpBadge);
                    }
                    else
                    {
                        unityVersionsContainer.Add(rpBadge);
                    }
                }

                unityVersionsContainer.style.flexWrap = Wrap.Wrap;
                unityVersionsContainer.style.alignItems = Align.Center;

                rpBadge.style.display = DisplayStyle.Flex;
                rpBadge.text = labelText;
                rpBadge.tooltip = tooltipText;
                rpBadge.EnableInClassList("pmqol-compat-ok", level == CompatLevel.Supported);
                rpBadge.EnableInClassList("pmqol-compat-warn", level == CompatLevel.Caution);
                rpBadge.EnableInClassList("pmqol-compat-ng", level == CompatLevel.Incompatible);
            }
            else
            {
                if (unityVersionsContainer != null)
                {
                    var existing = unityVersionsContainer.Q<Label>(RpBadgeName);
                    if (existing != null) existing.style.display = DisplayStyle.None;
                }

                if (!isExplicitInfo)
                {
                    if (fallbackRow != null) fallbackRow.style.display = DisplayStyle.None;
                    return;
                }

                if (fallbackRow == null)
                {
                    fallbackRow = new VisualElement { name = RpFallbackRowName };
                    fallbackRow.style.flexDirection = FlexDirection.Row;
                    fallbackRow.style.flexWrap = Wrap.Wrap;
                    fallbackRow.style.marginTop = 4;
                    fallbackRow.style.marginBottom = 4;

                    if (descEl != null && descEl.parent != null)
                    {
                        int idx = descEl.parent.IndexOf(descEl);
                        descEl.parent.Insert(idx, fallbackRow);
                    }
                    else
                    {
                        overviewContent.Insert(0, fallbackRow);
                    }
                }

                fallbackRow.style.display = DisplayStyle.Flex;
                Label rpBadge = fallbackRow.Q<Label>(RpBadgeName);
                if (rpBadge == null)
                {
                    rpBadge = new Label { name = RpBadgeName };
                    rpBadge.AddToClassList("pmqol-compat-badge");
                    rpBadge.style.marginLeft = 0;
                    fallbackRow.Add(rpBadge);
                }

                rpBadge.text = labelText;
                rpBadge.tooltip = tooltipText;
                rpBadge.EnableInClassList("pmqol-compat-ok", level == CompatLevel.Supported);
                rpBadge.EnableInClassList("pmqol-compat-warn", level == CompatLevel.Caution);
                rpBadge.EnableInClassList("pmqol-compat-ng", level == CompatLevel.Incompatible);
            }
        }

        private static RenderPipelineKind DetectCurrentProjectRP(out string shortName, out string fullName)
        {
            RenderPipelineAsset rp = QualitySettings.renderPipeline != null
                ? QualitySettings.renderPipeline
                : GraphicsSettings.currentRenderPipeline;

            if (rp == null)
            {
                shortName = "BiRP";
                fullName = "BiRP (Built-in Render Pipeline)";
                return RenderPipelineKind.BiRP;
            }

            string typeName = rp.GetType().FullName ?? rp.GetType().Name;
            if (typeName.IndexOf("Universal", StringComparison.OrdinalIgnoreCase) >= 0
                || typeName.IndexOf("URP", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                shortName = "URP";
                fullName = "URP (Universal Render Pipeline)";
                return RenderPipelineKind.URP;
            }

            if (typeName.IndexOf("HighDefinition", StringComparison.OrdinalIgnoreCase) >= 0
                || typeName.IndexOf("HDRP", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                shortName = "HDRP";
                fullName = "HDRP (High Definition Render Pipeline)";
                return RenderPipelineKind.HDRP;
            }

            shortName = "SRP";
            fullName = "Custom SRP (" + rp.GetType().Name + ")";
            return RenderPipelineKind.CustomSRP;
        }

        private static CompatLevel EvaluateRenderPipelineCompatibility(
            in PackageDetailsData details,
            string fallbackDescText,
            int maxSubmittedUnityMajor,
            out string labelText,
            out string tooltipText,
            out bool isExplicitInfo)
        {
            RenderPipelineKind currentRp = DetectCurrentProjectRP(out string rpShort, out string rpFull);
            bool birp = false;
            bool urp = false;
            bool hdrp = false;
            bool isAgnostic = false;
            isExplicitInfo = false;

            string pkgName = details.PackageName ?? string.Empty;
            string category = details.Category ?? string.Empty;

            // 1. UPM パッケージ名・依存関係からの確定判定
            if (pkgName.IndexOf("render-pipelines.universal", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                urp = true;
                isExplicitInfo = true;
            }
            else if (pkgName.IndexOf("render-pipelines.high-definition", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                hdrp = true;
                isExplicitInfo = true;
            }
            else if (string.Equals(pkgName, "com.unity.postprocessing", StringComparison.OrdinalIgnoreCase))
            {
                birp = true;
                isExplicitInfo = true;
            }

            if (details.Dependencies != null)
            {
                for (int i = 0; i < details.Dependencies.Count; i++)
                {
                    string dep = details.Dependencies[i];
                    if (dep.IndexOf("render-pipelines.universal", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        urp = true;
                        isExplicitInfo = true;
                    }
                    else if (dep.IndexOf("render-pipelines.high-definition", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        hdrp = true;
                        isExplicitInfo = true;
                    }
                }
            }

            // 2. タイトル・説明文・リリースノートからのキーワード＋否定表現解析
            string desc = !string.IsNullOrEmpty(details.Description) ? details.Description : (fallbackDescText ?? string.Empty);
            string combinedRaw = (details.DisplayName ?? string.Empty) + "\n" + desc + "\n" + (details.ReleaseNotes ?? string.Empty);
            string cleanText = s_HtmlTagRegex.Replace(combinedRaw, " ");

            if (s_AllRpRegex.IsMatch(cleanText))
            {
                birp = true;
                urp = true;
                hdrp = true;
                isExplicitInfo = true;
            }
            else
            {
                if (s_BiRpRegex.IsMatch(cleanText)) { birp = true; isExplicitInfo = true; }
                if (s_UrpRegex.IsMatch(cleanText)) { urp = true; isExplicitInfo = true; }
                if (s_HdrpRegex.IsMatch(cleanText)) { hdrp = true; isExplicitInfo = true; }
            }

            // 否定・非対応の明記を反映
            if (s_NotBiRpRegex.IsMatch(cleanText)) birp = false;
            if (s_NotUrpRegex.IsMatch(cleanText)) urp = false;
            if (s_NotHdrpRegex.IsMatch(cleanText)) hdrp = false;

            // "URP only" / "HDRP only" / "Built-in only" の限定表現を反映
            if (s_UrpOnlyRegex.IsMatch(cleanText) && !s_BiRpRegex.IsMatch(details.DisplayName ?? string.Empty))
            {
                urp = true; birp = false; hdrp = false; isExplicitInfo = true;
            }
            else if (s_HdrpOnlyRegex.IsMatch(cleanText) && !s_BiRpRegex.IsMatch(details.DisplayName ?? string.Empty))
            {
                hdrp = true; birp = false; urp = false; isExplicitInfo = true;
            }
            else if (s_BiRpOnlyRegex.IsMatch(cleanText))
            {
                birp = true; urp = false; hdrp = false; isExplicitInfo = true;
            }

            // 3. 明記が無い場合のフォールバック（Unity 2018 以前の旧世代アセット / 非レンダリング系カテゴリ）
            if (!birp && !urp && !hdrp)
            {
                if (maxSubmittedUnityMajor > 0 && maxSubmittedUnityMajor < 2018)
                {
                    birp = true;
                    isExplicitInfo = true;
                }
                else if (IsRenderPipelineAgnostic(pkgName, category))
                {
                    isAgnostic = true;
                    birp = true;
                    urp = true;
                    hdrp = true;
                }
            }

            // ツールチップ生成
            var tip = new StringBuilder(192);
            tip.Append("Current Project: ").Append(rpFull);
            if (isAgnostic)
            {
                tip.Append("\nSupported Pipelines: All (Pipeline-independent)");
            }
            else if (!birp && !urp && !hdrp)
            {
                tip.Append("\nSupported Pipelines: Not specified in description");
            }
            else
            {
                tip.Append("\nDetected Pipeline Support:");
                tip.Append("\n  BiRP (Built-in): ").Append(birp ? "\u25CB Supported" : "\u00D7 Not listed");
                tip.Append("\n  URP (Universal): ").Append(urp ? "\u25CB Supported" : "\u00D7 Not listed");
                tip.Append("\n  HDRP (High Def): ").Append(hdrp ? "\u25CB Supported" : "\u00D7 Not listed");
            }
            tip.Append("\nSource: Package metadata & description");
            tooltipText = tip.ToString();

            if (isAgnostic)
            {
                labelText = $"\u25CB {rpShort} (All RPs)";
                return CompatLevel.Supported;
            }

            if (!birp && !urp && !hdrp)
            {
                labelText = $"\u25B3 {rpShort}? (RP Unspecified)";
                return CompatLevel.Caution;
            }

            var supportedList = new List<string>(3);
            if (birp) supportedList.Add("BiRP");
            if (urp) supportedList.Add("URP");
            if (hdrp) supportedList.Add("HDRP");
            string summary = supportedList.Count == 1
                ? supportedList[0] + " Only"
                : string.Join(" / ", supportedList);

            bool currentSupported =
                (currentRp == RenderPipelineKind.BiRP && birp)
                || (currentRp == RenderPipelineKind.URP && urp)
                || (currentRp == RenderPipelineKind.HDRP && hdrp);

            if (currentSupported)
            {
                labelText = $"\u25CB {rpShort} ({summary})";
                return CompatLevel.Supported;
            }

            if (currentRp == RenderPipelineKind.CustomSRP)
            {
                labelText = $"\u25B3 {rpShort} ({summary})";
                return CompatLevel.Caution;
            }

            labelText = $"\u00D7 {rpShort} ({summary})";
            return CompatLevel.Incompatible;
        }

        private static bool IsRenderPipelineAgnostic(string pkgName, string category)
        {
            string combined = ((pkgName ?? string.Empty) + " " + (category ?? string.Empty)).ToLowerInvariant();
            if (string.IsNullOrEmpty(combined)) return false;

            string[] agnosticKeywords =
            {
                "audio", "sound", "music", "tools", "scripting", "ai", "input", "network",
                "localization", "animation", ".ide.", "test-framework", "collections",
                "mathematics", "burst", "timeline", "nuget", "collab-proxy", "codecoverage", "physics"
            };
            for (int i = 0; i < agnosticKeywords.Length; i++)
            {
                if (combined.Contains(agnosticKeywords[i])) return true;
            }
            return false;
        }

        private static string GetElementText(VisualElement el)
        {
            if (el == null) return string.Empty;
            if (el is TextElement te) return te.text ?? string.Empty;
            if (el is INotifyValueChanged<string> strField) return strField.value ?? string.Empty;
            try
            {
                for (Type cur = el.GetType(); cur != null; cur = cur.BaseType)
                {
                    var valProp = cur.GetProperty("value", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly);
                    if (valProp != null)
                    {
                        return valProp.GetValue(el) as string ?? string.Empty;
                    }
                }
            }
            catch
            {
            }
            return string.Empty;
        }

        private static CompatLevel EvaluateUnityCompatibility(
            string currentUnityVersion,
            bool hasDetails,
            in PackageDetailsData details,
            string fallbackLabelText,
            string fallbackTooltip,
            out string labelText,
            out string tooltipText,
            out int maxSubmittedMajor)
        {
            labelText = string.Empty;
            tooltipText = string.Empty;
            maxSubmittedMajor = 0;

            if (!TryParseUnityVersion(currentUnityVersion, out UnityVer current))
            {
                return CompatLevel.None;
            }

            var submitted = new List<UnityVer>();
            bool hasMin = false;
            UnityVer minVer = default;

            if (hasDetails)
            {
                if (!string.IsNullOrEmpty(details.MinSupportedUnityVersion)
                    && TryParseUnityVersion(details.MinSupportedUnityVersion, out UnityVer parsedMin))
                {
                    minVer = parsedMin;
                    hasMin = true;
                }

                if (details.SupportedUnityVersions != null)
                {
                    for (int i = 0; i < details.SupportedUnityVersions.Count; i++)
                    {
                        if (TryParseUnityVersion(details.SupportedUnityVersions[i], out UnityVer v))
                        {
                            submitted.Add(v);
                        }
                    }
                }
            }

            // リフレクションで取れない場合のフォールバックとして、表示テキスト・ツールチップからパース
            if (!hasMin && !string.IsNullOrEmpty(fallbackLabelText) && TryParseUnityVersion(fallbackLabelText, out UnityVer labelMin))
            {
                minVer = labelMin;
                hasMin = true;
            }
            if (submitted.Count == 0 && !string.IsNullOrEmpty(fallbackTooltip))
            {
                foreach (Match m in s_UnityVersionRegex.Matches(fallbackTooltip))
                {
                    if (TryParseMatch(m, out UnityVer v))
                    {
                        submitted.Add(v);
                    }
                }
            }

            if (!hasMin && submitted.Count == 0)
            {
                return CompatLevel.None;
            }

            if (submitted.Count > 0)
            {
                submitted.Sort();
                if (!hasMin)
                {
                    minVer = submitted[0];
                    hasMin = true;
                }
            }
            else
            {
                submitted.Add(minVer);
            }

            UnityVer maxVer = submitted[submitted.Count - 1];
            maxSubmittedMajor = maxVer.Major;
            string curStr = !string.IsNullOrEmpty(currentUnityVersion) ? currentUnityVersion : current.ToString();

            var tipSb = new StringBuilder(128);
            tipSb.Append("Current Project: Unity ").Append(curStr);
            tipSb.Append("\nMinimum Required: Unity ").Append(minVer).Append(" or higher");
            if (submitted.Count > 0)
            {
                tipSb.Append("\nSubmitted Versions: ");
                for (int i = 0; i < submitted.Count; i++)
                {
                    if (i > 0) tipSb.Append(", ");
                    tipSb.Append(submitted[i]);
                }
            }
            tooltipText = tipSb.ToString();

            // 1. 赤 × : メジャー/マイナーが最低要件未満、または Unity 5.x 以前の旧世代アセット
            if (current.Major < minVer.Major || (current.Major == minVer.Major && current.Minor < minVer.Minor))
            {
                labelText = $"\u00D7 Incompatible (Requires {minVer}+)";
                return CompatLevel.Incompatible;
            }
            if (maxVer.Major < 2017 && current.Major >= 2019)
            {
                labelText = $"\u00D7 Legacy (Unity {maxVer})";
                return CompatLevel.Incompatible;
            }

            // 2. 黄 △ : 同じ Major.Minor だがパッチ番号が最低要件未満
            if (current.Major == minVer.Major && current.Minor == minVer.Minor && current.Patch < minVer.Patch)
            {
                labelText = $"\u25B3 Patch Below Min (Requires {minVer}+)";
                return CompatLevel.Caution;
            }

            // 3. 緑 ○ : 現在の Major.Minor で提出済み（かつパッチ要件を満たす）
            for (int i = 0; i < submitted.Count; i++)
            {
                UnityVer v = submitted[i];
                if (v.Major == current.Major && v.Minor == current.Minor && v.Patch <= current.Patch)
                {
                    labelText = "\u25CB Compatible";
                    return CompatLevel.Supported;
                }
            }

            // 4. 緑 ○ : 提出済みバージョンの範囲内（例: 2021.3 と 6000.0 で提出済みで現在 2022.3）
            if (current.CompareTo(minVer) >= 0 && current.CompareTo(maxVer) <= 0)
            {
                labelText = "\u25CB Compatible (In Range)";
                return CompatLevel.Supported;
            }

            // 5. 黄 △ : 最低要件は満たすが、最新提出バージョンより新しい Unity（上位互換）
            labelText = $"\u25B3 Forward Compat (Up to {maxVer})";
            return CompatLevel.Caution;
        }

        private static bool TryParseUnityVersion(string text, out UnityVer version)
        {
            version = default;
            if (string.IsNullOrEmpty(text)) return false;
            Match m = s_UnityVersionRegex.Match(text);
            return m.Success && TryParseMatch(m, out version);
        }

        private static bool TryParseMatch(Match m, out UnityVer version)
        {
            version = default;
            if (!int.TryParse(m.Groups[1].Value, out int major)) return false;
            if (!int.TryParse(m.Groups[2].Value, out int minor)) return false;
            int patch = 0;
            if (m.Groups[3].Success)
            {
                int.TryParse(m.Groups[3].Value, out patch);
            }
            version = new UnityVer { Major = major, Minor = minor, Patch = patch };
            return true;
        }

        #endregion

        private static void EnhancePackageItem(VisualElement itemElement, bool isVirtualizedList)
        {
            if (itemElement == null) return;

            VisualElement mainItem = itemElement.Q("mainItem");
            VisualElement leftContainer = itemElement.Q("leftContainer");
            Label nameLabel = itemElement.Q<Label>("packageName");
            if (mainItem == null || leftContainer == null || nameLabel == null) return;

            // 旧バージョンの角丸フレームが残っていれば除去してフラット構成へ移行する
            VisualElement legacyFrame = leftContainer.Q(LegacyIconFrameName);
            if (legacyFrame != null)
            {
                legacyFrame.RemoveFromHierarchy();
            }

            VisualElement expanderHidden = leftContainer.Q("expanderHidden");
            Image iconImage = leftContainer.Q<Image>(IconImageName);

            if (!PackageManagerQOLSettings.Enabled)
            {
                if (iconImage != null)
                {
                    iconImage.style.display = DisplayStyle.None;
                }
                Label disabledPubLabel = mainItem.Q<Label>(PublisherLabelName);
                if (disabledPubLabel != null)
                {
                    disabledPubLabel.style.display = DisplayStyle.None;
                }
                if (expanderHidden != null)
                {
                    expanderHidden.style.width = StyleKeyword.Null;
                    expanderHidden.style.marginLeft = StyleKeyword.Null;
                    expanderHidden.style.marginRight = StyleKeyword.Null;
                }
                mainItem.RemoveFromClassList("pmqol-row");
                mainItem.style.alignItems = StyleKeyword.Null;
                leftContainer.style.minWidth = StyleKeyword.Null;
                leftContainer.style.flexGrow = StyleKeyword.Null;
                leftContainer.style.flexShrink = StyleKeyword.Null;
                leftContainer.style.alignItems = StyleKeyword.Null;
                nameLabel.RemoveFromClassList("pmqol-name-multiline");
                nameLabel.style.whiteSpace = WhiteSpace.NoWrap;
                nameLabel.style.overflow = StyleKeyword.Null;
                nameLabel.style.textOverflow = StyleKeyword.Null;
                nameLabel.style.maxHeight = StyleKeyword.None;
                mainItem.style.height = PackageManagerQOLSettings.DefaultUnityRowHeight;
                mainItem.style.minHeight = PackageManagerQOLSettings.DefaultUnityRowHeight;
                mainItem.style.paddingTop = 0;
                mainItem.style.paddingBottom = 0;
                return;
            }

            if (expanderHidden != null)
            {
                expanderHidden.style.width = 0;
                expanderHidden.style.marginLeft = 0;
                expanderHidden.style.marginRight = 0;
            }

            if (iconImage == null)
            {
                iconImage = new Image { name = IconImageName };
                iconImage.AddToClassList("pmqol-icon-image");

                // Feature 行（leftMiddleContainer）と通常行（packageName）の両方に対応して直前へ挿入
                VisualElement insertTarget = leftContainer.Q("leftMiddleContainer") ?? (VisualElement)nameLabel;
                int insertIdx = leftContainer.IndexOf(insertTarget);
                if (insertIdx >= 0)
                {
                    leftContainer.Insert(insertIdx, iconImage);
                }
                else
                {
                    leftContainer.Add(iconImage);
                }
            }

            // 正方形プレビューアイコンサイズ（行の高さ一杯に表示）
            int iconSize = PackageManagerQOLSettings.IconSize;
            iconImage.style.display = DisplayStyle.Flex;
            iconImage.style.width = iconSize;
            iconImage.style.height = iconSize;
            iconImage.style.minWidth = iconSize;
            iconImage.style.maxWidth = iconSize;
            iconImage.style.minHeight = iconSize;
            iconImage.style.maxHeight = iconSize;

            // 行の高さ・区切り線・コンテナ整列
            float rowHeight = PackageManagerQOLSettings.GetTargetRowHeight();
            mainItem.AddToClassList("pmqol-row");
            mainItem.style.paddingTop = 0;
            mainItem.style.paddingBottom = 0;
            if (isVirtualizedList)
            {
                mainItem.style.height = rowHeight;
                mainItem.style.minHeight = rowHeight;
            }
            else
            {
                mainItem.style.minHeight = rowHeight;
                mainItem.style.height = StyleKeyword.Auto;
            }
            mainItem.style.alignItems = Align.Center;
            leftContainer.style.flexGrow = 1;
            leftContainer.style.flexShrink = 1;
            leftContainer.style.minWidth = 0;
            leftContainer.style.alignItems = Align.Center;

            // 複数行パッケージ名スタイル
            if (PackageManagerQOLSettings.MultiLineNames)
            {
                nameLabel.AddToClassList("pmqol-name-multiline");
                nameLabel.style.whiteSpace = WhiteSpace.Normal;
                nameLabel.style.overflow = Overflow.Hidden;
                nameLabel.style.textOverflow = TextOverflow.Ellipsis;
                nameLabel.style.maxHeight = PackageManagerQOLSettings.MaxNameLines * 16 + 2;
            }
            else
            {
                nameLabel.RemoveFromClassList("pmqol-name-multiline");
                nameLabel.style.whiteSpace = WhiteSpace.NoWrap;
                nameLabel.style.maxHeight = StyleKeyword.None;
                nameLabel.style.textOverflow = TextOverflow.Ellipsis;
            }

            // パッケージ情報を抽出してアイコンとツールチップを適用
            if (!PackageManagerReflection.TryExtractPackageData(itemElement, out PackageEntryData pkgData))
            {
                iconImage.style.display = DisplayStyle.None;
                return;
            }

            iconImage.userData = pkgData.UniqueId;
            TrackActiveItem(pkgData.UniqueId, itemElement);

            // 旧配置（leftContainer 内）の Publisher ラベルがあれば除去
            Label legacyPubLabel = leftContainer.Q<Label>(PublisherLabelName);
            if (legacyPubLabel != null)
            {
                legacyPubLabel.RemoveFromHierarchy();
            }

            // Publisher Sort 有効時は mainItem 内の versionLabel 直前（右寄せ）へ表示
            Label pubLabel = mainItem.Q<Label>(PublisherLabelName);
            if (PackageManagerQOLSettings.PublisherSort != PublisherSortMode.None)
            {
                if (pubLabel == null)
                {
                    pubLabel = new Label { name = PublisherLabelName };
                    pubLabel.AddToClassList("pmqol-publisher-label");
                    VisualElement versionLabel = mainItem.Q("versionLabel");
                    if (versionLabel != null && versionLabel.parent == mainItem)
                    {
                        int verIdx = mainItem.IndexOf(versionLabel);
                        mainItem.Insert(verIdx, pubLabel);
                    }
                    else
                    {
                        int leftIdx = mainItem.IndexOf(leftContainer);
                        if (leftIdx >= 0) mainItem.Insert(leftIdx + 1, pubLabel);
                        else mainItem.Add(pubLabel);
                    }
                }

                string pubName = pkgData.PublisherName;
                if (string.IsNullOrEmpty(pubName))
                {
                    PackageManagerReflection.TryGetPackageSortInfo(pkgData.UniqueId, out pubName, out _, out _);
                }
                pubLabel.text = string.IsNullOrEmpty(pubName) ? string.Empty : pubName;
                pubLabel.style.display = string.IsNullOrEmpty(pubName) ? DisplayStyle.None : DisplayStyle.Flex;
            }
            else if (pubLabel != null)
            {
                pubLabel.style.display = DisplayStyle.None;
            }

            Texture2D tex = PackageIconProvider.GetIcon(pkgData, out IconKind kind);
            ApplyIconTexture(iconImage, tex, kind, iconSize);

            string tooltip = BuildTooltip(pkgData);
            nameLabel.tooltip = tooltip;
            iconImage.tooltip = tooltip;
        }

        private static void ApplyIconTexture(Image iconImage, Texture2D tex, IconKind kind, int iconSize)
        {
            if (tex == null)
            {
                iconImage.image = null;
                iconImage.style.paddingTop = 0;
                iconImage.style.paddingBottom = 0;
                iconImage.style.paddingLeft = 0;
                iconImage.style.paddingRight = 0;
                iconImage.style.backgroundColor = EditorGUIUtility.isProSkin
                    ? new Color(0f, 0f, 0f, 0.18f)
                    : new Color(0f, 0f, 0f, 0.06f);
                return;
            }

            iconImage.image = tex;
            iconImage.style.backgroundColor = Color.clear;

            if (kind == IconKind.PaddedIcon)
            {
                int pad = Mathf.Max(4, Mathf.RoundToInt(iconSize * 0.18f));
                iconImage.style.paddingTop = pad;
                iconImage.style.paddingBottom = pad;
                iconImage.style.paddingLeft = pad;
                iconImage.style.paddingRight = pad;
                iconImage.scaleMode = ScaleMode.ScaleToFit;
                return;
            }

            iconImage.style.paddingTop = 0;
            iconImage.style.paddingBottom = 0;
            iconImage.style.paddingLeft = 0;
            iconImage.style.paddingRight = 0;

            switch (PackageManagerQOLSettings.FitMode)
            {
                case IconFitMode.Fit:
                    iconImage.scaleMode = ScaleMode.ScaleToFit;
                    break;
                case IconFitMode.Crop:
                default:
                    iconImage.scaleMode = ScaleMode.ScaleAndCrop;
                    break;
            }
        }

        private static void TrackActiveItem(string uniqueId, VisualElement itemElement)
        {
            if (string.IsNullOrEmpty(uniqueId) || itemElement == null) return;

            if (s_ActiveItemsByUniqueId.Count > ActiveItemsPruneThreshold)
            {
                PruneDeadActiveItems();
            }

            if (!s_ActiveItemsByUniqueId.TryGetValue(uniqueId, out var list))
            {
                list = new List<WeakReference<VisualElement>>(2);
                s_ActiveItemsByUniqueId[uniqueId] = list;
            }

            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (!list[i].TryGetTarget(out var existing) || existing.panel == null)
                {
                    list.RemoveAt(i);
                }
                else if (existing == itemElement)
                {
                    return;
                }
            }

            list.Add(new WeakReference<VisualElement>(itemElement));
        }

        private static void PruneDeadActiveItems()
        {
            List<string> emptyKeys = null;
            foreach (var kv in s_ActiveItemsByUniqueId)
            {
                var list = kv.Value;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    if (!list[i].TryGetTarget(out var existing) || existing.panel == null)
                    {
                        list.RemoveAt(i);
                    }
                }
                if (list.Count == 0)
                {
                    if (emptyKeys == null) emptyKeys = new List<string>();
                    emptyKeys.Add(kv.Key);
                }
            }
            if (emptyKeys != null)
            {
                for (int i = 0; i < emptyKeys.Count; i++)
                {
                    s_ActiveItemsByUniqueId.Remove(emptyKeys[i]);
                }
            }
        }

        private static void OnIconReady(string uniqueId)
        {
            if (string.IsNullOrEmpty(uniqueId)) return;
            if (!s_ActiveItemsByUniqueId.TryGetValue(uniqueId, out var list)) return;

            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (!list[i].TryGetTarget(out var itemElement) || itemElement.panel == null)
                {
                    list.RemoveAt(i);
                    continue;
                }

                Image iconImage = itemElement.Q<Image>(IconImageName);
                if (iconImage == null) continue;

                // 仮想化 ListView で別パッケージへ再利用されていないか確認
                if (!string.Equals(iconImage.userData as string, uniqueId, StringComparison.Ordinal))
                {
                    list.RemoveAt(i);
                    continue;
                }

                if (PackageManagerReflection.TryExtractPackageData(itemElement, out var pkgData))
                {
                    Texture2D tex = PackageIconProvider.GetIcon(pkgData, out IconKind kind);
                    ApplyIconTexture(iconImage, tex, kind, PackageManagerQOLSettings.IconSize);
                }
            }

            foreach (var kv in s_Sessions)
            {
                if (kv.Value.Window != null)
                {
                    kv.Value.Window.Repaint();
                }
            }

            if (list.Count == 0)
            {
                s_ActiveItemsByUniqueId.Remove(uniqueId);
            }
        }

        private static string BuildTooltip(in PackageEntryData pkg)
        {
            var sb = new StringBuilder(128);
            sb.Append(pkg.DisplayName);
            if (!string.IsNullOrEmpty(pkg.VersionString))
            {
                sb.Append(" (").Append(pkg.VersionString).Append(')');
            }
            if (!string.IsNullOrEmpty(pkg.Name) && !string.Equals(pkg.Name, pkg.DisplayName, StringComparison.Ordinal))
            {
                sb.Append('\n').Append(pkg.Name);
            }
            if (!string.IsNullOrEmpty(pkg.PublisherName))
            {
                sb.Append('\n').Append("Publisher: ").Append(pkg.PublisherName);
            }
            return sb.ToString();
        }

        #endregion
    }
}
#endif
