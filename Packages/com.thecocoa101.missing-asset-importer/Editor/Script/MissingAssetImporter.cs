#if UNITY_EDITOR
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Serialization;
using Debug = UnityEngine.Debug;

/// <summary>
/// Missing Asset Importer — Cocoa's Toolbox
/// Migrate先のプロジェクトにて、元プロジェクトから Import してきた Prefab で
/// Missing になっている不足アセットを元プロジェクトから検索し、
/// unitypackage 化して Import Unity Package ウィンドウを表示する。
/// </summary>
public class MissingAssetImporter : EditorWindow
{
    // ─────────────────────────────────────────────────────────
    //  定数・正規表現
    // ─────────────────────────────────────────────────────────

    private const string PREF_KEY_SOURCE_PATH = "CocoasToolbox.MissingAssetImporter.SourceProjectPath";
    private const string SESSION_PENDING_REIMPORT = "CocoasToolbox.MissingAssetImporter.PendingReimport";
    private const string SESSION_PENDING_PACKAGE_NAME = "CocoasToolbox.MissingAssetImporter.PendingPackageName";
    private const string SESSION_PENDING_IMPORT_STARTED = "CocoasToolbox.MissingAssetImporter.PendingImportStarted";

    private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

    private static readonly Regex GuidRegex = new Regex(
        @"(?<![a-zA-Z0-9_])(?:\\*[\""'])?(?:guid|GUID)(?:\\*[\""'])?\s*:\s*(?:\\*[\""'])?([0-9a-fA-F]{32})(?![0-9a-fA-F])",
        RegexOptions.Compiled);

    private static readonly Regex MetaOwnGuidRegex = new Regex(
        @"^guid:\s*([0-9a-fA-F]{32})\b",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex MissingPrefabNameGuidRegex = new Regex(
        @"Missing Prefab with guid:\s*([0-9a-fA-F]{32})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ShaderIncludeRegex = new Regex(
        @"^\s*#include(?:_with_pragmas)?\s+\""([^\""]+)\""",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex YamlDocHeaderRegex = new Regex(
        @"^---\s+!u!\d+\s+&(-?\d+)\b",
        RegexOptions.Compiled);

    private static readonly Regex YamlPrefabInstanceRefRegex = new Regex(
        @"m_PrefabInstance:\s*\{\s*fileID:\s*(-?\d+)\s*\}",
        RegexOptions.Compiled);

    private static readonly Regex YamlComponentRefRegex = new Regex(
        @"-\s*component:\s*\{\s*fileID:\s*(-?\d+)\s*\}",
        RegexOptions.Compiled);

    private static readonly Regex YamlAddedObjectRefRegex = new Regex(
        @"addedObject:\s*\{\s*fileID:\s*(-?\d+)\s*\}",
        RegexOptions.Compiled);

    private static readonly HashSet<string> BinaryMediaExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".tga", ".psd", ".tif", ".tiff", ".bmp", ".exr", ".hdr", ".dds", ".webp", ".gif", ".ico",
        ".fbx", ".obj", ".dae", ".3ds", ".dxf", ".blend", ".max", ".ma", ".mb", ".gltf", ".glb",
        ".wav", ".mp3", ".ogg", ".aiff", ".aif", ".flac", ".xm", ".mod", ".it", ".s3m",
        ".mp4", ".mov", ".avi", ".webm", ".asf", ".mpg", ".mpeg",
        ".ttf", ".otf", ".ttc", ".dfont",
        ".dll", ".so", ".dylib", ".exe", ".a", ".lib", ".aar", ".jar", ".zip"
    };

    private static readonly HashSet<string> ShaderCodeExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".shader", ".cginc", ".hlsl", ".glslinc", ".compute", ".raytrace"
    };

    private static readonly HashSet<string> JsonGuidExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".shadergraph", ".shadersubgraph", ".vfx", ".asmdef", ".asmref"
    };

    private static readonly HashSet<string> WindowsReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    // ─────────────────────────────────────────────────────────
    //  データ構造
    // ─────────────────────────────────────────────────────────

    private enum DestinationMode
    {
        KeepOriginalStructure = 0,
        CustomFolder = 1
    }

    [Serializable]
    private class ImportedRecord
    {
        public string Guid;
        public string DestAssetPath;
        public string SourceRelPath;
        public bool IsDirect;
        public bool RenamedForConflict;
    }

    [Serializable]
    private class PackageWarningRecord
    {
        public string PackageName;
        public string DisplayName;
        public string Version;
        public int ReferenceCount;
        public List<string> SampleAssets = new List<string>();
        [NonSerialized] public HashSet<string> MatchedGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    [Serializable]
    private class UnresolvedRecord
    {
        public string Guid;
        public string ReferrerInfo;
        public bool IsDirect = true;
    }

    [Serializable]
    private class PackageManifestStub
    {
        public string name;
        public string displayName;
        public string version;
    }

    private class SourceAssetEntry
    {
        public string Guid;
        public string RelPath;      // "Assets/..."
        public string FullPath;
        public string MetaFullPath;
        public bool IsDirectory;
    }

    private class SourcePackageEntry
    {
        public string Guid;
        public string PackageName;
        public string DisplayName;
        public string Version;
        public string AssetRelPath;
    }

    private class SourceProjectIndex
    {
        public string ProjectRoot;
        public string AssetsRoot;
        public Dictionary<string, SourceAssetEntry> AssetsByGuid = new Dictionary<string, SourceAssetEntry>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> GuidByAssetFullPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, SourcePackageEntry> PackagesByGuid = new Dictionary<string, SourcePackageEntry>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, SourcePackageEntry> PackagesByRelPath = new Dictionary<string, SourcePackageEntry>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, SourcePackageEntry> PackagesByName = new Dictionary<string, SourcePackageEntry>(StringComparer.OrdinalIgnoreCase);
        public int SkippedDirectoryCount;
    }

    private sealed class ProgressTracker
    {
        private const long UpdateIntervalMs = 60;
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private long _lastUpdateMs = -UpdateIntervalMs;

        public void Report(string info, float progress, bool force = false)
        {
            long elapsed = _stopwatch.ElapsedMilliseconds;
            if (!force && elapsed - _lastUpdateMs < UpdateIntervalMs)
                return;

            _lastUpdateMs = elapsed;
            if (EditorUtility.DisplayCancelableProgressBar("Missing Asset Importer", info, Mathf.Clamp01(progress)))
            {
                throw new OperationCanceledException();
            }
        }
    }

    private class UnityPackageItemEntry
    {
        public string Guid;
        public string DestAssetPath;
        public string SourceFullPath;
        public string MetaFullPath;
        public bool IsDirectory;
    }

    // ─────────────────────────────────────────────────────────
    //  シリアライズ状態（Domain Reload 後も維持）
    // ─────────────────────────────────────────────────────────

    [SerializeField] private string _sourceProjectInput = "";
    [FormerlySerializedAs("_targetPrefab")]
    [SerializeField] private UnityEngine.Object _targetObject = null;
    [SerializeField] private string _targetAssetPath = "";

    [SerializeField] private bool _foldOptions = false;
    [SerializeField] private bool _scanExistingDependencies = true;
    [SerializeField] private bool _includeTransitiveDeps = true;
    [SerializeField] private DestinationMode _destMode = DestinationMode.KeepOriginalStructure;
    [SerializeField] private string _customDestFolder = "Assets/ImportedMissing";

    [SerializeField] private Vector2 _scrollMain;
    [SerializeField] private bool _foldImported = true;
    [SerializeField] private bool _foldPackages = true;
    [SerializeField] private bool _foldUnresolved = false;

    [SerializeField] private List<ImportedRecord> _importedRecords = new List<ImportedRecord>();
    [SerializeField] private List<PackageWarningRecord> _packageWarnings = new List<PackageWarningRecord>();
    [SerializeField] private List<UnresolvedRecord> _unresolvedRecords = new List<UnresolvedRecord>();

    [SerializeField] private string _lastGeneratedPackagePath = "";
    [SerializeField] private bool _lastPackageImported = false;
    [SerializeField] private List<string> _pendingAffectedPaths = new List<string>();

    [SerializeField] private string _statusMessage = "";
    [SerializeField] private MessageType _statusType = MessageType.Info;

    // 元プロジェクトのインデックスキャッシュ（メモリ常駐）
    private static SourceProjectIndex _cachedIndex;

    // OnGUI での過剰なディスク I/O を防ぐためのソース検証キャッシュ
    [NonSerialized] private string _validatedInputSnapshot;
    [NonSerialized] private double _lastValidationTime = -10.0;
    [NonSerialized] private bool _lastValidationOk;
    [NonSerialized] private string _lastValidatedRoot;
    [NonSerialized] private string _lastValidationError;

    // GUIStyle キャッシュ
    private GUIStyle _getButtonStyle;
    private GUIStyle _badgeStyle;
    private GUIStyle _richMiniStyle;
    private GUIStyle _assetRowStyle;

    private GUIStyle GetButtonStyle => _getButtonStyle ?? (_getButtonStyle = new GUIStyle(GUI.skin.button)
    {
        fontSize = 13,
        fontStyle = FontStyle.Bold
    });

    private GUIStyle BadgeStyle => _badgeStyle ?? (_badgeStyle = new GUIStyle(EditorStyles.miniLabel)
    {
        alignment = TextAnchor.MiddleRight
    });

    private GUIStyle RichMiniStyle => _richMiniStyle ?? (_richMiniStyle = new GUIStyle(EditorStyles.miniLabel)
    {
        wordWrap = true
    });

    private GUIStyle AssetRowStyle => _assetRowStyle ?? (_assetRowStyle = new GUIStyle(EditorStyles.label)
    {
        clipping = TextClipping.Clip,
        wordWrap = false
    });

    // ─────────────────────────────────────────────────────────
    //  メニュー登録・初期化・パッケージインポート監視
    // ─────────────────────────────────────────────────────────

    [MenuItem("Tools/Cocoa's Toolbox/Missing Asset Importer")]
    public static void Open()
    {
        var win = GetWindow<MissingAssetImporter>(false, "Missing Asset Importer", true);
        win.minSize = new Vector2(420f, 440f);
        win.Show();
    }

    private void OnEnable()
    {
        minSize = new Vector2(420f, 440f);
        if (string.IsNullOrEmpty(_sourceProjectInput))
        {
            _sourceProjectInput = EditorPrefs.GetString(PREF_KEY_SOURCE_PATH, "");
        }
        InvalidateSourceValidationCache();
        RefreshTargetReferenceIfNeeded();
    }

    private void InvalidateSourceValidationCache()
    {
        _validatedInputSnapshot = null;
        _lastValidationTime = -10.0;
    }

    private bool GetCachedSourceProjectValidation(out string resolvedRoot, out string validationError)
    {
        double now = EditorApplication.timeSinceStartup;
        if (_validatedInputSnapshot == null ||
            !string.Equals(_validatedInputSnapshot, _sourceProjectInput ?? "", StringComparison.Ordinal) ||
            (now - _lastValidationTime) > 2.0)
        {
            _lastValidationOk = TryValidateSourceProject(_sourceProjectInput, out _lastValidatedRoot, out _, out _lastValidationError);
            _validatedInputSnapshot = _sourceProjectInput ?? "";
            _lastValidationTime = now;
        }

        resolvedRoot = _lastValidatedRoot;
        validationError = _lastValidationError;
        return _lastValidationOk;
    }

    /// <summary>
    /// Import Unity Package ウィンドウからのインポート完了（および C# スクリプトのコンパイル＆Domain Reload 完了後）を監視し、
    /// 対象 Prefab 等を再インポートして Missing 表示を確実に解消する。
    /// </summary>
    [InitializeOnLoadMethod]
    private static void RegisterPackageImportCallbacks()
    {
        AssetDatabase.importPackageStarted -= OnImportPackageStarted;
        AssetDatabase.importPackageStarted += OnImportPackageStarted;

        AssetDatabase.importPackageCompleted -= OnImportPackageCompleted;
        AssetDatabase.importPackageCompleted += OnImportPackageCompleted;

        AssetDatabase.importPackageCancelled -= OnImportPackageCancelled;
        AssetDatabase.importPackageCancelled += OnImportPackageCancelled;

        AssetDatabase.importPackageFailed -= OnImportPackageFailed;
        AssetDatabase.importPackageFailed += OnImportPackageFailed;

        EditorApplication.delayCall += RunPendingReimportsIfReady;
    }

    private static string StripUnityPackageExtension(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        string fileName = Path.GetFileName(name);
        const string ext = ".unitypackage";
        if (fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
        {
            return fileName.Substring(0, fileName.Length - ext.Length);
        }
        return fileName;
    }

    private static bool IsMatchingPendingPackage(string packageName)
    {
        string expected = SessionState.GetString(SESSION_PENDING_PACKAGE_NAME, "");
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(packageName))
            return false;

        string expectedBase = StripUnityPackageExtension(expected);
        string incomingBase = StripUnityPackageExtension(packageName);
        return string.Equals(expectedBase, incomingBase, StringComparison.OrdinalIgnoreCase);
    }

    private static void ClearPendingSessionState()
    {
        SessionState.EraseBool(SESSION_PENDING_IMPORT_STARTED);
        SessionState.EraseString(SESSION_PENDING_PACKAGE_NAME);
        SessionState.EraseString(SESSION_PENDING_REIMPORT);
    }

    private static void OnImportPackageStarted(string packageName)
    {
        if (!IsMatchingPendingPackage(packageName))
            return;

        SessionState.SetBool(SESSION_PENDING_IMPORT_STARTED, true);
    }

    private static void OnImportPackageCompleted(string packageName)
    {
        bool started = SessionState.GetBool(SESSION_PENDING_IMPORT_STARTED, false);
        string expected = SessionState.GetString(SESSION_PENDING_PACKAGE_NAME, "");

        if (!string.IsNullOrEmpty(expected) && !IsMatchingPendingPackage(packageName))
            return;
        if (string.IsNullOrEmpty(expected) && !started)
            return;

        SessionState.SetBool(SESSION_PENDING_IMPORT_STARTED, true);
        SessionState.EraseString(SESSION_PENDING_PACKAGE_NAME);

        if (EditorApplication.isCompiling || EditorApplication.isUpdating)
        {
            NotifyOpenWindowsImported("unitypackage のインポートが完了しました。コンパイル後に Prefab の参照を更新します…", MessageType.Info);
            EditorApplication.delayCall += RunPendingReimportsIfReady;
        }
        else
        {
            RunPendingReimportsIfReady();
        }
    }

    private static void OnImportPackageCancelled(string packageName)
    {
        if (!IsMatchingPendingPackage(packageName))
            return;

        ClearPendingSessionState();
        NotifyOpenWindowsStatus("unitypackage のインポートがキャンセルされました。結果欄の「インポート画面を開く」から再表示できます。", MessageType.Info);
    }

    private static void OnImportPackageFailed(string packageName, string errorMessage)
    {
        if (!IsMatchingPendingPackage(packageName))
            return;

        ClearPendingSessionState();
        NotifyOpenWindowsStatus($"unitypackage のインポートに失敗しました: {errorMessage}", MessageType.Error);
    }

    private static void RunPendingReimportsIfReady()
    {
        if (!SessionState.GetBool(SESSION_PENDING_IMPORT_STARTED, false))
            return;

        if (EditorApplication.isCompiling || EditorApplication.isUpdating)
        {
            EditorApplication.delayCall += RunPendingReimportsIfReady;
            return;
        }

        string raw = SessionState.GetString(SESSION_PENDING_REIMPORT, "");
        ClearPendingSessionState();

        if (!string.IsNullOrEmpty(raw))
        {
            var paths = raw.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (paths.Count > 0)
            {
                ReimportAssetPathsOrdered(paths);
            }
        }

        InternalEditorUtility.RepaintAllViews();
        NotifyOpenWindowsImported("unitypackage のインポートが完了し、Prefab の参照を更新しました。", MessageType.Info);
    }

    private static void NotifyOpenWindowsImported(string message, MessageType type)
    {
        var windows = Resources.FindObjectsOfTypeAll<MissingAssetImporter>();
        foreach (var win in windows)
        {
            if (win == null) continue;
            win._lastPackageImported = true;
            win.RefreshTargetReferenceIfNeeded();
            win.SetStatus(message, type);
        }
    }

    private static void NotifyOpenWindowsStatus(string message, MessageType type)
    {
        var windows = Resources.FindObjectsOfTypeAll<MissingAssetImporter>();
        foreach (var win in windows)
        {
            if (win == null) continue;
            win.SetStatus(message, type);
        }
    }

    // ─────────────────────────────────────────────────────────
    //  OnGUI
    // ─────────────────────────────────────────────────────────

    private void OnGUI()
    {
        _scrollMain = EditorGUILayout.BeginScrollView(_scrollMain);

        DrawHeader();
        EditorGUILayout.Space(6f);

        DrawSourceProjectSection();
        EditorGUILayout.Space(8f);

        DrawTargetPrefabSection();
        EditorGUILayout.Space(6f);

        DrawOptionsSection();
        EditorGUILayout.Space(10f);

        bool triggerGet = DrawGetButtonSection();

        EditorGUILayout.Space(6f);
        DrawResultsSection();

        EditorGUILayout.EndScrollView();

        if (!string.IsNullOrEmpty(_statusMessage))
        {
            EditorGUILayout.Space(4f);
            EditorGUILayout.HelpBox(_statusMessage, _statusType);
            EditorGUILayout.Space(4f);
        }

        if (triggerGet)
        {
            ExecuteGetMissingAssets();
            GUIUtility.ExitGUI();
        }
    }

    // ─────────────────────────────────────────────────────────
    //  UI セクション描画
    // ─────────────────────────────────────────────────────────

    private void DrawHeader()
    {
        EditorGUILayout.LabelField("Missing Asset Importer", EditorStyles.boldLabel);
        EditorGUILayout.LabelField("Cocoa's Toolbox", EditorStyles.miniLabel);
        var rect = GUILayoutUtility.GetRect(0f, 1f, GUILayout.ExpandWidth(true));
        EditorGUI.DrawRect(rect, EditorStyles.label.normal.textColor * 0.3f);
    }

    private void DrawSourceProjectSection()
    {
        EditorGUILayout.LabelField("① 元プロジェクトフォルダ", EditorStyles.boldLabel);

        using (new EditorGUI.IndentLevelScope())
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                string nextInput = EditorGUILayout.TextField("プロジェクトパス", _sourceProjectInput);
                if (EditorGUI.EndChangeCheck())
                {
                    SetSourceProjectPath(nextInput);
                }

                if (GUILayout.Button("…", GUILayout.Width(30f)))
                {
                    string initialDir = "";
                    if (!string.IsNullOrEmpty(_sourceProjectInput) && Directory.Exists(CleanPathInput(_sourceProjectInput)))
                    {
                        initialDir = CleanPathInput(_sourceProjectInput);
                    }
                    else
                    {
                        var currentRoot = Directory.GetParent(Application.dataPath);
                        if (currentRoot?.Parent != null)
                            initialDir = currentRoot.Parent.FullName;
                    }

                    string selected = EditorUtility.OpenFolderPanel("元プロジェクトのフォルダを選択", initialDir, "");
                    if (!string.IsNullOrEmpty(selected))
                    {
                        SetSourceProjectPath(selected);
                        GUIUtility.ExitGUI();
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(_sourceProjectInput))
            {
                EditorGUILayout.HelpBox(
                    "参照元となる元プロジェクトのルートフォルダ（または Assets フォルダ）を選択してください。",
                    MessageType.None);
            }
            else if (!GetCachedSourceProjectValidation(out string resolvedRoot, out string validationError))
            {
                EditorGUILayout.HelpBox(validationError, MessageType.Warning);
            }
            else
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    string projectName = Path.GetFileName(resolvedRoot.TrimEnd('/', '\\'));
                    bool isCached = _cachedIndex != null && PathsEqual(_cachedIndex.ProjectRoot, resolvedRoot);
                    string cacheNote = isCached
                        ? $"✓ 認識済み: {projectName} （Assets: {_cachedIndex.AssetsByGuid.Count} 件 / Packages: {_cachedIndex.PackagesByGuid.Count} 件）"
                        : $"✓ 認識済み: {projectName}";

                    EditorGUILayout.LabelField(cacheNote, EditorStyles.miniLabel);

                    if (isCached && GUILayout.Button("再読込", EditorStyles.miniButton, GUILayout.Width(56f)))
                    {
                        _cachedIndex = null;
                        InvalidateSourceValidationCache();
                        SetStatus("元プロジェクトのインデックスキャッシュをクリアしました。次回 GET 時に再走査します。", MessageType.Info);
                    }
                }
            }
        }
    }

    private void DrawTargetPrefabSection()
    {
        RefreshTargetReferenceIfNeeded();

        EditorGUILayout.LabelField("② Missing になっている Prefab", EditorStyles.boldLabel);

        using (new EditorGUI.IndentLevelScope())
        {
            using (new EditorGUILayout.VerticalScope())
            {
                EditorGUI.BeginChangeCheck();
                UnityEngine.Object nextObj = EditorGUILayout.ObjectField(
                    "Target Prefab", _targetObject, typeof(UnityEngine.Object), true);
                if (EditorGUI.EndChangeCheck())
                {
                    TryAssignTargetObject(nextObj);
                }

                if (_targetObject == null)
                {
                    EditorGUILayout.HelpBox(
                        "Project 内の Prefab アセット（Broken Prefab も開かずにそのまま D&D 可）や\n" +
                        "Prefab 編集画面 / Scene 上のオブジェクトをセットして「GET」ボタンを押すと、\n" +
                        "不足アセットを unitypackage 化してインポート画面を開きます。",
                        MessageType.None);
                }
                else if (IsBrokenPrefabAssetObject(_targetObject))
                {
                    EditorGUILayout.LabelField(
                        "⚠ Broken Prefab Asset を認識（開かずに YAML から直接解析します）",
                        EditorStyles.miniLabel);
                }
                else if (_targetObject is GameObject targetGo)
                {
                    PrefabStage stage = PrefabStageUtility.GetPrefabStage(targetGo);
                    if (stage != null && !string.IsNullOrEmpty(stage.assetPath))
                    {
                        EditorGUILayout.LabelField(
                            $"✓ Prefab 編集画面の元アセットを認識: {stage.assetPath}",
                            EditorStyles.miniLabel);
                    }
                }
            }

            Rect dropRect = GUILayoutUtility.GetLastRect();
            HandleTargetDragAndDrop(dropRect);
        }
    }

    private void RefreshTargetReferenceIfNeeded()
    {
        if (_targetObject != null)
        {
            if (string.IsNullOrEmpty(_targetAssetPath))
            {
                string currentPath = AssetDatabase.GetAssetPath(_targetObject);
                if (!string.IsNullOrEmpty(currentPath))
                    _targetAssetPath = currentPath;
            }
            return;
        }

        if (string.IsNullOrEmpty(_targetAssetPath))
            return;

        try
        {
            string full = GetCurrentProjectFullPath(_targetAssetPath);
            if (!string.IsNullOrEmpty(full) && File.Exists(full))
            {
                _targetObject = AssetDatabase.LoadMainAssetAtPath(_targetAssetPath);
            }
            else
            {
                _targetAssetPath = "";
            }
        }
        catch
        {
            _targetAssetPath = "";
        }
    }

    private void HandleTargetDragAndDrop(Rect dropRect)
    {
        Event evt = Event.current;
        if (evt == null) return;
        if (evt.type != EventType.DragUpdated && evt.type != EventType.DragPerform)
            return;
        if (!dropRect.Contains(evt.mousePosition))
            return;

        UnityEngine.Object validCandidate = null;
        if (DragAndDrop.objectReferences != null)
        {
            foreach (UnityEngine.Object obj in DragAndDrop.objectReferences)
            {
                if (obj != null && TryResolveAssignableTarget(obj, out UnityEngine.Object resolved, out _, out _))
                {
                    validCandidate = resolved;
                    break;
                }
            }
        }

        if (validCandidate == null && DragAndDrop.paths != null)
        {
            foreach (string p in DragAndDrop.paths)
            {
                if (string.IsNullOrEmpty(p)) continue;
                UnityEngine.Object loaded = AssetDatabase.LoadMainAssetAtPath(p);
                if (loaded != null && TryResolveAssignableTarget(loaded, out UnityEngine.Object resolved, out _, out _))
                {
                    validCandidate = resolved;
                    break;
                }
            }
        }

        if (validCandidate != null)
        {
            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (evt.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                TryAssignTargetObject(validCandidate);
            }
            evt.Use();
        }
        else
        {
            DragAndDrop.visualMode = DragAndDropVisualMode.Rejected;
            evt.Use();
        }
    }

    private void TryAssignTargetObject(UnityEngine.Object candidate)
    {
        if (TryResolveAssignableTarget(candidate, out UnityEngine.Object resolvedObj, out string resolvedPath, out string rejectReason))
        {
            _targetObject = resolvedObj;
            _targetAssetPath = resolvedPath ?? "";
        }
        else if (!string.IsNullOrEmpty(rejectReason))
        {
            SetStatus(rejectReason, MessageType.Warning);
        }
    }

    private static bool TryResolveAssignableTarget(
        UnityEngine.Object candidate,
        out UnityEngine.Object resolvedObj,
        out string resolvedAssetPath,
        out string rejectReason)
    {
        resolvedObj = null;
        resolvedAssetPath = "";
        rejectReason = null;

        if (candidate == null)
        {
            return true;
        }

        if (candidate is Component comp)
        {
            candidate = comp.gameObject;
        }

        string assetPath = AssetDatabase.GetAssetPath(candidate);
        if (!string.IsNullOrEmpty(assetPath))
        {
            if (AssetDatabase.IsValidFolder(assetPath))
            {
                rejectReason = "フォルダは指定できません。Prefab（Broken Prefab 含む）やアセット、または Scene 上のオブジェクトを指定してください。";
                return false;
            }

            if (!assetPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                rejectReason = "Assets フォルダ内のアセットを指定してください。";
                return false;
            }

            resolvedObj = candidate;
            resolvedAssetPath = assetPath;
            return true;
        }

        if (candidate is GameObject)
        {
            resolvedObj = candidate;
            resolvedAssetPath = "";
            return true;
        }

        rejectReason = "Prefab・アセット、または Scene / Prefab 編集画面上の GameObject を指定してください。";
        return false;
    }

    private void DrawOptionsSection()
    {
        _foldOptions = EditorGUILayout.Foldout(_foldOptions, "詳細設定", true);
        if (!_foldOptions) return;

        using (new EditorGUI.IndentLevelScope())
        {
            _scanExistingDependencies = EditorGUILayout.ToggleLeft(
                "参照先アセット（Material / Controller / Menu 等）内の Missing も検査する",
                _scanExistingDependencies);

            _includeTransitiveDeps = EditorGUILayout.ToggleLeft(
                "追加されるアセットがさらに参照する不足ファイルも連鎖的に取得する",
                _includeTransitiveDeps);

            EditorGUILayout.Space(2f);

            string[] modeLabels =
            {
                "元プロジェクトのフォルダ構成を維持 (Assets/...)",
                "指定フォルダ配下に保存"
            };
            _destMode = (DestinationMode)EditorGUILayout.Popup("保存先", (int)_destMode, modeLabels);

            if (_destMode == DestinationMode.CustomFolder)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    _customDestFolder = EditorGUILayout.TextField("保存先フォルダ", _customDestFolder);
                    if (GUILayout.Button("…", GUILayout.Width(30f)))
                    {
                        string abs = EditorUtility.OpenFolderPanel("保存先フォルダを選択", Application.dataPath, "");
                        if (!string.IsNullOrEmpty(abs))
                        {
                            string dataPath = Application.dataPath.Replace('\\', '/').TrimEnd('/');
                            string normAbs = abs.Replace('\\', '/').TrimEnd('/');
                            if (normAbs.Equals(dataPath, StringComparison.OrdinalIgnoreCase))
                            {
                                _customDestFolder = "Assets";
                            }
                            else if (normAbs.StartsWith(dataPath + "/", StringComparison.OrdinalIgnoreCase))
                            {
                                _customDestFolder = "Assets/" + normAbs.Substring(dataPath.Length + 1);
                            }
                            else
                            {
                                SetStatus("保存先は現在のプロジェクトの Assets フォルダ内を指定してください。", MessageType.Warning);
                            }
                            GUIUtility.ExitGUI();
                        }
                    }
                }

                if (!TryNormalizeCustomDestFolder(_customDestFolder, out _, out string destErr))
                {
                    EditorGUILayout.HelpBox(destErr, MessageType.Warning);
                }
            }
        }
    }

    private bool DrawGetButtonSection()
    {
        bool validSource = GetCachedSourceProjectValidation(out _, out _);
        bool validDest = _destMode != DestinationMode.CustomFolder ||
                         TryNormalizeCustomDestFolder(_customDestFolder, out _, out _);
        bool canGet = validSource && validDest && _targetObject != null && !EditorApplication.isCompiling;

        bool clicked = false;
        using (new EditorGUI.DisabledScope(!canGet))
        {
            if (GUILayout.Button("✦  GET  ✦", GetButtonStyle, GUILayout.Height(34f)))
            {
                clicked = true;
            }
        }

        if (EditorApplication.isCompiling)
        {
            EditorGUILayout.HelpBox("スクリプトのコンパイル中です。完了後に自動で Prefab を更新します…", MessageType.Info);
        }

        return clicked;
    }

    private void DrawResultsSection()
    {
        int importedCount = _importedRecords != null ? _importedRecords.Count : 0;
        int pkgCount = _packageWarnings != null ? _packageWarnings.Count : 0;
        int unresolvedCount = _unresolvedRecords != null ? _unresolvedRecords.Count : 0;

        if (importedCount > 0 || pkgCount > 0 || unresolvedCount > 0)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                string summaryLabel = $"解析結果: 検出 {importedCount} 件 / パッケージ不足 {pkgCount} 件 / 未解決 {unresolvedCount} 件";
                EditorGUILayout.LabelField(summaryLabel, EditorStyles.miniBoldLabel, GUILayout.MinWidth(40f), GUILayout.ExpandWidth(true));

                if (GUILayout.Button("レポートコピー", EditorStyles.miniButton, GUILayout.Width(86f)))
                {
                    CopyResultsReportToClipboard();
                }
            }
            EditorGUILayout.Space(2f);
        }

        // 1. 検出・追加対象のアセット一覧
        if (importedCount > 0)
        {
            string sectionLabel = _lastPackageImported
                ? $"追加されたアセット ({_importedRecords.Count} 件)"
                : $"検出された不足アセット ({_importedRecords.Count} 件)";

            _foldImported = EditorGUILayout.Foldout(_foldImported, sectionLabel, true);

            if (_foldImported)
            {
                using (new EditorGUILayout.VerticalScope("box"))
                {
                    if (!string.IsNullOrEmpty(_lastGeneratedPackagePath) && File.Exists(_lastGeneratedPackagePath))
                    {
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            string pkgStateLabel = _lastPackageImported
                                ? "✓ インポート済み"
                                : "unitypackage 生成済み";

                            EditorGUILayout.LabelField(
                                pkgStateLabel,
                                EditorStyles.miniBoldLabel,
                                GUILayout.MinWidth(40f),
                                GUILayout.ExpandWidth(true));

                            if (GUILayout.Button("インポート画面を開く", EditorStyles.miniButton, GUILayout.Width(118f)))
                            {
                                OpenImportPackageDialog(_lastGeneratedPackagePath, _pendingAffectedPaths);
                                SetStatus("Import Unity Package ウィンドウを開きました。", MessageType.Info);
                                GUIUtility.ExitGUI();
                            }

                            if (GUILayout.Button("別名で保存…", EditorStyles.miniButton, GUILayout.Width(76f)))
                            {
                                SaveGeneratedPackageAs(_lastGeneratedPackagePath);
                                GUIUtility.ExitGUI();
                            }
                        }

                        EditorGUILayout.Space(2f);
                    }

                    Texture fallbackIcon = EditorGUIUtility.IconContent("DefaultAsset Icon")?.image;

                    foreach (var rec in _importedRecords)
                    {
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            Texture icon = AssetDatabase.GetCachedIcon(rec.DestAssetPath) ?? fallbackIcon;
                            var content = new GUIContent(" " + rec.DestAssetPath, icon, $"GUID: {rec.Guid}\n元パス: {rec.SourceRelPath}");

                            if (GUILayout.Button(content, AssetRowStyle, GUILayout.MinWidth(40f), GUILayout.ExpandWidth(true), GUILayout.Height(18f)))
                            {
                                var obj = AssetDatabase.LoadMainAssetAtPath(rec.DestAssetPath);
                                if (obj != null)
                                {
                                    EditorGUIUtility.PingObject(obj);
                                    Selection.activeObject = obj;
                                }
                                else
                                {
                                    SetStatus("まだプロジェクトにインポートされていません。インポート画面から Import を実行してください。", MessageType.Info);
                                }
                            }

                            string tag = rec.IsDirect ? "[直接]" : "[依存]";
                            if (rec.RenamedForConflict) tag += " [別名保存]";
                            GUILayout.Label(tag, BadgeStyle, GUILayout.Width(rec.RenamedForConflict ? 96f : 44f));
                        }
                    }
                }
            }
        }

        // 2. パッケージ由来の不足参照（VCC / ALCOM 導入案内）
        if (_packageWarnings != null && _packageWarnings.Count > 0)
        {
            EditorGUILayout.Space(4f);
            _foldPackages = EditorGUILayout.Foldout(
                _foldPackages, $"不足パッケージの検出 ({_packageWarnings.Count} パッケージ)", true);

            if (_foldPackages)
            {
                using (new EditorGUILayout.VerticalScope("box"))
                {
                    EditorGUILayout.LabelField(
                        "以下の Missing 参照は元プロジェクトの Packages 内のアセットです。\n" +
                        "重複エラー防止のため unitypackage には含めていません。VCC / ALCOM 等からパッケージを導入してください。",
                        RichMiniStyle);
                    EditorGUILayout.Space(2f);

                    foreach (var pkg in _packageWarnings)
                    {
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            string title = string.IsNullOrEmpty(pkg.DisplayName)
                                ? pkg.PackageName
                                : $"{pkg.DisplayName} ({pkg.PackageName})";
                            if (!string.IsNullOrEmpty(pkg.Version))
                                title += $" v{pkg.Version}";

                            string sampleTooltip = (pkg.SampleAssets != null && pkg.SampleAssets.Count > 0)
                                ? "参照アセット例:\n" + string.Join("\n", pkg.SampleAssets)
                                : pkg.PackageName;
                            var pkgContent = new GUIContent($"• {title}  [{pkg.ReferenceCount} 件]", sampleTooltip);
                            EditorGUILayout.LabelField(pkgContent, EditorStyles.miniBoldLabel, GUILayout.MinWidth(40f), GUILayout.ExpandWidth(true));

                            if (GUILayout.Button("IDコピー", EditorStyles.miniButton, GUILayout.Width(60f)))
                            {
                                EditorGUIUtility.systemCopyBuffer = pkg.PackageName;
                                SetStatus($"パッケージID '{pkg.PackageName}' をクリップボードにコピーしました。", MessageType.Info);
                            }
                        }
                    }
                }
            }
        }

        // 3. 元プロジェクト内でも見つからなかった参照
        if (unresolvedCount > 0)
        {
            EditorGUILayout.Space(4f);
            _foldUnresolved = EditorGUILayout.Foldout(
                _foldUnresolved, $"元プロジェクト内でも見つからない参照 ({unresolvedCount} 件)", true);

            if (_foldUnresolved)
            {
                using (new EditorGUILayout.VerticalScope("box"))
                {
                    foreach (var un in _unresolvedRecords)
                    {
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            var content = new GUIContent(
                                $"• {un.ReferrerInfo}  (GUID: {un.Guid})",
                                $"参照元: {un.ReferrerInfo}\nGUID: {un.Guid}");
                            EditorGUILayout.LabelField(content, RichMiniStyle, GUILayout.MinWidth(40f), GUILayout.ExpandWidth(true));

                            string unTag = un.IsDirect ? "[直接]" : "[依存]";
                            GUILayout.Label(unTag, BadgeStyle, GUILayout.Width(42f));

                            if (GUILayout.Button("GUIDコピー", EditorStyles.miniButton, GUILayout.Width(70f)))
                            {
                                EditorGUIUtility.systemCopyBuffer = un.Guid;
                                SetStatus($"GUID '{un.Guid}' をクリップボードにコピーしました。", MessageType.Info);
                            }
                        }
                    }
                }
            }
        }
    }

    private void CopyResultsReportToClipboard()
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== Missing Asset Importer Report ===");
        sb.AppendLine($"Target: {(_targetObject != null ? _targetObject.name : _targetAssetPath)}");
        sb.AppendLine($"Source: {_sourceProjectInput}");
        sb.AppendLine($"Found: {_importedRecords.Count}, Missing Packages: {_packageWarnings.Count}, Unresolved: {_unresolvedRecords.Count}");

        if (_importedRecords.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("[Found Assets]");
            foreach (var rec in _importedRecords)
            {
                string tag = rec.IsDirect ? "Direct" : "Transitive";
                string renamed = rec.RenamedForConflict ? " [Renamed]" : "";
                sb.AppendLine($"- [{tag}]{renamed} {rec.DestAssetPath} (GUID: {rec.Guid})");
            }
        }

        if (_packageWarnings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("[Missing Packages]");
            foreach (var pkg in _packageWarnings)
            {
                string ver = string.IsNullOrEmpty(pkg.Version) ? "" : $" v{pkg.Version}";
                sb.AppendLine($"- {pkg.PackageName}{ver} ({pkg.DisplayName}) [{pkg.ReferenceCount} refs]");
            }
        }

        if (_unresolvedRecords.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("[Unresolved GUIDs]");
            foreach (var un in _unresolvedRecords)
            {
                string tag = un.IsDirect ? "Direct" : "Transitive";
                sb.AppendLine($"- [{tag}] {un.Guid} <- {un.ReferrerInfo}");
            }
        }

        EditorGUIUtility.systemCopyBuffer = sb.ToString();
        SetStatus("解析レポートをクリップボードにコピーしました。", MessageType.Info);
    }

    // ─────────────────────────────────────────────────────────
    //  メイン実行処理 — GET
    // ─────────────────────────────────────────────────────────

    /// <summary>
    /// Target Prefab と元プロジェクトを照合し、Missing になっている不足アセットを
    /// unitypackage 化して Import Unity Package ウィンドウを開く。
    /// </summary>
    public void ExecuteGetMissingAssets()
    {
        _importedRecords.Clear();
        _packageWarnings.Clear();
        _unresolvedRecords.Clear();
        _pendingAffectedPaths.Clear();
        _lastGeneratedPackagePath = "";
        _lastPackageImported = false;

        RefreshTargetReferenceIfNeeded();
        InvalidateSourceValidationCache();

        if (!TryValidateSourceProject(_sourceProjectInput, out string srcProjectRoot, out string srcAssetsRoot, out string err))
        {
            SetStatus(err, MessageType.Warning);
            return;
        }

        if (_targetObject == null)
        {
            SetStatus("Target Prefab がセットされていません。", MessageType.Warning);
            return;
        }

        if (_destMode == DestinationMode.CustomFolder)
        {
            if (!TryNormalizeCustomDestFolder(_customDestFolder, out string normalizedDestFolder, out string destErr))
            {
                SetStatus(destErr, MessageType.Warning);
                return;
            }
            _customDestFolder = normalizedDestFolder;
        }

        string packagePathToOpen = null;
        var progress = new ProgressTracker();

        try
        {
            // 1. 元プロジェクトの GUID インデックス取得（未構築なら構築）
            SourceProjectIndex index = GetOrBuildSourceIndex(srcProjectRoot, srcAssetsRoot, progress);

            var allImportedByGuid = new Dictionary<string, ImportedRecord>(StringComparer.OrdinalIgnoreCase);
            var allPackageHits = new Dictionary<string, PackageWarningRecord>(StringComparer.OrdinalIgnoreCase);
            var allUnresolved = new Dictionary<string, UnresolvedRecord>(StringComparer.OrdinalIgnoreCase);
            var allAffectedCurrentPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            progress.Report("Missing 参照を解析しています...", 0.35f, force: true);

            // 2. 現在プロジェクトの Target Prefab から Missing GUID を収集
            CollectMissingFromTarget(
                _targetObject,
                _scanExistingDependencies,
                index,
                progress,
                out Dictionary<string, HashSet<string>> missingGuidReferrers,
                out Dictionary<string, string> missingGuidContext,
                out HashSet<string> targetAssetPaths);

            foreach (var tp in targetAssetPaths)
                allAffectedCurrentPaths.Add(tp);

            progress.Report("元プロジェクトから不足アセットを収集しています...", 0.55f, force: true);

            // 3. 元プロジェクト内で解決 ＆ 連鎖依存アセットを収集
            ResolveInSourceProject(
                missingGuidReferrers,
                missingGuidContext,
                index,
                _includeTransitiveDeps,
                progress,
                out List<(SourceAssetEntry entry, bool isDirect)> resolvedToPackage,
                allPackageHits,
                allUnresolved);

            // 参照元となっていた現在プロジェクトのアセットをインポート後の再更新対象に記録
            foreach (var kv in missingGuidReferrers)
            {
                if (index.AssetsByGuid.ContainsKey(kv.Key))
                {
                    foreach (var refPath in kv.Value)
                        allAffectedCurrentPaths.Add(refPath);
                }
            }

            // 4. 検出された不足アセットを .unitypackage として生成
            if (resolvedToPackage.Count > 0)
            {
                packagePathToOpen = BuildUnityPackageFromSource(
                    resolvedToPackage,
                    index,
                    progress,
                    allImportedByGuid,
                    allAffectedCurrentPaths);

                _lastGeneratedPackagePath = packagePathToOpen ?? "";
                _pendingAffectedPaths = allAffectedCurrentPaths.ToList();
            }

            // 5. UI 表示用にリスト整形
            _importedRecords = allImportedByGuid.Values
                .OrderByDescending(r => r.IsDirect)
                .ThenBy(r => r.DestAssetPath, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _packageWarnings = allPackageHits.Values
                .OrderByDescending(p => p.ReferenceCount)
                .ThenBy(p => p.PackageName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _unresolvedRecords = allUnresolved.Values
                .OrderByDescending(u => u.IsDirect)
                .ThenBy(u => u.ReferrerInfo, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _foldImported = _importedRecords.Count > 0;
            _foldPackages = _packageWarnings.Count > 0;
            _foldUnresolved = _unresolvedRecords.Count > 0 && _importedRecords.Count == 0;

            // 6. ステータスメッセージ生成
            BuildCompletionStatus();
        }
        catch (OperationCanceledException)
        {
            SetStatus("処理をキャンセルしました。", MessageType.Info);
            packagePathToOpen = null;
        }
        catch (Exception ex)
        {
            SetStatus($"エラーが発生しました: {ex.Message}", MessageType.Error);
            Debug.LogException(ex);
            packagePathToOpen = null;
        }
        finally
        {
            EditorUtility.ClearProgressBar();
        }

        // 7. プログレスバーを閉じた後に Import Unity Package ウィンドウを開く
        if (!string.IsNullOrEmpty(packagePathToOpen) && File.Exists(packagePathToOpen))
        {
            OpenImportPackageDialog(packagePathToOpen, _pendingAffectedPaths);
        }
    }

    private static void OpenImportPackageDialog(string packagePath, IEnumerable<string> affectedPaths)
    {
        if (string.IsNullOrEmpty(packagePath) || !File.Exists(packagePath))
            return;

        string pkgName = StripUnityPackageExtension(packagePath);
        string joinedPaths = affectedPaths != null
            ? string.Join("\n", affectedPaths.Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase))
            : "";

        SessionState.SetString(SESSION_PENDING_PACKAGE_NAME, pkgName);
        SessionState.SetString(SESSION_PENDING_REIMPORT, joinedPaths);
        SessionState.SetBool(SESSION_PENDING_IMPORT_STARTED, false);

        AssetDatabase.ImportPackage(packagePath, true);
    }

    private void SaveGeneratedPackageAs(string sourcePackagePath)
    {
        if (string.IsNullOrEmpty(sourcePackagePath) || !File.Exists(sourcePackagePath))
        {
            SetStatus("保存元の unitypackage ファイルが見つかりません。再度 GET を実行してください。", MessageType.Warning);
            return;
        }

        string defaultName = Path.GetFileName(sourcePackagePath);
        string initialDir = Directory.GetParent(Application.dataPath)?.FullName ?? "";
        string savePath = EditorUtility.SaveFilePanel(
            "unitypackage を保存",
            initialDir,
            defaultName,
            "unitypackage");

        if (string.IsNullOrEmpty(savePath))
            return;

        try
        {
            CopyFileShared(sourcePackagePath, savePath);
            SetStatus($"unitypackage を保存しました: {savePath}", MessageType.Info);
        }
        catch (Exception ex)
        {
            SetStatus($"unitypackage の保存に失敗しました: {ex.Message}", MessageType.Error);
            Debug.LogException(ex);
        }
    }

    private void BuildCompletionStatus()
    {
        int importedCount = _importedRecords.Count;
        int pkgCount = _packageWarnings.Count;
        int unresolvedCount = _unresolvedRecords.Count;

        if (importedCount == 0 && pkgCount == 0 && unresolvedCount == 0)
        {
            SetStatus("Missing になっているアセットはありませんでした。", MessageType.Info);
            return;
        }

        var parts = new List<string>();
        if (importedCount > 0)
            parts.Add($"{importedCount} 件の不足アセットを unitypackage 化しました。インポート画面から Import してください");
        else
            parts.Add("Assets から追加可能な不足ファイルはありませんでした");

        if (pkgCount > 0)
            parts.Add($"不足パッケージ {pkgCount} 件あり");
        if (unresolvedCount > 0)
            parts.Add($"元プロジェクト不在 {unresolvedCount} 件");

        MessageType msgType = (pkgCount > 0 || unresolvedCount > 0) && importedCount == 0
            ? MessageType.Warning
            : MessageType.Info;

        string summary = string.Join(" / ", parts);
        SetStatus(summary, msgType);
        Debug.Log($"[MissingAssetImporter] {summary}");
    }

    // ─────────────────────────────────────────────────────────
    //  Step 1: 元プロジェクトの検証 ＆ GUID インデックス構築
    // ─────────────────────────────────────────────────────────

    private void SetSourceProjectPath(string rawPath)
    {
        string cleaned = CleanPathInput(rawPath);
        if (TryNormalizeSourceProjectRoot(cleaned, out string normalizedRoot))
        {
            cleaned = normalizedRoot;
        }

        _sourceProjectInput = cleaned;
        EditorPrefs.SetString(PREF_KEY_SOURCE_PATH, _sourceProjectInput);
        InvalidateSourceValidationCache();
    }

    private static string CleanPathInput(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        return raw.Trim().Trim('"').Trim();
    }

    private static bool TryNormalizeSourceProjectRoot(string path, out string projectRoot)
    {
        projectRoot = null;
        if (string.IsNullOrWhiteSpace(path)) return false;

        try
        {
            string full = Path.GetFullPath(path);
            string root = Path.GetPathRoot(full);
            if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            {
                full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            if (!Directory.Exists(full)) return false;

            // ルート直下に Assets がある場合
            string subAssets = Path.Combine(full, "Assets");
            if (Directory.Exists(subAssets))
            {
                projectRoot = full;
                return true;
            }

            // ユーザーが誤って Assets フォルダ自体を選択した場合
            string dirName = Path.GetFileName(full);
            if (string.Equals(dirName, "Assets", StringComparison.OrdinalIgnoreCase))
            {
                DirectoryInfo parent = Directory.GetParent(full);
                if (parent != null && Directory.Exists(parent.FullName))
                {
                    projectRoot = parent.FullName;
                    return true;
                }
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    private static bool TryValidateSourceProject(
        string rawInput,
        out string projectRoot,
        out string assetsRoot,
        out string errorMessage)
    {
        projectRoot = null;
        assetsRoot = null;
        errorMessage = null;

        string cleaned = CleanPathInput(rawInput);
        if (string.IsNullOrEmpty(cleaned))
        {
            errorMessage = "元プロジェクトのフォルダパスを指定してください。";
            return false;
        }

        if (!Directory.Exists(cleaned))
        {
            errorMessage = "指定されたフォルダが存在しません。";
            return false;
        }

        if (!TryNormalizeSourceProjectRoot(cleaned, out projectRoot))
        {
            errorMessage = "指定されたフォルダ内に Assets フォルダが見つかりません。Unity プロジェクトのフォルダを指定してください。";
            return false;
        }

        assetsRoot = Path.Combine(projectRoot, "Assets");

        // 有効な Unity プロジェクトか確認（ProjectSettings または Packages が存在すること）
        bool hasProjectSettings = Directory.Exists(Path.Combine(projectRoot, "ProjectSettings"));
        bool hasPackages = Directory.Exists(Path.Combine(projectRoot, "Packages"));
        if (!hasProjectSettings && !hasPackages)
        {
            errorMessage = "指定されたフォルダに ProjectSettings / Packages フォルダが見つかりません。有効な Unity プロジェクトのルートフォルダを指定してください。";
            return false;
        }

        string currentProjectRoot = GetCurrentProjectRoot();
        if (PathsEqual(projectRoot, currentProjectRoot))
        {
            errorMessage = "現在のプロジェクト（Migrate先）と同じフォルダが指定されています。元プロジェクトを指定してください。";
            return false;
        }

        if (IsSubPathOf(projectRoot, Application.dataPath))
        {
            errorMessage = "現在のプロジェクトの Assets フォルダ配下は元プロジェクトとして指定できません。";
            return false;
        }

        return true;
    }

    private static SourceProjectIndex GetOrBuildSourceIndex(
        string projectRoot,
        string assetsRoot,
        ProgressTracker progress)
    {
        if (_cachedIndex != null && PathsEqual(_cachedIndex.ProjectRoot, projectRoot))
        {
            return _cachedIndex;
        }

        progress?.Report("元プロジェクトの .meta ファイルを探索しています...", 0.02f, force: true);

        var index = new SourceProjectIndex
        {
            ProjectRoot = projectRoot,
            AssetsRoot = assetsRoot
        };

        // 1. Assets 配下の全 .meta を安全に列挙（アクセス不可・循環ジャンクション・長パス例外を回避しつつキャンセル対応）
        int skippedDirs = 0;
        List<string> assetMetaFiles = EnumerateMetaFilesSafe(
            assetsRoot,
            skipUnityIgnoredDirs: true,
            progress: progress,
            progressPrefix: "元プロジェクトの .meta を探索中",
            progressStart: 0.02f,
            progressEnd: 0.12f,
            skippedDirCount: ref skippedDirs);
        index.SkippedDirectoryCount += skippedDirs;

        // 並列バッチ処理で .meta の GUID を読み取り（バッチ間でキャンセル・進捗更新）
        var assetMetaBag = new ConcurrentBag<SourceAssetEntry>();
        const int batchSize = 512;
        int totalMetas = assetMetaFiles.Count;

        for (int start = 0; start < totalMetas; start += batchSize)
        {
            int count = Math.Min(batchSize, totalMetas - start);
            float frac = totalMetas > 0 ? (float)(start + count) / totalMetas : 1f;
            progress?.Report($"元プロジェクトの .meta を解析中 ({start + count}/{totalMetas})...", 0.12f + 0.16f * frac);

            Parallel.For(start, start + count, i =>
            {
                string metaPath = assetMetaFiles[i];
                string targetFullPath = metaPath.Substring(0, metaPath.Length - 5);
                bool isFile = File.Exists(targetFullPath);
                bool isDir = !isFile && Directory.Exists(targetFullPath);
                if (!isFile && !isDir) return; // 孤立した .meta は無視

                if (!TryReadOwnGuidFromMeta(metaPath, out string guid)) return;

                string relInsideAssets = GetRelativePathNormalized(assetsRoot, targetFullPath);
                string relPath = "Assets/" + relInsideAssets;

                assetMetaBag.Add(new SourceAssetEntry
                {
                    Guid = guid,
                    RelPath = relPath,
                    FullPath = targetFullPath,
                    MetaFullPath = metaPath,
                    IsDirectory = isDir
                });
            });
        }

        // 重複 GUID がある場合も実行ごとに結果がぶれないよう決定的に登録（ファイルをディレクトリより優先）
        foreach (var entry in assetMetaBag
            .OrderBy(e => e.IsDirectory ? 1 : 0)
            .ThenBy(e => e.RelPath, StringComparer.OrdinalIgnoreCase))
        {
            if (!index.AssetsByGuid.ContainsKey(entry.Guid))
            {
                index.AssetsByGuid[entry.Guid] = entry;
            }
            string normFull = NormalizeFullPathKey(entry.FullPath);
            if (!index.GuidByAssetFullPath.ContainsKey(normFull))
            {
                index.GuidByAssetFullPath[normFull] = entry.Guid;
            }
        }

        // 2. Packages および Library/PackageCache 配下の .meta を読み取り（パッケージ不足通知用）
        progress?.Report("元プロジェクトの Packages をインデックス中...", 0.29f, force: true);
        IndexPackagesDirectory(Path.Combine(projectRoot, "Packages"), index, progress, 0.29f, 0.32f);
        IndexPackagesDirectory(Path.Combine(projectRoot, "Library", "PackageCache"), index, progress, 0.32f, 0.34f);

        if (index.SkippedDirectoryCount > 0)
        {
            Debug.LogWarning($"[MissingAssetImporter] 元プロジェクト内でアクセスできないフォルダを {index.SkippedDirectoryCount} 件スキップしました。");
        }

        _cachedIndex = index;
        return index;
    }

    private static List<string> EnumerateMetaFilesSafe(
        string rootDir,
        bool skipUnityIgnoredDirs,
        ProgressTracker progress,
        string progressPrefix,
        float progressStart,
        float progressEnd,
        ref int skippedDirCount)
    {
        var results = new List<string>(1024);
        if (string.IsNullOrEmpty(rootDir) || !Directory.Exists(rootDir))
            return results;

        const int maxDepth = 64;
        var stack = new Stack<(string dir, int depth)>();
        var visitedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        stack.Push((rootDir, 0));

        int dirsVisited = 0;

        while (stack.Count > 0)
        {
            var (currentDir, depth) = stack.Pop();
            if (depth > maxDepth)
            {
                skippedDirCount++;
                continue;
            }

            string dirKey;
            try
            {
                dirKey = NormalizeFullPathKey(currentDir);
            }
            catch
            {
                skippedDirCount++;
                continue;
            }

            if (!visitedDirs.Add(dirKey))
                continue;

            dirsVisited++;
            if (progress != null && (dirsVisited & 31) == 0)
            {
                float approx = progressStart + (progressEnd - progressStart) * (1f - 1f / (1f + dirsVisited / 200f));
                progress.Report($"{progressPrefix} ({results.Count} 件検出)...", approx);
            }

            try
            {
                foreach (string file in Directory.EnumerateFiles(currentDir, "*.meta", SearchOption.TopDirectoryOnly))
                {
                    results.Add(file);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException || ex is PathTooLongException)
            {
                skippedDirCount++;
            }

            try
            {
                foreach (string subDir in Directory.EnumerateDirectories(currentDir, "*", SearchOption.TopDirectoryOnly))
                {
                    string name = Path.GetFileName(subDir);
                    if (string.IsNullOrEmpty(name)) continue;

                    if (skipUnityIgnoredDirs && (name.StartsWith(".", StringComparison.Ordinal) || name.EndsWith("~", StringComparison.Ordinal)))
                        continue;

                    stack.Push((subDir, depth + 1));
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException || ex is PathTooLongException)
            {
                skippedDirCount++;
            }
        }

        return results;
    }

    private static void IndexPackagesDirectory(
        string packagesContainerDir,
        SourceProjectIndex index,
        ProgressTracker progress,
        float progressStart,
        float progressEnd)
    {
        if (!Directory.Exists(packagesContainerDir)) return;

        string[] pkgDirs;
        try
        {
            pkgDirs = Directory.GetDirectories(packagesContainerDir);
        }
        catch
        {
            return;
        }

        // JsonUtility.FromJson は Unity API のためメインスレッドで package.json を読み取る
        var pkgInfos = new List<(string pkgDir, string pkgName, string displayName, string version)>(pkgDirs.Length);
        foreach (string pkgDir in pkgDirs)
        {
            string manifestPath = Path.Combine(pkgDir, "package.json");
            if (!File.Exists(manifestPath)) continue;

            string pkgName = Path.GetFileName(pkgDir);
            string displayName = pkgName;
            string version = "";

            try
            {
                string json = ReadAllTextShared(manifestPath);
                var stub = JsonUtility.FromJson<PackageManifestStub>(json);
                if (stub != null)
                {
                    if (!string.IsNullOrEmpty(stub.name)) pkgName = stub.name;
                    if (!string.IsNullOrEmpty(stub.displayName)) displayName = stub.displayName;
                    if (!string.IsNullOrEmpty(stub.version)) version = stub.version;
                }
            }
            catch
            {
                // package.json パース失敗時はフォルダ名をフォールバック使用
            }

            pkgInfos.Add((pkgDir, pkgName, displayName, version));
        }

        var bag = new ConcurrentBag<SourcePackageEntry>();
        int totalPkgs = pkgInfos.Count;

        for (int p = 0; p < totalPkgs; p++)
        {
            var info = pkgInfos[p];
            float frac = totalPkgs > 0 ? (float)(p + 1) / totalPkgs : 1f;
            progress?.Report($"Packages を解析中 ({p + 1}/{totalPkgs}): {info.pkgName}", progressStart + (progressEnd - progressStart) * frac);

            int skipped = 0;
            List<string> metas = EnumerateMetaFilesSafe(
                info.pkgDir,
                skipUnityIgnoredDirs: true,
                progress: null,
                progressPrefix: null,
                progressStart: 0f,
                progressEnd: 0f,
                skippedDirCount: ref skipped);
            index.SkippedDirectoryCount += skipped;

            Parallel.ForEach(metas, metaPath =>
            {
                string targetPath = metaPath.Substring(0, metaPath.Length - 5);
                if (!File.Exists(targetPath) && !Directory.Exists(targetPath)) return;
                if (!TryReadOwnGuidFromMeta(metaPath, out string guid)) return;

                string relInPkg = GetRelativePathNormalized(info.pkgDir, targetPath);
                bag.Add(new SourcePackageEntry
                {
                    Guid = guid,
                    PackageName = info.pkgName,
                    DisplayName = info.displayName,
                    Version = info.version,
                    AssetRelPath = $"Packages/{info.pkgName}/{relInPkg}"
                });
            });
        }

        foreach (var item in bag.OrderBy(x => x.AssetRelPath, StringComparer.OrdinalIgnoreCase))
        {
            if (!index.PackagesByGuid.ContainsKey(item.Guid))
                index.PackagesByGuid[item.Guid] = item;
            if (!string.IsNullOrEmpty(item.AssetRelPath) && !index.PackagesByRelPath.ContainsKey(item.AssetRelPath))
                index.PackagesByRelPath[item.AssetRelPath] = item;
            if (!string.IsNullOrEmpty(item.PackageName) && !index.PackagesByName.ContainsKey(item.PackageName))
                index.PackagesByName[item.PackageName] = item;
        }
    }

    // ─────────────────────────────────────────────────────────
    //  Step 2: Target Prefab から Missing GUID を収集
    // ─────────────────────────────────────────────────────────

    private static bool IsBrokenPrefabAssetObject(UnityEngine.Object obj)
    {
        if (obj == null) return false;

#if UNITY_2022_2_OR_NEWER
        if (obj is BrokenPrefabAsset) return true;
#endif

        if (obj is DefaultAsset)
        {
            string path = AssetDatabase.GetAssetPath(obj);
            if (!string.IsNullOrEmpty(path) && path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static bool IsBrokenPrefabAssetAtPath(string assetPath)
    {
        if (string.IsNullOrEmpty(assetPath) || !assetPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            return false;

        UnityEngine.Object mainAsset = AssetDatabase.LoadMainAssetAtPath(assetPath);
        return IsBrokenPrefabAssetObject(mainAsset);
    }

    private static bool IsPlaceholderOrMissingName(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        return name.StartsWith("Placeholder for referenced GameObject", StringComparison.OrdinalIgnoreCase) ||
               name.IndexOf("Missing Prefab", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static void EnqueuePrefabAssetPathIfUnderAssets(
        string assetPath,
        HashSet<string> rootTargetAssetPaths,
        HashSet<string> visitedAssets,
        Queue<string> assetQueue)
    {
        if (string.IsNullOrEmpty(assetPath) || !assetPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            return;

        rootTargetAssetPaths.Add(assetPath);
        if (visitedAssets.Add(assetPath))
            assetQueue.Enqueue(assetPath);
    }

    private static void CollectMissingFromTarget(
        UnityEngine.Object targetObj,
        bool scanExistingDeps,
        SourceProjectIndex sourceIndex,
        ProgressTracker progress,
        out Dictionary<string, HashSet<string>> missingGuidReferrers,
        out Dictionary<string, string> missingGuidContext,
        out HashSet<string> rootTargetAssetPaths)
    {
        missingGuidReferrers = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        missingGuidContext = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        rootTargetAssetPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (targetObj == null) return;

        var assetQueue = new Queue<string>();
        var visitedAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string targetAssetPath = AssetDatabase.GetAssetPath(targetObj);
        if (!string.IsNullOrEmpty(targetAssetPath))
        {
            // Project 内のアセット（Prefab / BrokenPrefabAsset / その他アセット）が指定された場合
            if (targetAssetPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                rootTargetAssetPaths.Add(targetAssetPath);
                if (visitedAssets.Add(targetAssetPath))
                    assetQueue.Enqueue(targetAssetPath);
            }

#if UNITY_2022_2_OR_NEWER
            if (targetObj is BrokenPrefabAsset broken)
            {
                var visitedParents = new HashSet<UnityEngine.Object>();
                UnityEngine.Object parentObj = broken.brokenPrefabParent;
                while (parentObj != null && visitedParents.Add(parentObj))
                {
                    string parentPath = AssetDatabase.GetAssetPath(parentObj);
                    EnqueuePrefabAssetPathIfUnderAssets(parentPath, rootTargetAssetPaths, visitedAssets, assetQueue);
                    parentObj = parentObj is BrokenPrefabAsset nextBroken ? nextBroken.brokenPrefabParent : null;
                }
            }
#endif

            if (targetObj is GameObject persistentGo)
            {
                // ルート Prefab は SerializedObject でも走査して分かりやすいコンポーネント名を記録
                CollectSerializedObjectReferencesFromHierarchy(
                    persistentGo,
                    targetAssetPath,
                    scanExistingDeps,
                    assetQueue,
                    visitedAssets,
                    missingGuidReferrers,
                    missingGuidContext);
            }
        }
        else if (targetObj is GameObject targetGo)
        {
            // Prefab Stage（Prefab 編集画面を開いた状態）の GameObject なら元の .prefab アセットパスを取得
            PrefabStage prefabStage = PrefabStageUtility.GetPrefabStage(targetGo);
            string stageAssetPath = prefabStage != null ? prefabStage.assetPath : null;
            EnqueuePrefabAssetPathIfUnderAssets(stageAssetPath, rootTargetAssetPaths, visitedAssets, assetQueue);

            // Scene 上の GameObject / Prefab インスタンスが指定された場合
            string nearestPrefabPath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(targetGo);
            EnqueuePrefabAssetPathIfUnderAssets(nearestPrefabPath, rootTargetAssetPaths, visitedAssets, assetQueue);

            string ownerLabel = !string.IsNullOrEmpty(stageAssetPath)
                ? stageAssetPath
                : (!string.IsNullOrEmpty(nearestPrefabPath) ? nearestPrefabPath : targetGo.name);

            var inspectedHandles = new HashSet<UnityEngine.Object>();
            var sceneFallbackFileIds = new HashSet<ulong>();

            // 子階層に含まれる別 Nested Prefab や Broken / Placeholder インスタンスも走査
            foreach (Transform t in targetGo.GetComponentsInChildren<Transform>(true))
            {
                if (t == null) continue;

                EnqueuePrefabAssetPathIfUnderAssets(
                    PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(t.gameObject),
                    rootTargetAssetPaths, visitedAssets, assetQueue);
                GameObject correspondingSrc = PrefabUtility.GetCorrespondingObjectFromSource(t.gameObject);
                if (correspondingSrc != null)
                {
                    EnqueuePrefabAssetPathIfUnderAssets(
                        AssetDatabase.GetAssetPath(correspondingSrc),
                        rootTargetAssetPaths, visitedAssets, assetQueue);
                }

                bool needsSceneFallback = prefabStage == null &&
                    (PrefabUtility.IsPrefabAssetMissing(t.gameObject) ||
                     IsPlaceholderOrMissingName(t.name) ||
                     GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject) > 0);

                UnityEngine.Object prefabHandle = PrefabUtility.GetPrefabInstanceHandle(t.gameObject);
                if (prefabHandle != null)
                {
                    if (inspectedHandles.Add(prefabHandle))
                    {
                        InspectPrefabInstanceHandle(
                            prefabHandle,
                            ownerLabel,
                            t.name,
                            scanExistingDeps,
                            assetQueue,
                            visitedAssets,
                            rootTargetAssetPaths,
                            missingGuidReferrers,
                            missingGuidContext);
                    }

                    if (needsSceneFallback)
                    {
                        ulong handleId = GlobalObjectId.GetGlobalObjectIdSlow(prefabHandle).targetObjectId;
                        if (handleId != 0)
                            sceneFallbackFileIds.Add(handleId);
                    }
                }

                InspectGameObjectPrefabMetadata(
                    t.gameObject,
                    ownerLabel,
                    scanExistingDeps,
                    inspectedHandles,
                    assetQueue,
                    visitedAssets,
                    rootTargetAssetPaths,
                    missingGuidReferrers,
                    missingGuidContext);

                if (needsSceneFallback)
                {
                    ulong goId = GlobalObjectId.GetGlobalObjectIdSlow(t.gameObject).targetObjectId;
                    if (goId != 0)
                        sceneFallbackFileIds.Add(goId);
                }
            }

            if (prefabStage == null && sceneFallbackFileIds.Count > 0)
            {
                if (targetGo.scene.IsValid() && !string.IsNullOrEmpty(targetGo.scene.path))
                {
                    ScanSceneYamlBlocksForObjectIds(
                        targetGo.scene.path,
                        sceneFallbackFileIds,
                        scanExistingDeps,
                        assetQueue,
                        visitedAssets,
                        rootTargetAssetPaths,
                        missingGuidReferrers,
                        missingGuidContext);
                }
                else
                {
                    Debug.LogWarning("[MissingAssetImporter] 未保存のシーン上の Missing Prefab / Missing Script は、シーンを保存してから GET を実行するとより正確に検出できます。");
                }
            }

            // Scene 上 / Prefab Stage 上のオーバーライドや Unpack 済みオブジェクトを SerializedObject で走査
            CollectSerializedObjectReferencesFromHierarchy(
                targetGo,
                ownerLabel,
                scanExistingDeps,
                assetQueue,
                visitedAssets,
                missingGuidReferrers,
                missingGuidContext);
        }

        // Assets 内の対象アセット（および既存依存アセット）を BFS 走査
        int scannedAssets = 0;
        while (assetQueue.Count > 0)
        {
            string currentAssetPath = assetQueue.Dequeue();
            scannedAssets++;
            float frac = 0.35f + 0.19f * (1f - 1f / (1f + scannedAssets / 40f));
            progress?.Report($"Missing 参照を解析中 ({scannedAssets} 件): {Path.GetFileName(currentAssetPath)}", frac);

            ScanCurrentProjectAssetFile(
                currentAssetPath,
                scanExistingDeps,
                sourceIndex,
                assetQueue,
                visitedAssets,
                missingGuidReferrers,
                missingGuidContext);
        }
    }

    private static void InspectPrefabInstanceHandle(
        UnityEngine.Object prefabHandle,
        string ownerAssetOrName,
        string goName,
        bool scanExistingDeps,
        Queue<string> assetQueue,
        HashSet<string> visitedAssets,
        HashSet<string> rootTargetAssetPaths,
        Dictionary<string, HashSet<string>> missingGuidReferrers,
        Dictionary<string, string> missingGuidContext)
    {
        if (prefabHandle == null) return;

        SerializedObject so;
        try
        {
            so = new SerializedObject(prefabHandle);
        }
        catch
        {
            return;
        }

        using (so)
        {
            SerializedProperty sourceProp = so.FindProperty("m_SourcePrefab");
            if (sourceProp != null && sourceProp.propertyType == SerializedPropertyType.ObjectReference)
            {
                UnityEngine.Object refVal = sourceProp.objectReferenceValue;
                int instId = sourceProp.objectReferenceInstanceIDValue;

                if (refVal == null && instId != 0)
                {
                    if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(instId, out string guid, out long _))
                    {
                        guid = guid.ToLowerInvariant();
                        if (!IsBuiltInOrEmptyGuid(guid) && !ExistsInCurrentProject(guid, out _))
                        {
                            RecordMissingGuid(
                                guid,
                                ownerAssetOrName,
                                $"{goName} (PrefabInstance.m_SourcePrefab)",
                                missingGuidReferrers,
                                missingGuidContext);
                        }
                    }
                }
                else if (refVal != null)
                {
                    string srcPath = AssetDatabase.GetAssetPath(refVal);
                    EnqueuePrefabAssetPathIfUnderAssets(srcPath, rootTargetAssetPaths, visitedAssets, assetQueue);
                }
            }
        }

        InspectUnityObjectViaSerializedObject(
            prefabHandle,
            ownerAssetOrName,
            $"{goName} (PrefabInstance)",
            scanExistingDeps,
            assetQueue,
            visitedAssets,
            missingGuidReferrers,
            missingGuidContext);
    }

    private static void InspectGameObjectPrefabMetadata(
        GameObject go,
        string ownerAssetOrName,
        bool scanExistingDeps,
        HashSet<UnityEngine.Object> inspectedHandles,
        Queue<string> assetQueue,
        HashSet<string> visitedAssets,
        HashSet<string> rootTargetAssetPaths,
        Dictionary<string, HashSet<string>> missingGuidReferrers,
        Dictionary<string, string> missingGuidContext)
    {
        if (go == null) return;

        SerializedObject so;
        try
        {
            so = new SerializedObject(go);
        }
        catch
        {
            return;
        }

        using (so)
        {
            SerializedProperty prefabInstProp = so.FindProperty("m_PrefabInstance");
            if (prefabInstProp != null && prefabInstProp.propertyType == SerializedPropertyType.ObjectReference)
            {
                UnityEngine.Object handle = prefabInstProp.objectReferenceValue;
                if (handle != null && inspectedHandles.Add(handle))
                {
                    InspectPrefabInstanceHandle(
                        handle,
                        ownerAssetOrName,
                        go.name,
                        scanExistingDeps,
                        assetQueue,
                        visitedAssets,
                        rootTargetAssetPaths,
                        missingGuidReferrers,
                        missingGuidContext);
                }
            }

            string[] propNames = { "m_CorrespondingSourceObject", "m_PrefabInstance", "m_PrefabAsset" };
            foreach (string propName in propNames)
            {
                SerializedProperty prop = so.FindProperty(propName);
                if (prop == null || prop.propertyType != SerializedPropertyType.ObjectReference)
                    continue;

                UnityEngine.Object refVal = prop.objectReferenceValue;
                int instId = prop.objectReferenceInstanceIDValue;

                if (refVal == null && instId != 0)
                {
                    if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(instId, out string guid, out long _))
                    {
                        guid = guid.ToLowerInvariant();
                        if (!IsBuiltInOrEmptyGuid(guid) && !ExistsInCurrentProject(guid, out _))
                        {
                            RecordMissingGuid(
                                guid,
                                ownerAssetOrName,
                                $"{go.name}.{propName}",
                                missingGuidReferrers,
                                missingGuidContext);
                        }
                    }
                }
                else if (refVal != null)
                {
                    string depPath = AssetDatabase.GetAssetPath(refVal);
                    if (!string.IsNullOrEmpty(depPath) &&
                        depPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) &&
                        (scanExistingDeps || IsBrokenPrefabAssetObject(refVal)))
                    {
                        if (depPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                            rootTargetAssetPaths.Add(depPath);
                        if (visitedAssets.Add(depPath))
                            assetQueue.Enqueue(depPath);
                    }
                }
            }
        }
    }

    private static bool TryParseYamlFileId(string raw, out ulong id)
    {
        if (ulong.TryParse(raw, out id))
            return true;

        if (long.TryParse(raw, out long signedId))
        {
            id = unchecked((ulong)signedId);
            return true;
        }

        id = 0;
        return false;
    }

    private static void ScanSceneYamlBlocksForObjectIds(
        string sceneAssetPath,
        HashSet<ulong> targetFileIds,
        bool scanExistingDeps,
        Queue<string> assetQueue,
        HashSet<string> visitedAssets,
        HashSet<string> rootTargetAssetPaths,
        Dictionary<string, HashSet<string>> missingGuidReferrers,
        Dictionary<string, string> missingGuidContext)
    {
        if (string.IsNullOrEmpty(sceneAssetPath) || targetFileIds == null || targetFileIds.Count == 0)
            return;

        string fullPath = GetCurrentProjectFullPath(sceneAssetPath);
        if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath) || !IsYamlOrJsonGuidAsset(fullPath, ".unity"))
            return;

        string selfGuid = AssetDatabase.AssetPathToGUID(sceneAssetPath);
        string contextLabel = $"{Path.GetFileName(sceneAssetPath)} (Scene Missing Ref)";
        var visitedBlockIds = new HashSet<ulong>(targetFileIds);
        var currentPassIds = new HashSet<ulong>(targetFileIds);

        try
        {
            // 最大 3 パス（GameObject -> Component/PrefabInstance -> AddedComponent）まで関連 YAML ブロックを展開
            for (int pass = 0; pass < 3 && currentPassIds.Count > 0; pass++)
            {
                var nextPassIds = pass < 2 ? new HashSet<ulong>() : null;
                ScanSceneYamlPass(
                    fullPath,
                    selfGuid,
                    contextLabel,
                    currentPassIds,
                    visitedBlockIds,
                    nextPassIds,
                    scanExistingDeps,
                    assetQueue,
                    visitedAssets,
                    rootTargetAssetPaths,
                    missingGuidReferrers,
                    missingGuidContext);

                if (nextPassIds == null || nextPassIds.Count == 0)
                    break;

                foreach (ulong id in nextPassIds)
                    visitedBlockIds.Add(id);

                currentPassIds = nextPassIds;
            }
        }
        catch
        {
            // シーン YAML 読み取り失敗時はスキップ
        }
    }

    private static void ScanSceneYamlPass(
        string fullPath,
        string selfGuid,
        string contextLabel,
        HashSet<ulong> matchBlockIds,
        HashSet<ulong> visitedBlockIds,
        HashSet<ulong> collectSecondaryBlockIds,
        bool scanExistingDeps,
        Queue<string> assetQueue,
        HashSet<string> visitedAssets,
        HashSet<string> rootTargetAssetPaths,
        Dictionary<string, HashSet<string>> missingGuidReferrers,
        Dictionary<string, string> missingGuidContext)
    {
        using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var sr = new StreamReader(fs, Encoding.UTF8, true))
        {
            bool inTargetBlock = false;
            string line;
            while ((line = sr.ReadLine()) != null)
            {
                if (line.StartsWith("---", StringComparison.Ordinal))
                {
                    Match headerMatch = YamlDocHeaderRegex.Match(line);
                    if (headerMatch.Success && TryParseYamlFileId(headerMatch.Groups[1].Value, out ulong blockId))
                    {
                        inTargetBlock = matchBlockIds.Contains(blockId);
                    }
                    else
                    {
                        inTargetBlock = false;
                    }
                    continue;
                }

                if (!inTargetBlock)
                    continue;

                if (collectSecondaryBlockIds != null)
                {
                    if (line.IndexOf("m_PrefabInstance:", StringComparison.Ordinal) >= 0)
                    {
                        Match pm = YamlPrefabInstanceRefRegex.Match(line);
                        if (pm.Success && TryParseYamlFileId(pm.Groups[1].Value, out ulong pid) && pid != 0 && !visitedBlockIds.Contains(pid))
                        {
                            collectSecondaryBlockIds.Add(pid);
                        }
                    }
                    else if (line.IndexOf("component:", StringComparison.Ordinal) >= 0)
                    {
                        Match cm = YamlComponentRefRegex.Match(line);
                        if (cm.Success && TryParseYamlFileId(cm.Groups[1].Value, out ulong cid) && cid != 0 && !visitedBlockIds.Contains(cid))
                        {
                            collectSecondaryBlockIds.Add(cid);
                        }
                    }
                    else if (line.IndexOf("addedObject:", StringComparison.Ordinal) >= 0)
                    {
                        Match am = YamlAddedObjectRefRegex.Match(line);
                        if (am.Success && TryParseYamlFileId(am.Groups[1].Value, out ulong aid) && aid != 0 && !visitedBlockIds.Contains(aid))
                        {
                            collectSecondaryBlockIds.Add(aid);
                        }
                    }
                }

                if (line.IndexOf("guid", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    foreach (Match gm in GuidRegex.Matches(line))
                    {
                        string guid = gm.Groups[1].Value.ToLowerInvariant();
                        if (IsBuiltInOrEmptyGuid(guid)) continue;
                        if (!string.IsNullOrEmpty(selfGuid) && string.Equals(guid, selfGuid, StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (ExistsInCurrentProject(guid, out string existingPath))
                        {
                            if (!string.IsNullOrEmpty(existingPath) &&
                                existingPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) &&
                                (scanExistingDeps || IsBrokenPrefabAssetAtPath(existingPath)))
                            {
                                if (existingPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                                    rootTargetAssetPaths.Add(existingPath);
                                if (visitedAssets.Add(existingPath))
                                    assetQueue.Enqueue(existingPath);
                            }
                        }
                        else
                        {
                            RecordMissingGuid(guid, "", contextLabel, missingGuidReferrers, missingGuidContext);
                        }
                    }
                }
            }
        }
    }

    private static void CollectSerializedObjectReferencesFromHierarchy(
        GameObject rootGo,
        string ownerAssetOrName,
        bool scanExistingDeps,
        Queue<string> assetQueue,
        HashSet<string> visitedAssets,
        Dictionary<string, HashSet<string>> missingGuidReferrers,
        Dictionary<string, string> missingGuidContext)
    {
        foreach (Transform t in rootGo.GetComponentsInChildren<Transform>(true))
        {
            if (t == null) continue;

            // Missing Nested Prefab プレースホルダー名から GUID 検出
            Match mPrefab = MissingPrefabNameGuidRegex.Match(t.name);
            if (mPrefab.Success)
            {
                string mpGuid = mPrefab.Groups[1].Value.ToLowerInvariant();
                if (!ExistsInCurrentProject(mpGuid, out _))
                {
                    RecordMissingGuid(
                        mpGuid,
                        ownerAssetOrName,
                        $"{t.name}",
                        missingGuidReferrers,
                        missingGuidContext);
                }
            }

            Component[] comps = t.GetComponents<Component>();
            foreach (Component comp in comps)
            {
                if (comp == null || comp is Transform) continue;

                InspectUnityObjectViaSerializedObject(
                    comp,
                    ownerAssetOrName,
                    $"{t.name} ({comp.GetType().Name})",
                    scanExistingDeps,
                    assetQueue,
                    visitedAssets,
                    missingGuidReferrers,
                    missingGuidContext);
            }
        }
    }

    private static void InspectUnityObjectViaSerializedObject(
        UnityEngine.Object obj,
        string referrerAssetPath,
        string contextPrefix,
        bool scanExistingDeps,
        Queue<string> assetQueue,
        HashSet<string> visitedAssets,
        Dictionary<string, HashSet<string>> missingGuidReferrers,
        Dictionary<string, string> missingGuidContext)
    {
        if (obj == null) return;

        SerializedObject so;
        try
        {
            so = new SerializedObject(obj);
        }
        catch
        {
            return;
        }

        using (so)
        {
            SerializedProperty prop = so.GetIterator();
            bool enterChildren = true;

            while (prop.Next(enterChildren))
            {
                enterChildren = true;

                if (prop.propertyType == SerializedPropertyType.String)
                {
                    enterChildren = false;
                    continue;
                }

                if (prop.isArray &&
                    prop.propertyType != SerializedPropertyType.Generic &&
                    prop.propertyType != SerializedPropertyType.ObjectReference &&
                    prop.propertyType != SerializedPropertyType.ManagedReference)
                {
                    enterChildren = false;
                    continue;
                }

                if (prop.isArray)
                {
                    string elemType = prop.arrayElementType;
                    if (elemType == "byte" || elemType == "UInt8" || elemType == "int" ||
                        elemType == "float" || elemType == "double" || elemType == "char" ||
                        elemType == "bool" || elemType == "uint" || elemType == "long" ||
                        elemType == "UInt16" || elemType == "UInt32" || elemType == "SInt16" || elemType == "SInt32" ||
                        elemType == "string" || elemType == "Vector2f" || elemType == "Vector3f" ||
                        elemType == "Vector4f" || elemType == "ColorRGBA" || elemType == "Quaternionf" ||
                        elemType == "Matrix4x4f")
                    {
                        enterChildren = false;
                        continue;
                    }
                }

                if (prop.propertyType == SerializedPropertyType.ObjectReference)
                {
                    enterChildren = false;
                    UnityEngine.Object refVal = prop.objectReferenceValue;
                    int instId = prop.objectReferenceInstanceIDValue;

                    if (refVal == null && instId != 0)
                    {
                        if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(instId, out string guid, out long _))
                        {
                            guid = guid.ToLowerInvariant();
                            if (!IsBuiltInOrEmptyGuid(guid) && !ExistsInCurrentProject(guid, out _))
                            {
                                RecordMissingGuid(
                                    guid,
                                    referrerAssetPath,
                                    $"{contextPrefix}.{prop.propertyPath}",
                                    missingGuidReferrers,
                                    missingGuidContext);
                            }
                        }
                    }
                    else if (refVal != null && (scanExistingDeps || IsBrokenPrefabAssetObject(refVal)))
                    {
                        string depPath = AssetDatabase.GetAssetPath(refVal);
                        if (!string.IsNullOrEmpty(depPath) &&
                            depPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) &&
                            visitedAssets.Add(depPath))
                        {
                            assetQueue.Enqueue(depPath);
                        }
                    }
                }
            }
        }
    }

    private static void ScanCurrentProjectAssetFile(
        string assetPath,
        bool scanExistingDeps,
        SourceProjectIndex sourceIndex,
        Queue<string> assetQueue,
        HashSet<string> visitedAssets,
        Dictionary<string, HashSet<string>> missingGuidReferrers,
        Dictionary<string, string> missingGuidContext)
    {
        if (string.IsNullOrEmpty(assetPath)) return;

        string fullPath = GetCurrentProjectFullPath(assetPath);
        if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath)) return;

        string selfGuid = AssetDatabase.AssetPathToGUID(assetPath);
        string ext = Path.GetExtension(fullPath);

        // 1. .meta 内の参照 GUID を走査（FBX の externalObjects マテリアル割り当て等）
        string metaPath = fullPath + ".meta";
        if (File.Exists(metaPath))
        {
            ScanTextFileForGuids(
                metaPath,
                selfGuid,
                assetPath,
                $"{Path.GetFileName(assetPath)} (.meta)",
                scanExistingDeps,
                assetQueue,
                visitedAssets,
                missingGuidReferrers,
                missingGuidContext);
        }

        // 2. Shader / HLSL / CGINC の #include 不足ファイルを検査
        if (ShaderCodeExtensions.Contains(ext))
        {
            ScanShaderIncludesInCurrentProject(
                assetPath,
                fullPath,
                sourceIndex,
                scanExistingDeps,
                assetQueue,
                visitedAssets,
                missingGuidReferrers,
                missingGuidContext);
            return;
        }

        // 3. 画像・音声・FBX・DLL等のバイナリメディアは本体をテキスト走査しない
        if (BinaryMediaExtensions.Contains(ext) || string.Equals(ext, ".cs", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // 4. YAML または JSON (ShaderGraph 等) の場合はテキストから全 GUID を高速抽出
        if (IsYamlOrJsonGuidAsset(fullPath, ext))
        {
            ScanTextFileForGuids(
                fullPath,
                selfGuid,
                assetPath,
                Path.GetFileName(assetPath),
                scanExistingDeps,
                assetQueue,
                visitedAssets,
                missingGuidReferrers,
                missingGuidContext);
        }
        else
        {
            // 5. バイナリシリアライズされた Unity アセット（旧形式 .mat / .asset / .anim / .prefab 等）へのフォールバック
            UnityEngine.Object[] allSubAssets = AssetDatabase.LoadAllAssetsAtPath(assetPath);
            var inspectedHandles = new HashSet<UnityEngine.Object>();
            var dummyRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var sub in allSubAssets)
            {
                if (sub == null || sub is Transform) continue;

                if (sub is GameObject subGo)
                {
                    Match mPrefab = MissingPrefabNameGuidRegex.Match(subGo.name);
                    if (mPrefab.Success)
                    {
                        string mpGuid = mPrefab.Groups[1].Value.ToLowerInvariant();
                        if (!ExistsInCurrentProject(mpGuid, out _))
                        {
                            RecordMissingGuid(mpGuid, assetPath, subGo.name, missingGuidReferrers, missingGuidContext);
                        }
                    }

                    InspectGameObjectPrefabMetadata(
                        subGo,
                        assetPath,
                        scanExistingDeps,
                        inspectedHandles,
                        assetQueue,
                        visitedAssets,
                        dummyRoots,
                        missingGuidReferrers,
                        missingGuidContext);
                    continue;
                }

                InspectUnityObjectViaSerializedObject(
                    sub,
                    assetPath,
                    $"{Path.GetFileName(assetPath)} ({sub.GetType().Name})",
                    scanExistingDeps,
                    assetQueue,
                    visitedAssets,
                    missingGuidReferrers,
                    missingGuidContext);

                if (sub is AnimationClip clip)
                {
                    InspectAnimationClipObjectCurves(
                        clip,
                        assetPath,
                        scanExistingDeps,
                        assetQueue,
                        visitedAssets,
                        missingGuidReferrers,
                        missingGuidContext);
                }
            }
        }
    }

    private static void InspectAnimationClipObjectCurves(
        AnimationClip clip,
        string assetPath,
        bool scanExistingDeps,
        Queue<string> assetQueue,
        HashSet<string> visitedAssets,
        Dictionary<string, HashSet<string>> missingGuidReferrers,
        Dictionary<string, string> missingGuidContext)
    {
        EditorCurveBinding[] bindings = AnimationUtility.GetObjectReferenceCurveBindings(clip);
        foreach (var b in bindings)
        {
            ObjectReferenceKeyframe[] keys = AnimationUtility.GetObjectReferenceCurve(clip, b);
            if (keys == null) continue;
            foreach (var k in keys)
            {
                if (k.value != null && scanExistingDeps)
                {
                    string dep = AssetDatabase.GetAssetPath(k.value);
                    if (!string.IsNullOrEmpty(dep) &&
                        dep.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) &&
                        visitedAssets.Add(dep))
                    {
                        assetQueue.Enqueue(dep);
                    }
                }
            }
        }
    }

    private static void ScanTextFileForGuids(
        string filePath,
        string selfGuidToSkip,
        string referrerAssetPath,
        string contextLabel,
        bool scanExistingDeps,
        Queue<string> assetQueue,
        HashSet<string> visitedAssets,
        Dictionary<string, HashSet<string>> missingGuidReferrers,
        Dictionary<string, string> missingGuidContext)
    {
        try
        {
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8, true))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    if (line.IndexOf("guid", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    foreach (Match match in GuidRegex.Matches(line))
                    {
                        string guid = match.Groups[1].Value.ToLowerInvariant();
                        if (IsBuiltInOrEmptyGuid(guid)) continue;
                        if (!string.IsNullOrEmpty(selfGuidToSkip) && string.Equals(guid, selfGuidToSkip, StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (ExistsInCurrentProject(guid, out string existingPath))
                        {
                            if (!string.IsNullOrEmpty(existingPath) &&
                                existingPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) &&
                                (scanExistingDeps || IsBrokenPrefabAssetAtPath(existingPath)) &&
                                visitedAssets.Add(existingPath))
                            {
                                assetQueue.Enqueue(existingPath);
                            }
                        }
                        else
                        {
                            RecordMissingGuid(guid, referrerAssetPath, contextLabel, missingGuidReferrers, missingGuidContext);
                        }
                    }
                }
            }
        }
        catch
        {
            // 読み取り失敗時はスキップ
        }
    }

    private static bool TryFindSourcePackageForInclude(string packageIncludePath, SourceProjectIndex sourceIndex, out SourcePackageEntry pkgEntry)
    {
        pkgEntry = null;
        if (string.IsNullOrEmpty(packageIncludePath) || sourceIndex == null)
            return false;

        string normInc = packageIncludePath.Replace('\\', '/');
        if (sourceIndex.PackagesByRelPath.TryGetValue(normInc, out pkgEntry))
            return true;

        // Packages/<pkgName>/... からパッケージ名でフォールバック一致
        string[] parts = normInc.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 &&
            string.Equals(parts[0], "Packages", StringComparison.OrdinalIgnoreCase) &&
            sourceIndex.PackagesByName.TryGetValue(parts[1], out pkgEntry))
        {
            return true;
        }

        return false;
    }

    private static void ScanShaderIncludesInCurrentProject(
        string shaderAssetPath,
        string shaderFullPath,
        SourceProjectIndex sourceIndex,
        bool scanExistingDeps,
        Queue<string> assetQueue,
        HashSet<string> visitedAssets,
        Dictionary<string, HashSet<string>> missingGuidReferrers,
        Dictionary<string, string> missingGuidContext)
    {
        string code;
        try
        {
            code = ReadAllTextShared(shaderFullPath);
        }
        catch
        {
            return;
        }

        string currentProjectRoot = GetCurrentProjectRoot();
        string dataFullPrefix = Path.GetFullPath(Application.dataPath).TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
        string shaderDir = Path.GetDirectoryName(shaderFullPath) ?? "";

        foreach (Match m in ShaderIncludeRegex.Matches(code))
        {
            string inc = m.Groups[1].Value.Trim();
            if (string.IsNullOrEmpty(inc))
                continue;

            if (inc.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
            {
                string normInc = inc.Replace('\\', '/');
                if (UnityEditor.PackageManager.PackageInfo.FindForAssetPath(normInc) == null &&
                    TryFindSourcePackageForInclude(normInc, sourceIndex, out SourcePackageEntry pkgEntry) &&
                    !string.IsNullOrEmpty(pkgEntry.Guid))
                {
                    RecordMissingGuid(
                        pkgEntry.Guid,
                        shaderAssetPath,
                        $"{Path.GetFileName(shaderAssetPath)} (#include \"{normInc}\")",
                        missingGuidReferrers,
                        missingGuidContext);
                }
                continue;
            }

            // 現在プロジェクト内に既に存在するか確認
            string candidateFull = inc.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(currentProjectRoot, inc.Replace('/', Path.DirectorySeparatorChar))
                : Path.Combine(shaderDir, inc.Replace('/', Path.DirectorySeparatorChar));

            try
            {
                candidateFull = Path.GetFullPath(candidateFull);
            }
            catch
            {
                continue;
            }

            if (File.Exists(candidateFull))
            {
                if (scanExistingDeps &&
                    candidateFull.StartsWith(dataFullPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    string relAsset = "Assets/" + GetRelativePathNormalized(dataFullPrefix, candidateFull);
                    if (visitedAssets.Add(relAsset))
                        assetQueue.Enqueue(relAsset);
                }
            }
            else
            {
                // 元プロジェクト内の対応パスに #include 先が存在するか確認
                string srcShaderEquivalent = shaderAssetPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
                    ? Path.Combine(sourceIndex.ProjectRoot, shaderAssetPath.Replace('/', Path.DirectorySeparatorChar))
                    : null;

                string srcCandidate = null;
                if (inc.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                {
                    srcCandidate = Path.Combine(sourceIndex.ProjectRoot, inc.Replace('/', Path.DirectorySeparatorChar));
                }
                else if (!string.IsNullOrEmpty(srcShaderEquivalent))
                {
                    string srcDir = Path.GetDirectoryName(srcShaderEquivalent) ?? "";
                    srcCandidate = Path.Combine(srcDir, inc.Replace('/', Path.DirectorySeparatorChar));
                }

                if (!string.IsNullOrEmpty(srcCandidate))
                {
                    try
                    {
                        string normSrc = NormalizeFullPathKey(srcCandidate);
                        if (sourceIndex.GuidByAssetFullPath.TryGetValue(normSrc, out string incGuid) &&
                            !ExistsInCurrentProject(incGuid, out _))
                        {
                            RecordMissingGuid(
                                incGuid,
                                shaderAssetPath,
                                $"{Path.GetFileName(shaderAssetPath)} (#include \"{inc}\")",
                                missingGuidReferrers,
                                missingGuidContext);
                        }
                    }
                    catch
                    {
                        // 無効なパスはスキップ
                    }
                }
            }
        }
    }

    private static void RecordMissingGuid(
        string guid,
        string referrerAssetPath,
        string contextText,
        Dictionary<string, HashSet<string>> missingGuidReferrers,
        Dictionary<string, string> missingGuidContext)
    {
        if (!missingGuidReferrers.TryGetValue(guid, out var set))
        {
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            missingGuidReferrers[guid] = set;
        }
        if (!string.IsNullOrEmpty(referrerAssetPath) && referrerAssetPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
        {
            set.Add(referrerAssetPath);
        }

        // より詳細なコンテキスト（コンポーネント・プロパティ名付き）を優先保持
        if (!missingGuidContext.TryGetValue(guid, out string existing) ||
            (existing != null && !existing.Contains("(") && contextText.Contains("(")))
        {
            missingGuidContext[guid] = contextText;
        }
    }

    // ─────────────────────────────────────────────────────────
    //  Step 3: 元プロジェクト内での解決 ＆ 連鎖依存解決
    // ─────────────────────────────────────────────────────────

    private static void ResolveInSourceProject(
        Dictionary<string, HashSet<string>> directMissingReferrers,
        Dictionary<string, string> directMissingContext,
        SourceProjectIndex sourceIndex,
        bool includeTransitive,
        ProgressTracker progress,
        out List<(SourceAssetEntry entry, bool isDirect)> resolvedAssets,
        Dictionary<string, PackageWarningRecord> packageHits,
        Dictionary<string, UnresolvedRecord> unresolvedHits)
    {
        resolvedAssets = new List<(SourceAssetEntry entry, bool isDirect)>();
        var visitedGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<(string guid, bool isDirect, string referrerContext)>();

        foreach (var guid in directMissingReferrers.Keys)
        {
            string ctx = directMissingContext.TryGetValue(guid, out string c) ? c : "Target";
            if (visitedGuids.Add(guid))
            {
                queue.Enqueue((guid, true, ctx));
            }
        }

        int processed = 0;
        while (queue.Count > 0)
        {
            var (guid, isDirect, referrerContext) = queue.Dequeue();
            processed++;

            float frac = 0.55f + 0.14f * (1f - 1f / (1f + processed / 50f));
            progress?.Report($"元プロジェクトから不足アセットを解決中 ({resolvedAssets.Count} 件検出)...", frac);

            if (IsBuiltInOrEmptyGuid(guid) || ExistsInCurrentProject(guid, out _))
                continue;

            if (sourceIndex.AssetsByGuid.TryGetValue(guid, out SourceAssetEntry assetEntry))
            {
                resolvedAssets.Add((assetEntry, isDirect));

                if (includeTransitive && !assetEntry.IsDirectory)
                {
                    EnqueueSourceAssetDependencies(assetEntry, sourceIndex, visitedGuids, queue);
                }
            }
            else if (sourceIndex.PackagesByGuid.TryGetValue(guid, out SourcePackageEntry pkgEntry))
            {
                if (!packageHits.TryGetValue(pkgEntry.PackageName, out var warn))
                {
                    warn = new PackageWarningRecord
                    {
                        PackageName = pkgEntry.PackageName,
                        DisplayName = pkgEntry.DisplayName,
                        Version = pkgEntry.Version,
                        ReferenceCount = 0
                    };
                    packageHits[pkgEntry.PackageName] = warn;
                }
                if (warn.MatchedGuids.Add(guid))
                {
                    warn.ReferenceCount = warn.MatchedGuids.Count;
                }
                if (warn.SampleAssets.Count < 5 && !warn.SampleAssets.Contains(pkgEntry.AssetRelPath))
                {
                    warn.SampleAssets.Add(pkgEntry.AssetRelPath);
                }
            }
            else
            {
                if (!unresolvedHits.TryGetValue(guid, out var existing))
                {
                    unresolvedHits[guid] = new UnresolvedRecord
                    {
                        Guid = guid,
                        ReferrerInfo = referrerContext,
                        IsDirect = isDirect
                    };
                }
                else if (isDirect && !existing.IsDirect)
                {
                    existing.IsDirect = true;
                    existing.ReferrerInfo = referrerContext;
                }
            }
        }
    }

    private static void EnqueueSourceAssetDependencies(
        SourceAssetEntry srcEntry,
        SourceProjectIndex sourceIndex,
        HashSet<string> visitedGuids,
        Queue<(string guid, bool isDirect, string referrerContext)> queue)
    {
        string ext = Path.GetExtension(srcEntry.FullPath);
        string srcName = Path.GetFileName(srcEntry.FullPath);

        // 1. .meta 内の参照 GUID を抽出
        if (File.Exists(srcEntry.MetaFullPath))
        {
            ExtractGuidsFromSourceTextFile(srcEntry.MetaFullPath, srcEntry.Guid, srcName, visitedGuids, queue);
        }

        // 2. Shader / HLSL / CGINC の #include 依存を抽出
        if (ShaderCodeExtensions.Contains(ext))
        {
            try
            {
                string code = ReadAllTextShared(srcEntry.FullPath);
                string shaderDir = Path.GetDirectoryName(srcEntry.FullPath) ?? "";
                foreach (Match m in ShaderIncludeRegex.Matches(code))
                {
                    string inc = m.Groups[1].Value.Trim();
                    if (string.IsNullOrEmpty(inc))
                        continue;

                    if (inc.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
                    {
                        string normInc = inc.Replace('\\', '/');
                        if (UnityEditor.PackageManager.PackageInfo.FindForAssetPath(normInc) == null &&
                            TryFindSourcePackageForInclude(normInc, sourceIndex, out SourcePackageEntry pkgEntry) &&
                            !string.IsNullOrEmpty(pkgEntry.Guid) &&
                            visitedGuids.Add(pkgEntry.Guid))
                        {
                            queue.Enqueue((pkgEntry.Guid, false, $"{srcName} (#include \"{normInc}\")"));
                        }
                        continue;
                    }

                    string candidate = inc.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
                        ? Path.Combine(sourceIndex.ProjectRoot, inc.Replace('/', Path.DirectorySeparatorChar))
                        : Path.Combine(shaderDir, inc.Replace('/', Path.DirectorySeparatorChar));

                    string normKey = NormalizeFullPathKey(candidate);
                    if (sourceIndex.GuidByAssetFullPath.TryGetValue(normKey, out string incGuid) &&
                        !ExistsInCurrentProject(incGuid, out _) &&
                        visitedGuids.Add(incGuid))
                    {
                        queue.Enqueue((incGuid, false, srcName));
                    }
                }
            }
            catch
            {
                // 読み取り失敗時はスキップ
            }
            return;
        }

        // 3. YAML / JSON アセット本体の参照 GUID を抽出
        if (!BinaryMediaExtensions.Contains(ext) &&
            !string.Equals(ext, ".cs", StringComparison.OrdinalIgnoreCase) &&
            IsYamlOrJsonGuidAsset(srcEntry.FullPath, ext))
        {
            ExtractGuidsFromSourceTextFile(srcEntry.FullPath, srcEntry.Guid, srcName, visitedGuids, queue);
        }
    }

    private static void ExtractGuidsFromSourceTextFile(
        string filePath,
        string selfGuid,
        string referrerName,
        HashSet<string> visitedGuids,
        Queue<(string guid, bool isDirect, string referrerContext)> queue)
    {
        try
        {
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8, true))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    if (line.IndexOf("guid", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    foreach (Match m in GuidRegex.Matches(line))
                    {
                        string depGuid = m.Groups[1].Value.ToLowerInvariant();
                        if (IsBuiltInOrEmptyGuid(depGuid)) continue;
                        if (string.Equals(depGuid, selfGuid, StringComparison.OrdinalIgnoreCase)) continue;
                        if (ExistsInCurrentProject(depGuid, out _)) continue;

                        if (visitedGuids.Add(depGuid))
                        {
                            queue.Enqueue((depGuid, false, referrerName));
                        }
                    }
                }
            }
        }
        catch
        {
            // 読み取り失敗時はスキップ
        }
    }

    // ─────────────────────────────────────────────────────────
    //  Step 4: .unitypackage アーカイブ生成処理
    // ─────────────────────────────────────────────────────────

    private string BuildUnityPackageFromSource(
        List<(SourceAssetEntry entry, bool isDirect)> itemsToImport,
        SourceProjectIndex sourceIndex,
        ProgressTracker progress,
        Dictionary<string, ImportedRecord> allImportedByGuid,
        HashSet<string> allAffectedCurrentPaths)
    {
        string currentProjectRoot = GetCurrentProjectRoot();
        var reservedDestPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var packagedGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var packageEntries = new List<UnityPackageItemEntry>(itemsToImport.Count * 2);

        // フォルダ参照がある場合はファイルより先に処理して確実に記録する
        var orderedItems = itemsToImport
            .Where(x => x.entry != null && !string.IsNullOrEmpty(x.entry.Guid))
            .OrderByDescending(x => x.entry.IsDirectory)
            .ThenBy(x => x.entry.RelPath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        for (int i = 0; i < orderedItems.Count; i++)
        {
            var (srcEntry, isDirect) = orderedItems[i];
            if (ExistsInCurrentProject(srcEntry.Guid, out _))
                continue;

            if (!srcEntry.IsDirectory && !File.Exists(srcEntry.FullPath))
                continue;
            if (srcEntry.IsDirectory && !Directory.Exists(srcEntry.FullPath))
                continue;

            if (!packagedGuids.Add(srcEntry.Guid))
                continue;

            string desiredAssetPath = ComputeDesiredDestPath(srcEntry.RelPath);
            string finalAssetPath = ResolveConflictSafePath(
                desiredAssetPath,
                srcEntry.Guid,
                srcEntry.IsDirectory,
                currentProjectRoot,
                reservedDestPaths,
                out bool renamed);

            reservedDestPaths.Add(finalAssetPath);

            string parentAssetDir = Path.GetDirectoryName(finalAssetPath)?.Replace('\\', '/') ?? "Assets";

            if (_destMode == DestinationMode.KeepOriginalStructure)
            {
                CollectParentFolderEntriesForPackage(
                    parentAssetDir,
                    currentProjectRoot,
                    sourceIndex,
                    packagedGuids,
                    reservedDestPaths,
                    packageEntries);
            }

            if (!srcEntry.IsDirectory &&
                string.Equals(Path.GetExtension(finalAssetPath), ".prefab", StringComparison.OrdinalIgnoreCase))
            {
                allAffectedCurrentPaths.Add(finalAssetPath);
            }

            packageEntries.Add(new UnityPackageItemEntry
            {
                Guid = srcEntry.Guid,
                DestAssetPath = finalAssetPath,
                SourceFullPath = srcEntry.IsDirectory ? null : srcEntry.FullPath,
                MetaFullPath = srcEntry.MetaFullPath,
                IsDirectory = srcEntry.IsDirectory
            });

            allImportedByGuid[srcEntry.Guid] = new ImportedRecord
            {
                Guid = srcEntry.Guid,
                DestAssetPath = finalAssetPath,
                SourceRelPath = srcEntry.RelPath,
                IsDirect = isDirect,
                RenamedForConflict = renamed
            };
        }

        if (packageEntries.Count == 0)
            return null;

        string tempPkgDir = Path.Combine(currentProjectRoot, "Temp", "MissingAssetImporter");
        Directory.CreateDirectory(tempPkgDir);
        CleanupStaleTempPackages(tempPkgDir);

        string targetDisplayName = _targetObject != null ? _targetObject.name : "";
        if (string.IsNullOrWhiteSpace(targetDisplayName) && !string.IsNullOrEmpty(_targetAssetPath))
            targetDisplayName = Path.GetFileNameWithoutExtension(_targetAssetPath);
        string safeTargetName = SanitizeFileName(targetDisplayName);
        string preferredPath = Path.Combine(tempPkgDir, $"{safeTargetName}_MissingAssets.unitypackage");
        string outputPackagePath = preferredPath;

        try
        {
            if (File.Exists(preferredPath))
            {
                File.Delete(preferredPath);
            }
        }
        catch (IOException)
        {
            outputPackagePath = Path.Combine(tempPkgDir, $"{safeTargetName}_MissingAssets_{DateTime.Now:HHmmss}.unitypackage");
        }

        WriteUnityPackageArchive(outputPackagePath, packageEntries, progress);
        return outputPackagePath;
    }

    private static void CleanupStaleTempPackages(string tempPkgDir)
    {
        if (string.IsNullOrEmpty(tempPkgDir) || !Directory.Exists(tempPkgDir))
            return;

        try
        {
            foreach (string oldFile in Directory.EnumerateFiles(tempPkgDir, "*.unitypackage", SearchOption.TopDirectoryOnly))
            {
                try { File.Delete(oldFile); } catch { /* ロック中ファイルは無視 */ }
            }
            foreach (string oldTmp in Directory.EnumerateFiles(tempPkgDir, "*.tmp", SearchOption.TopDirectoryOnly))
            {
                try { File.Delete(oldTmp); } catch { /* ロック中ファイルは無視 */ }
            }
        }
        catch
        {
            // 一時フォルダ掃除の失敗は無視
        }
    }

    /// <summary>
    /// 元プロジェクトのフォルダ構成を維持する場合、新規作成される親フォルダに限り、
    /// GUID 競合がなければフォルダの .meta エントリも unitypackage に含める（既存フォルダの .meta は変更しない）。
    /// </summary>
    private static void CollectParentFolderEntriesForPackage(
        string assetFolderRelPath,
        string currentProjectRoot,
        SourceProjectIndex sourceIndex,
        HashSet<string> packagedGuids,
        HashSet<string> reservedDestPaths,
        List<UnityPackageItemEntry> packageEntries)
    {
        if (string.IsNullOrEmpty(assetFolderRelPath))
            return;

        string[] parts = assetFolderRelPath.Replace('\\', '/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 1)
            return; // "Assets" のみ

        string accumRel = parts[0]; // "Assets"
        for (int i = 1; i < parts.Length; i++)
        {
            accumRel += "/" + parts[i];
            if (reservedDestPaths.Contains(accumRel))
                continue;

            string fullDir = Path.Combine(currentProjectRoot, accumRel.Replace('/', Path.DirectorySeparatorChar));
            if (Directory.Exists(fullDir) || File.Exists(fullDir) || File.Exists(fullDir + ".meta"))
                continue;

            string srcMetaCandidate = Path.Combine(
                sourceIndex.ProjectRoot,
                accumRel.Replace('/', Path.DirectorySeparatorChar)) + ".meta";

            if (!File.Exists(srcMetaCandidate))
                continue;

            if (!TryReadOwnGuidFromMeta(srcMetaCandidate, out string folderGuid))
                continue;

            if (ExistsInCurrentProject(folderGuid, out _))
                continue;

            if (!packagedGuids.Add(folderGuid))
                continue;

            reservedDestPaths.Add(accumRel);
            packageEntries.Add(new UnityPackageItemEntry
            {
                Guid = folderGuid,
                DestAssetPath = accumRel,
                SourceFullPath = null,
                MetaFullPath = srcMetaCandidate,
                IsDirectory = true
            });
        }
    }

    private static void WriteUnityPackageArchive(
        string outputPackagePath,
        List<UnityPackageItemEntry> entries,
        ProgressTracker progress)
    {
        byte[] copyBuffer = new byte[81920];
        byte[] zeroPadding = new byte[1024];
        long unixMtime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int total = entries.Count;
        string tempWritePath = outputPackagePath + ".tmp";
        bool completed = false;

        try
        {
            using (var fs = new FileStream(tempWritePath, FileMode.Create, FileAccess.Write, FileShare.Read))
            using (var gz = new GZipStream(fs, System.IO.Compression.CompressionLevel.Fastest))
            {
                for (int i = 0; i < total; i++)
                {
                    UnityPackageItemEntry entry = entries[i];

                    progress?.Report(
                        $"unitypackage を作成中 ({i + 1}/{total}): {Path.GetFileName(entry.DestAssetPath)}",
                        0.70f + 0.28f * ((float)(i + 1) / total),
                        force: i == 0 || i == total - 1);

                    string guid = entry.Guid.ToLowerInvariant();
                    WriteTarHeader(gz, guid + "/", 0L, (byte)'5', unixMtime, zeroPadding);

                    byte[] pathBytes = Utf8NoBom.GetBytes(entry.DestAssetPath.Replace('\\', '/'));
                    WriteTarBytesEntry(gz, guid + "/pathname", pathBytes, zeroPadding, unixMtime);

                    if (!entry.IsDirectory && !string.IsNullOrEmpty(entry.SourceFullPath))
                    {
                        WriteTarFileEntry(gz, guid + "/asset", entry.SourceFullPath, copyBuffer, zeroPadding, unixMtime);
                    }

                    if (!string.IsNullOrEmpty(entry.MetaFullPath) && File.Exists(entry.MetaFullPath))
                    {
                        WriteTarFileEntry(gz, guid + "/asset.meta", entry.MetaFullPath, copyBuffer, zeroPadding, unixMtime);
                    }
                    else
                    {
                        byte[] fallbackMeta = BuildFallbackMetaBytes(guid, entry.IsDirectory);
                        WriteTarBytesEntry(gz, guid + "/asset.meta", fallbackMeta, zeroPadding, unixMtime);
                    }
                }

                // POSIX / USTAR 終端ブロック（512 bytes × 2 のゼロ領域）
                gz.Write(zeroPadding, 0, 1024);
            }

            if (File.Exists(outputPackagePath))
            {
                File.Delete(outputPackagePath);
            }
            File.Move(tempWritePath, outputPackagePath);
            completed = true;
        }
        finally
        {
            if (!completed)
            {
                try
                {
                    if (File.Exists(tempWritePath))
                        File.Delete(tempWritePath);
                }
                catch
                {
                    // 一時ファイル削除失敗は無視
                }
            }
        }
    }

    private static void WriteTarHeader(
        Stream tarStream,
        string entryName,
        long fileSize,
        byte typeFlag,
        long unixMtime,
        byte[] zeroPadding)
    {
        byte[] nameBytes = Utf8NoBom.GetBytes(entryName);
        bool needsPax = nameBytes.Length > 100;
        if (!needsPax)
        {
            for (int i = 0; i < nameBytes.Length; i++)
            {
                if (nameBytes[i] >= 0x80)
                {
                    needsPax = true;
                    break;
                }
            }
        }

        if (needsPax)
        {
            // POSIX.1-2001 PAX 拡張ヘッダー（100 バイト超または非 ASCII エントリ名向け）
            byte[] paxData = BuildPaxPathRecordBytes(entryName);
            WriteRawUstarHeader(tarStream, "PaxHeaders.0/entry", paxData.Length, (byte)'x', unixMtime);
            tarStream.Write(paxData, 0, paxData.Length);
            int paxRemainder = paxData.Length % 512;
            if (paxRemainder != 0)
            {
                tarStream.Write(zeroPadding, 0, 512 - paxRemainder);
            }
        }

        WriteRawUstarHeader(tarStream, entryName, fileSize, typeFlag, unixMtime);
    }

    private static byte[] BuildPaxPathRecordBytes(string path)
    {
        byte[] valueBytes = Utf8NoBom.GetBytes(path);
        // 形式: "<length> path=<value>\n"
        int baseLen = " path=".Length + valueBytes.Length + 1;
        int totalLen = baseLen + 1;
        while (true)
        {
            int digits = totalLen.ToString().Length;
            int nextTotal = digits + baseLen;
            if (nextTotal == totalLen)
                break;
            totalLen = nextTotal;
        }

        byte[] prefixBytes = Utf8NoBom.GetBytes($"{totalLen} path=");
        byte[] record = new byte[totalLen];
        Buffer.BlockCopy(prefixBytes, 0, record, 0, prefixBytes.Length);
        Buffer.BlockCopy(valueBytes, 0, record, prefixBytes.Length, valueBytes.Length);
        record[totalLen - 1] = (byte)'\n';
        return record;
    }

    private static void WriteRawUstarHeader(Stream tarStream, string entryName, long fileSize, byte typeFlag, long unixMtime)
    {
        byte[] header = new byte[512];
        byte[] nameBytes = Utf8NoBom.GetBytes(entryName);
        int nameLen = Math.Min(nameBytes.Length, 100);
        Buffer.BlockCopy(nameBytes, 0, header, 0, nameLen);

        WriteTarOctal(header, typeFlag == (byte)'5' ? 493L : 420L, 100, 8); // 0755 or 0644
        WriteTarOctal(header, 0L, 108, 8);                                  // uid
        WriteTarOctal(header, 0L, 116, 8);                                  // gid
        WriteTarOctal(header, fileSize, 124, 12);                           // size
        WriteTarOctal(header, unixMtime, 136, 12);                          // mtime

        // チェックサム計算用に 148..155 を空白で初期化
        for (int i = 148; i < 156; i++)
        {
            header[i] = (byte)' ';
        }

        header[156] = typeFlag;

        // USTAR マジック ("ustar\0" + "00")
        header[257] = (byte)'u';
        header[258] = (byte)'s';
        header[259] = (byte)'t';
        header[260] = (byte)'a';
        header[261] = (byte)'r';
        header[262] = 0;
        header[263] = (byte)'0';
        header[264] = (byte)'0';

        // devmajor / devminor (POSIX USTAR)
        WriteTarOctal(header, 0L, 329, 8);
        WriteTarOctal(header, 0L, 337, 8);

        long checksum = 0;
        for (int i = 0; i < 512; i++)
        {
            checksum += header[i];
        }

        string chkOctal = Convert.ToString(checksum, 8).PadLeft(6, '0');
        for (int i = 0; i < 6; i++)
        {
            header[148 + i] = (byte)chkOctal[i];
        }
        header[154] = 0;
        header[155] = (byte)' ';

        tarStream.Write(header, 0, 512);
    }

    private static void WriteTarOctal(byte[] header, long value, int offset, int length)
    {
        if (length == 12 && value > 0x1FFFFFFFFL)
        {
            // 8GB 超ファイル向けの GNU base-256 バイナリサイズ表現
            header[offset] = 0x80;
            for (int i = 0; i < 8; i++)
            {
                header[offset + 11 - i] = (byte)(value & 0xFF);
                value >>= 8;
            }
            return;
        }

        string octal = Convert.ToString(Math.Max(0L, value), 8);
        int digitsWidth = length - 1;
        if (octal.Length > digitsWidth)
        {
            octal = octal.Substring(octal.Length - digitsWidth);
        }
        else if (octal.Length < digitsWidth)
        {
            octal = octal.PadLeft(digitsWidth, '0');
        }

        for (int i = 0; i < digitsWidth; i++)
        {
            header[offset + i] = (byte)octal[i];
        }
        header[offset + digitsWidth] = 0;
    }

    private static void WriteTarBytesEntry(
        Stream tarStream,
        string entryName,
        byte[] content,
        byte[] zeroPadding,
        long unixMtime)
    {
        WriteTarHeader(tarStream, entryName, content.Length, (byte)'0', unixMtime, zeroPadding);
        if (content.Length > 0)
        {
            tarStream.Write(content, 0, content.Length);
            int remainder = content.Length % 512;
            if (remainder != 0)
            {
                tarStream.Write(zeroPadding, 0, 512 - remainder);
            }
        }
    }

    private static void WriteTarFileEntry(
        Stream tarStream,
        string entryName,
        string sourceFilePath,
        byte[] copyBuffer,
        byte[] zeroPadding,
        long unixMtime)
    {
        using (var inStream = new FileStream(sourceFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            long fileLength = inStream.Length;
            WriteTarHeader(tarStream, entryName, fileLength, (byte)'0', unixMtime, zeroPadding);

            long remaining = fileLength;
            while (remaining > 0)
            {
                int toRead = (int)Math.Min(copyBuffer.Length, remaining);
                int read = inStream.Read(copyBuffer, 0, toRead);
                if (read <= 0)
                {
                    int fill = (int)Math.Min(zeroPadding.Length, remaining);
                    tarStream.Write(zeroPadding, 0, fill);
                    remaining -= fill;
                    continue;
                }

                tarStream.Write(copyBuffer, 0, read);
                remaining -= read;
            }

            int remainder = (int)(fileLength % 512L);
            if (remainder != 0)
            {
                tarStream.Write(zeroPadding, 0, 512 - remainder);
            }
        }
    }

    private static byte[] BuildFallbackMetaBytes(string guid, bool isDirectory)
    {
        string meta = isDirectory
            ? $"fileFormatVersion: 2\nguid: {guid}\nfolderAsset: yes\nDefaultImporter:\n  externalObjects: {{}}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n"
            : $"fileFormatVersion: 2\nguid: {guid}\nDefaultImporter:\n  externalObjects: {{}}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n";
        return Utf8NoBom.GetBytes(meta);
    }

    private static string SanitizeFileName(string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return "MissingAssets";

        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(rawName.Length);
        foreach (char c in rawName.Trim())
        {
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        }

        string cleaned = sb.ToString().Trim().TrimEnd('.');
        if (cleaned.Length > 64)
        {
            cleaned = cleaned.Substring(0, 64).Trim().TrimEnd('.');
        }
        if (string.IsNullOrEmpty(cleaned))
            return "MissingAssets";

        if (WindowsReservedNames.Contains(cleaned))
            cleaned = "_" + cleaned;

        return cleaned;
    }

    private string ComputeDesiredDestPath(string srcRelPath)
    {
        if (_destMode == DestinationMode.KeepOriginalStructure)
        {
            return srcRelPath.Replace('\\', '/');
        }

        string baseFolder = TryNormalizeCustomDestFolder(_customDestFolder, out string norm, out _)
            ? norm
            : "Assets/ImportedMissing";
        string inner = srcRelPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
            ? srcRelPath.Substring("Assets/".Length)
            : srcRelPath;

        return $"{baseFolder}/{inner}";
    }

    /// <summary>
    /// 保存先に既に別 GUID の同名ファイルが存在する場合、既存ファイルを破壊しないよう連番パスを生成する。
    /// </summary>
    private static string ResolveConflictSafePath(
        string desiredAssetPath,
        string incomingGuid,
        bool isDirectory,
        string currentProjectRoot,
        HashSet<string> reservedDestPaths,
        out bool renamed)
    {
        renamed = false;
        string fullDesired = Path.Combine(currentProjectRoot, desiredAssetPath.Replace('/', Path.DirectorySeparatorChar));
        bool reservedAlready = reservedDestPaths != null && reservedDestPaths.Contains(desiredAssetPath);
        bool existsOnDisk = File.Exists(fullDesired) || Directory.Exists(fullDesired) || File.Exists(fullDesired + ".meta");

        if (!reservedAlready && !existsOnDisk)
        {
            return desiredAssetPath;
        }

        if (!reservedAlready)
        {
            string existingGuid = AssetDatabase.AssetPathToGUID(desiredAssetPath);
            if (string.IsNullOrEmpty(existingGuid) && File.Exists(fullDesired + ".meta"))
            {
                TryReadOwnGuidFromMeta(fullDesired + ".meta", out existingGuid);
            }

            if (string.Equals(existingGuid, incomingGuid, StringComparison.OrdinalIgnoreCase))
            {
                return desiredAssetPath;
            }
        }

        // 別アセットが同名で存在するため、ユニークな別名にして既存アセットの上書きを防止
        renamed = true;
        string dir = Path.GetDirectoryName(desiredAssetPath)?.Replace('\\', '/') ?? "Assets";
        string baseName = isDirectory
            ? Path.GetFileName(desiredAssetPath)
            : Path.GetFileNameWithoutExtension(desiredAssetPath);
        string ext = isDirectory ? "" : Path.GetExtension(desiredAssetPath);

        for (int counter = 1; counter < 100000; counter++)
        {
            string candidate = $"{dir}/{baseName} ({counter}){ext}";
            if (reservedDestPaths != null && reservedDestPaths.Contains(candidate))
                continue;

            string candidateFull = Path.Combine(currentProjectRoot, candidate.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(candidateFull) && !Directory.Exists(candidateFull) && !File.Exists(candidateFull + ".meta"))
            {
                return candidate;
            }
        }

        throw new IOException($"重複回避用の保存先パスを生成できませんでした: {desiredAssetPath}");
    }

    private static void ReimportAssetPathsOrdered(IEnumerable<string> paths)
    {
        // 非 Prefab（Material, Controller, FBX 等）を先に、Prefab を後に再インポートして依存解決を確実にする
        // （.unity シーンファイルは開いているシーンへの意図しない再読込を防ぐため除外）
        var validPaths = paths
            .Where(p => !string.IsNullOrEmpty(p) &&
                        p.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) &&
                        !p.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (string p in validPaths)
        {
            string full = GetCurrentProjectFullPath(p);
            if (!string.IsNullOrEmpty(full) && File.Exists(full))
            {
                try
                {
                    AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceUpdate);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[MissingAssetImporter] 再インポートに失敗しました ({p}): {ex.Message}");
                }
            }
        }

        // ネストされた Variant チェーン（Base -> Variant）の順序によっては 1 回で解消しきらない場合があるため、
        // まだ BrokenPrefabAsset のままの .prefab を最大 3 回まで追加再インポートする
        var remainingBroken = validPaths
            .Where(p => p.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) &&
                        File.Exists(GetCurrentProjectFullPath(p)) &&
                        IsBrokenPrefabAssetAtPath(p))
            .ToList();

        int prevCount = remainingBroken.Count;
        for (int pass = 0; pass < 3 && remainingBroken.Count > 0; pass++)
        {
            foreach (string p in remainingBroken)
            {
                try
                {
                    AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceUpdate);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[MissingAssetImporter] Broken Prefab の再インポートに失敗しました ({p}): {ex.Message}");
                }
            }

            remainingBroken = remainingBroken
                .Where(IsBrokenPrefabAssetAtPath)
                .ToList();

            if (remainingBroken.Count == 0 || remainingBroken.Count >= prevCount)
                break;

            prevCount = remainingBroken.Count;
        }
    }

    // ─────────────────────────────────────────────────────────
    //  ユーティリティ
    // ─────────────────────────────────────────────────────────

    private static bool IsBuiltInOrEmptyGuid(string guid)
    {
        if (string.IsNullOrEmpty(guid) || guid.Length != 32) return true;
        // 00000000000000000000000000000000 および Unity 組み込みリソース (0000000000000000e000000000000000 等)
        if (guid.StartsWith("0000000000000000", StringComparison.Ordinal) &&
            guid.EndsWith("000000000000000", StringComparison.Ordinal))
        {
            return true;
        }
        return false;
    }

    private static bool ExistsInCurrentProject(string guid, out string existingAssetPath)
    {
        existingAssetPath = null;
        if (IsBuiltInOrEmptyGuid(guid)) return true;

        string path = AssetDatabase.GUIDToAssetPath(guid);
        if (string.IsNullOrEmpty(path)) return false;

        if (path.StartsWith("Resources/", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("Library/", StringComparison.OrdinalIgnoreCase))
        {
            existingAssetPath = path;
            return true;
        }

        try
        {
            string full = GetCurrentProjectFullPath(path);
            if (!string.IsNullOrEmpty(full) && (File.Exists(full) || Directory.Exists(full)))
            {
                existingAssetPath = path;
                return true;
            }
        }
        catch
        {
            // 無効なパスは下にフォールバック
        }

        if (path.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
        {
            var pkgInfo = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path);
            if (pkgInfo != null && !string.IsNullOrEmpty(pkgInfo.resolvedPath))
            {
                string prefix = "Packages/" + pkgInfo.name;
                string sub = path.Length > prefix.Length ? path.Substring(prefix.Length).TrimStart('/') : "";
                string resolvedTarget = string.IsNullOrEmpty(sub)
                    ? pkgInfo.resolvedPath
                    : Path.Combine(pkgInfo.resolvedPath, sub.Replace('/', Path.DirectorySeparatorChar));

                if (File.Exists(resolvedTarget) || Directory.Exists(resolvedTarget))
                {
                    existingAssetPath = path;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryReadOwnGuidFromMeta(string metaPath, out string guid)
    {
        guid = null;
        try
        {
            byte[] buffer = new byte[512];
            int read;
            long fileLen;
            using (var fs = new FileStream(metaPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                fileLen = fs.Length;
                read = fs.Read(buffer, 0, buffer.Length);
            }
            if (read <= 0) return false;

            int offset = (read >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF) ? 3 : 0;
            string head = Encoding.UTF8.GetString(buffer, offset, read - offset);
            Match m = MetaOwnGuidRegex.Match(head);
            if (m.Success)
            {
                guid = m.Groups[1].Value.ToLowerInvariant();
                return true;
            }

            // ヘッダー先頭 512 バイトに収まらなかった場合のフォールバック（最大 64 行）
            if (fileLen > buffer.Length)
            {
                using (var fs = new FileStream(metaPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs, Encoding.UTF8, true))
                {
                    for (int lineNo = 0; lineNo < 64; lineNo++)
                    {
                        string line = sr.ReadLine();
                        if (line == null) break;
                        Match lm = MetaOwnGuidRegex.Match(line);
                        if (lm.Success)
                        {
                            guid = lm.Groups[1].Value.ToLowerInvariant();
                            return true;
                        }
                    }
                }
            }
        }
        catch
        {
            return false;
        }
        return false;
    }

    private static bool IsYamlOrJsonGuidAsset(string fullPath, string ext)
    {
        if (JsonGuidExtensions.Contains(ext)) return true;

        try
        {
            byte[] buf = new byte[32];
            int read;
            using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                read = fs.Read(buf, 0, buf.Length);
            }
            if (read < 5) return false;

            int offset = 0;
            // UTF-8 BOM スキップ
            if (read >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF)
                offset = 3;

            if (read - offset >= 5 &&
                buf[offset] == (byte)'%' &&
                buf[offset + 1] == (byte)'Y' &&
                buf[offset + 2] == (byte)'A' &&
                buf[offset + 3] == (byte)'M' &&
                buf[offset + 4] == (byte)'L')
            {
                return true;
            }
        }
        catch
        {
            return false;
        }
        return false;
    }

    private static string ReadAllTextShared(string path)
    {
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var sr = new StreamReader(fs, Encoding.UTF8, true))
        {
            return sr.ReadToEnd();
        }
    }

    private static void CopyFileShared(string srcPath, string dstPath)
    {
        string dstDir = Path.GetDirectoryName(dstPath);
        if (!string.IsNullOrEmpty(dstDir) && !Directory.Exists(dstDir))
        {
            Directory.CreateDirectory(dstDir);
        }

        // 既存ファイルが ReadOnly 属性だった場合でも安全に書き込めるようにする
        if (File.Exists(dstPath))
        {
            FileAttributes attrs = File.GetAttributes(dstPath);
            if ((attrs & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(dstPath, attrs & ~FileAttributes.ReadOnly);
            }
        }

        using (var inStream = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var outStream = new FileStream(dstPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            inStream.CopyTo(outStream);
        }
    }

    private static string GetCurrentProjectRoot()
    {
        return Directory.GetParent(Application.dataPath)?.FullName ?? "";
    }

    private static string GetCurrentProjectFullPath(string assetRelPath)
    {
        if (string.IsNullOrEmpty(assetRelPath)) return "";
        try
        {
            string projectRoot = GetCurrentProjectRoot();
            if (string.IsNullOrEmpty(projectRoot))
                return Path.GetFullPath(assetRelPath);

            return Path.GetFullPath(Path.Combine(projectRoot, assetRelPath.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch
        {
            return "";
        }
    }

    private static bool IsSubPathOf(string candidatePath, string baseDir)
    {
        if (string.IsNullOrEmpty(candidatePath) || string.IsNullOrEmpty(baseDir)) return false;
        try
        {
            string normBase = NormalizeFullPathKey(baseDir) + "/";
            string normCandidate = NormalizeFullPathKey(candidatePath);
            return normCandidate.StartsWith(normBase, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string GetRelativePathNormalized(string basePath, string fullPath)
    {
        string normBase = Path.GetFullPath(basePath).TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
        string normFull = Path.GetFullPath(fullPath);

        if (normFull.StartsWith(normBase, StringComparison.OrdinalIgnoreCase))
        {
            return normFull.Substring(normBase.Length).Replace('\\', '/');
        }

        Uri baseUri = new Uri(normBase);
        Uri fullUri = new Uri(normFull);
        return Uri.UnescapeDataString(baseUri.MakeRelativeUri(fullUri).ToString()).Replace('\\', '/');
    }

    private static string NormalizeFullPathKey(string path)
    {
        return Path.GetFullPath(path).TrimEnd('/', '\\').Replace('\\', '/');
    }

    private static bool PathsEqual(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        try
        {
            return string.Equals(NormalizeFullPathKey(a), NormalizeFullPathKey(b), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryNormalizeCustomDestFolder(string rawFolder, out string normalized, out string errorMessage)
    {
        normalized = null;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(rawFolder))
        {
            errorMessage = "保存先フォルダは 'Assets' から始まる有効なパスを指定してください。";
            return false;
        }

        string[] segments = rawFolder.Trim().Replace('\\', '/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || !string.Equals(segments[0], "Assets", StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "保存先フォルダは 'Assets' または 'Assets/...' の形式で指定してください。";
            return false;
        }

        char[] invalidChars = Path.GetInvalidFileNameChars();
        segments[0] = "Assets";

        for (int i = 1; i < segments.Length; i++)
        {
            string seg = segments[i].Trim();
            if (string.IsNullOrEmpty(seg) || seg == "." || seg == "..")
            {
                errorMessage = "保存先フォルダに '.' や '..' などの相対指定は使用できません。";
                return false;
            }
            if (seg.IndexOfAny(invalidChars) >= 0 || seg.EndsWith(".", StringComparison.Ordinal) || WindowsReservedNames.Contains(seg))
            {
                errorMessage = $"保存先フォルダに無効なフォルダ名が含まれています: '{seg}'";
                return false;
            }
            segments[i] = seg;
        }

        normalized = string.Join("/", segments);
        return true;
    }

    private void SetStatus(string msg, MessageType type)
    {
        _statusMessage = msg;
        _statusType = type;
        Repaint();
    }
}
#endif
