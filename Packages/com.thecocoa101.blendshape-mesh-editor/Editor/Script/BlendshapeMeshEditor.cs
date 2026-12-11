#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

/// <summary>
/// Blendshape Mesh Editor — Cocoa's Toolbox
/// SkinnedMeshRenderer に対して、SceneView 上で Blender の編集モード（Edit Mode）のように
/// 頂点・辺・面・アイランドを選択・変形し、その差分を BlendShape（シェイプキー）として新規 .mesh に保存するツール。
///
/// [主な機能]
/// ・Blender Edit Mode 風の選択（頂点/辺/面/アイランドLキー、Box選択B、ブラシ選択C、透過選択Alt+Z、選択拡大縮小）
/// ・同一座標頂点（UVシーム・法線スプリット）の自動結合移動（シーム裂け防止）
/// ・プロポーショナル編集（Oキー、半径調整、各種減衰カーブ、接続トポロジーのみ減衰対応）
/// ・X軸ミラー対称編集（X-Mirror）
/// ・移動(G/W) / 回転(R/E) / スケール(S) ギズモ ＆ グラブ / プッシュ・プル / スムーズブラシ
/// ・ボーン回転・スケール状態下でも見た目通りに変形できる逆スキニング計算
/// ・既存 BlendShape の読み込み・微調整・派生作成
/// ・全頂点属性・BoneWeights・Bindposes・全UV・既存全BlendShapeを完全維持した非破壊 .mesh 保存
/// </summary>
public class BlendshapeMeshEditor : EditorWindow
{
    // ─────────────────────────────────────────────────────────
    //  定数・列挙型
    // ─────────────────────────────────────────────────────────

    private const string WINDOW_TITLE = "Blendshape Mesh Editor";
    private const string DEFAULT_SAVE_DIR = "Assets/EditedBlendshapeMeshes";
    private const string ASSET_SUFFIX_MARKER = "_BSEdit-";

    public enum SelectElementMode
    {
        Vertex = 0,
        Edge = 1,
        Face = 2,
        Island = 3
    }

    public enum SelectionTool
    {
        ClickOrBox = 0,
        CircleBrush = 1
    }

    public enum TransformTool
    {
        GizmoMove = 0,
        GizmoRotate = 1,
        GizmoScale = 2,
        GrabBrush = 3,
        PushPullBrush = 4,
        SmoothBrush = 5
    }

    public enum FalloffType
    {
        Smooth = 0,
        Sphere = 1,
        Root = 2,
        Sharp = 3,
        Linear = 4,
        Constant = 5
    }

    public enum PivotSpace
    {
        Global = 0,
        Local = 1,
        Normal = 2
    }

    public enum BaseShapeMode
    {
        NewShape = 0,
        ModifyExistingShape = 1
    }

    public enum ApplyMode
    {
        ReplaceInPlace = 0,
        DuplicateObject = 1,
        SaveAssetOnly = 2
    }

    // ─────────────────────────────────────────────────────────
    //  シリアライズ状態
    // ─────────────────────────────────────────────────────────

    [SerializeField] private GameObject _targetRootOrGo;
    [SerializeField] private SkinnedMeshRenderer _activeSMR;
    [SerializeField] private bool _editModeActive = false;

    // ベースシェイプ設定
    [SerializeField] private BaseShapeMode _baseShapeMode = BaseShapeMode.NewShape;
    [SerializeField] private int _sourceBlendShapeIndex = -1;
    [SerializeField] private string _newShapeName = "New_Shape";
    [SerializeField] private bool _recalculateNormals = true;

    // 編集ツール設定
    [SerializeField] private SelectElementMode _elementMode = SelectElementMode.Vertex;
    [SerializeField] private SelectionTool _selectionTool = SelectionTool.ClickOrBox;
    [SerializeField] private TransformTool _transformTool = TransformTool.GizmoMove;
    [SerializeField] private PivotSpace _pivotSpace = PivotSpace.Global;
    [SerializeField] private bool _xRaySelect = false;
    [SerializeField] private bool _weldCoincidentVertices = true;

    // プロポーショナル編集設定
    [SerializeField] private bool _proportionalEditing = true;
    [SerializeField] private float _proportionalRadius = 0.08f;
    [SerializeField] private FalloffType _falloffType = FalloffType.Smooth;
    [SerializeField] private bool _proportionalConnectedOnly = false;

    // 対称編集
    [SerializeField] private bool _xMirror = false;
    [SerializeField] private float _xMirrorThreshold = 0.001f;

    // ブラシ設定
    [SerializeField] private float _brushRadius = 0.05f;
    [SerializeField] private float _brushStrength = 0.5f;
    [SerializeField] private float _circleSelectRadiusPx = 30f;

    // プレビュー設定
    [SerializeField] private float _previewWeight = 100f; // 0..100
    [SerializeField] private bool _livePreview = true;

    // 保存設定
    [SerializeField] private ApplyMode _applyMode = ApplyMode.ReplaceInPlace;
    [SerializeField] private string _saveFolderPath = "";
    [SerializeField] private bool _autoSetWeightAfterSave = true;

    // 頂点ごとのローカル BlendShape デルタ（バインドポーズ空間・Undo/ドメインリロード対応）
    [SerializeField] private Vector3[] _localDeltas;
    // 選択クラスタIDのシリアライズ用ストレージ（Undo/ドメインリロード対応）
    [SerializeField] private List<int> _selectedClusterStorage = new List<int>();
    [SerializeField] private bool _hasUnsavedEdits = false;

    // UI表示
    [SerializeField] private Vector2 _scrollMain;
    [SerializeField] private bool _foldTarget = true;
    [SerializeField] private bool _foldTools = true;
    [SerializeField] private bool _foldProportional = true;
    [SerializeField] private bool _foldQuickDeform = true;
    [SerializeField] private bool _foldSave = true;
    [SerializeField] private string _statusMessage = "";
    [SerializeField] private MessageType _statusType = MessageType.Info;

    // ─────────────────────────────────────────────────────────
    //  ランタイム状態
    // ─────────────────────────────────────────────────────────

    private List<SkinnedMeshRenderer> _candidateSMRs = new List<SkinnedMeshRenderer>();
    private string[] _candidateSMRNames = Array.Empty<string>();
    private string[] _existingBlendShapeNames = Array.Empty<string>();

    // メッシュトポロジー・スキニング管理
    private BSEditTopology _topology;
    private BSEditSkinning _skinning;
    private bool _isMeshReadable = true;
    private bool _isTargetPersistentAsset = false;

    // 選択状態（クラスタIDの HashSet、_selectedClusterStorage と同期）
    private readonly HashSet<int> _selectedClusters = new HashSet<int>();

    // ギズモ操作中の変形開始時スナップショット
    private Vector3[] _dragInitialDeltas;
    private Vector3[] _dragStartClusterWorldPositions;
    private Dictionary<int, float> _dragProportionalWeights;
    private Vector3 _dragStartWorldPos;
    private Vector3 _dragCurrentWorldPos;
    private Quaternion _dragStartWorldRot;
    private Quaternion _dragCurrentWorldRot;
    private Vector3 _dragCurrentWorldScale = Vector3.one;
    private bool _isManipulatingGizmo = false;

    // ブラシドラッグ状態
    private bool _isBrushDragging = false;
    private Vector3 _brushDragStartPoint;
    private Vector3 _brushCurrentPoint;
    private Dictionary<int, float> _grabBrushWeights;

    // 矩形選択 (Box Select) 状態
    private bool _isBoxSelecting = false;
    private Vector2 _boxSelectStartPos;
    private Vector2 _boxSelectCurrentPos;

    // サークル選択 (Circle Brush) 状態
    private bool _isCircleSelecting = false;

    // ホバー要素
    private int _hoveredClusterId = -1;
    private int _hoveredTriangleId = -1;
    private Vector3 _hoveredHitPoint;
    private bool _hasHoveredHitPoint = false;

    // HUD 領域（クリック貫通防止）
    private Rect _lastHudRect;

    // プレビュー用一時メッシュ & 元データキャッシュ
    private SkinnedMeshRenderer _previewTargetSMR;
    private Mesh _originalSharedMesh;
    private Mesh _tempPreviewMesh;
    private bool _previewApplied = false;
    private Vector3[] _cachedBaseVertices;
    private Vector3[] _cachedBaseNormals;
    private Vector4[] _cachedBaseTangents;
    private Vector3[] _cachedBaseRecalcNormals;
    private Vector3[] _previewVertsBuffer;
    private Vector3[] _loadedSourceNormalDeltas;
    private Vector3[] _loadedSourceTangentDeltas;

    // 元の BlendShape ウェイト退避（既存シェイプ修正時、二重変形を防ぐため編集中のみ 0 にする）
    private int _suppressedSourceShapeIndex = -1;
    private float _savedSourceShapeWeight = -1f;

    // Unity 標準ツールギズモの非表示退避
    private bool _didHideUnityTools = false;
    private bool _prevToolsHidden = false;
    private bool _restorePreviewAfterSceneSave = false;
    private bool _restorePreviewAfterPrefabSave = false;

    // GL オーバーレイ用マテリアル（インスタンス単位で確実に破棄）
    private Material _overlayZTestMat;
    private Material _overlayAlwaysMat;

    // GUIStyle
    private GUIStyle _headerTitleStyle;
    private GUIStyle _subHeaderStyle;
    private GUIStyle _modeBtnActiveStyle;
    private GUIStyle _modeBtnIdleStyle;
    private GUIStyle _actionBtnStyle;

    private GUIStyle HeaderTitleStyle => _headerTitleStyle ?? (_headerTitleStyle = new GUIStyle(EditorStyles.boldLabel) { fontSize = 13 });
    private GUIStyle SubHeaderStyle => _subHeaderStyle ?? (_subHeaderStyle = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true });
    private GUIStyle ModeBtnActiveStyle => _modeBtnActiveStyle ?? (_modeBtnActiveStyle = new GUIStyle(GUI.skin.button) { fontStyle = FontStyle.Bold, normal = { textColor = new Color(0.2f, 0.9f, 1f) } });
    private GUIStyle ModeBtnIdleStyle => _modeBtnIdleStyle ?? (_modeBtnIdleStyle = new GUIStyle(GUI.skin.button));
    private GUIStyle ActionBtnStyle => _actionBtnStyle ?? (_actionBtnStyle = new GUIStyle(GUI.skin.button) { fontStyle = FontStyle.Bold, fixedHeight = 32f });

    // ─────────────────────────────────────────────────────────
    //  メニュー登録
    // ─────────────────────────────────────────────────────────

    [MenuItem("Tools/Cocoa's Toolbox/Blendshape Mesh Editor")]
    public static void Open()
    {
        var win = GetWindow<BlendshapeMeshEditor>(false, WINDOW_TITLE, true);
        win.minSize = new Vector2(440f, 660f);
        win.Show();
        if (win._activeSMR == null && Selection.activeGameObject != null)
        {
            win.SetTarget(Selection.activeGameObject);
        }
    }

    [MenuItem("GameObject/Cocoa's Toolbox/Blendshape Mesh Editor", false, 26)]
    private static void OpenFromHierarchy(MenuCommand command)
    {
        GameObject go = command.context as GameObject ?? Selection.activeGameObject;
        var win = GetWindow<BlendshapeMeshEditor>(false, WINDOW_TITLE, true);
        win.minSize = new Vector2(440f, 660f);
        win.Show();
        win.Focus();
        if (go != null)
        {
            win.SetTarget(go);
        }
    }

    [MenuItem("CONTEXT/SkinnedMeshRenderer/Blendshape Mesh Editor")]
    private static void OpenFromSMRContext(MenuCommand command)
    {
        var smr = command.context as SkinnedMeshRenderer;
        var win = GetWindow<BlendshapeMeshEditor>(false, WINDOW_TITLE, true);
        win.minSize = new Vector2(440f, 660f);
        win.Show();
        win.Focus();
        if (smr != null)
        {
            win.SetDirectSMR(smr);
        }
    }

    // ─────────────────────────────────────────────────────────
    //  ライフサイクル管理
    // ─────────────────────────────────────────────────────────

    private void OnEnable()
    {
        minSize = new Vector2(440f, 660f);
        saveChangesMessage = "未保存のメッシュ変形があります。BlendShape として .mesh 保存しますか？";

        SceneView.duringSceneGui -= OnSceneGUI;
        SceneView.duringSceneGui += OnSceneGUI;
        Undo.undoRedoPerformed -= OnUndoRedo;
        Undo.undoRedoPerformed += OnUndoRedo;
        AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
        AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
        EditorApplication.playModeStateChanged -= OnPlayModeChange;
        EditorApplication.playModeStateChanged += OnPlayModeChange;
        EditorSceneManager.sceneSaving -= OnSceneSaving;
        EditorSceneManager.sceneSaving += OnSceneSaving;
        EditorSceneManager.sceneSaved -= OnSceneSaved;
        EditorSceneManager.sceneSaved += OnSceneSaved;
        PrefabStage.prefabSaving -= OnPrefabSaving;
        PrefabStage.prefabSaving += OnPrefabSaving;
        PrefabStage.prefabSaved -= OnPrefabSaved;
        PrefabStage.prefabSaved += OnPrefabSaved;
        PrefabStage.prefabStageClosing -= OnPrefabStageClosing;
        PrefabStage.prefabStageClosing += OnPrefabStageClosing;

        if (_targetRootOrGo != null)
        {
            RefreshCandidateSMRs(_targetRootOrGo);
        }

        if (_activeSMR != null)
        {
            RebuildContext(preserveDeltas: true);
        }
        else if (_targetRootOrGo != null)
        {
            SetTarget(_targetRootOrGo);
        }

        SyncUnsavedState();
    }

    private void OnDisable()
    {
        SceneView.duringSceneGui -= OnSceneGUI;
        Undo.undoRedoPerformed -= OnUndoRedo;
        AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
        EditorApplication.playModeStateChanged -= OnPlayModeChange;
        EditorSceneManager.sceneSaving -= OnSceneSaving;
        EditorSceneManager.sceneSaved -= OnSceneSaved;
        PrefabStage.prefabSaving -= OnPrefabSaving;
        PrefabStage.prefabSaved -= OnPrefabSaved;
        PrefabStage.prefabStageClosing -= OnPrefabStageClosing;
        CancelActiveInteractions();
        StopPreviewAndRestore();
        CleanupOverlayMaterials();
        _skinning?.Dispose();
        _skinning = null;
    }

    private void OnDestroy()
    {
        CancelActiveInteractions();
        StopPreviewAndRestore();
        CleanupOverlayMaterials();
        _skinning?.Dispose();
        _skinning = null;
    }

    private void OnBeforeAssemblyReload()
    {
        CancelActiveInteractions();
        StopPreviewAndRestore();
        CleanupOverlayMaterials();
        _skinning?.Dispose();
        _skinning = null;
    }

    private void OnPlayModeChange(PlayModeStateChange state)
    {
        if (state == PlayModeStateChange.ExitingEditMode)
        {
            CancelActiveInteractions();
            _editModeActive = false;
            StopPreviewAndRestore();
            Repaint();
        }
    }

    private void OnSceneSaving(Scene scene, string path)
    {
        if (_previewApplied)
        {
            _restorePreviewAfterSceneSave = _editModeActive;
            CancelActiveInteractions();
            StopPreviewAndRestore();
        }
    }

    private void OnSceneSaved(Scene scene)
    {
        if (_restorePreviewAfterSceneSave)
        {
            _restorePreviewAfterSceneSave = false;
            if (_editModeActive && _activeSMR != null && _originalSharedMesh != null && _isMeshReadable && !_isTargetPersistentAsset)
            {
                SuppressSourceShapeWeightIfNeeded();
                HideUnityTools();
                ApplyPreviewMesh();
            }
        }
    }

    private void OnPrefabSaving(GameObject prefabRoot)
    {
        if (_previewApplied)
        {
            _restorePreviewAfterPrefabSave = _editModeActive;
            CancelActiveInteractions();
            StopPreviewAndRestore();
        }
    }

    private void OnPrefabSaved(GameObject prefabRoot)
    {
        if (_restorePreviewAfterPrefabSave)
        {
            _restorePreviewAfterPrefabSave = false;
            if (_editModeActive && _activeSMR != null && _originalSharedMesh != null && _isMeshReadable && !_isTargetPersistentAsset)
            {
                SuppressSourceShapeWeightIfNeeded();
                HideUnityTools();
                ApplyPreviewMesh();
            }
        }
    }

    private void OnPrefabStageClosing(PrefabStage stage)
    {
        if (stage == null) return;
        bool affectsTarget = _activeSMR == null || _activeSMR.gameObject.scene == stage.scene;
        if (affectsTarget && (_previewApplied || _editModeActive || _didHideUnityTools))
        {
            _restorePreviewAfterPrefabSave = false;
            CancelActiveInteractions();
            _editModeActive = false;
            StopPreviewAndRestore();
            Repaint();
        }
    }

    private static bool IsPersistentOrNonSceneSMR(SkinnedMeshRenderer smr)
    {
        if (smr == null) return false;
        return EditorUtility.IsPersistent(smr) || !smr.gameObject.scene.IsValid();
    }

    public override void SaveChanges()
    {
        if (BakeAndSaveMesh())
        {
            base.SaveChanges();
        }
    }

    public override void DiscardChanges()
    {
        CancelActiveInteractions();
        _editModeActive = false;
        StopPreviewAndRestore();
        if (_localDeltas != null)
            Array.Clear(_localDeltas, 0, _localDeltas.Length);
        SetUnsavedEdits(false);
        base.DiscardChanges();
    }

    private void OnUndoRedo()
    {
        CancelActiveInteractions();

        // ReplaceInPlace 保存後の Undo 等で SMR.sharedMesh が元メッシュへ戻った場合はコンテキストを再同期
        if (!_editModeActive && !_previewApplied && _activeSMR != null && _activeSMR.sharedMesh != _originalSharedMesh)
        {
            RebuildContext(preserveDeltas: false);
            Repaint();
            SceneView.RepaintAll();
            return;
        }

        SyncSelectionFromStorage();

        if (_originalSharedMesh != null && (_localDeltas == null || _localDeltas.Length != _originalSharedMesh.vertexCount))
        {
            _localDeltas = new Vector3[_originalSharedMesh.vertexCount];
        }

        SyncUnsavedState();

        if (_editModeActive && _activeSMR != null && _originalSharedMesh != null && _isMeshReadable && !_isTargetPersistentAsset)
        {
            HideUnityTools();
            ApplyPreviewMesh();
        }
        else if (!_editModeActive && _previewApplied)
        {
            StopPreviewAndRestore();
        }

        Repaint();
        SceneView.RepaintAll();
    }

    private void SetUnsavedEdits(bool unsaved)
    {
        _hasUnsavedEdits = unsaved && HasAnyDeltas();
        hasUnsavedChanges = _hasUnsavedEdits;
    }

    private void SyncUnsavedState()
    {
        bool hasAny = HasAnyDeltas();
        if (!hasAny) _hasUnsavedEdits = false;
        hasUnsavedChanges = _hasUnsavedEdits && hasAny;
    }

    private bool ConfirmDiscardUnsavedEdits(string actionDescription)
    {
        if (!_hasUnsavedEdits || !HasAnyDeltas()) return true;
        return EditorUtility.DisplayDialog(
            "未保存の変形があります",
            $"現在編集中の未保存の変形を破棄して{actionDescription}しますか？",
            "破棄して続行",
            "キャンセル");
    }

    private void SyncSelectionToStorage()
    {
        _selectedClusterStorage.Clear();
        foreach (int c in _selectedClusters)
            _selectedClusterStorage.Add(c);
    }

    private void SyncSelectionFromStorage()
    {
        _selectedClusters.Clear();
        if (_selectedClusterStorage == null) return;
        int maxClusters = _topology != null ? _topology.ClusterCount : int.MaxValue;
        for (int i = 0; i < _selectedClusterStorage.Count; i++)
        {
            int c = _selectedClusterStorage[i];
            if (c >= 0 && c < maxClusters)
                _selectedClusters.Add(c);
        }
    }

    private void HideUnityTools()
    {
        if (!_didHideUnityTools)
        {
            _prevToolsHidden = Tools.hidden;
            Tools.hidden = true;
            _didHideUnityTools = true;
        }
    }

    private void RestoreUnityTools()
    {
        if (_didHideUnityTools)
        {
            Tools.hidden = _prevToolsHidden;
            _didHideUnityTools = false;
        }
    }

    private void CancelActiveInteractions()
    {
        if (_isManipulatingGizmo || _isBrushDragging || _isBoxSelecting || _isCircleSelecting)
        {
            if (GUIUtility.hotControl != 0)
                GUIUtility.hotControl = 0;
        }
        _isManipulatingGizmo = false;
        _dragInitialDeltas = null;
        _dragStartClusterWorldPositions = null;
        _dragProportionalWeights = null;
        _isBrushDragging = false;
        _grabBrushWeights = null;
        _isBoxSelecting = false;
        _isCircleSelecting = false;
    }

    // ─────────────────────────────────────────────────────────
    //  ターゲット設定 & コンテキスト構築
    // ─────────────────────────────────────────────────────────

    private void RefreshCandidateSMRs(GameObject go)
    {
        _candidateSMRs.Clear();
        if (go != null)
        {
            _candidateSMRs.AddRange(go.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(s => s != null && s.sharedMesh != null));
        }
        _candidateSMRNames = _candidateSMRs.Select((s, idx) => $"{idx}: {s.gameObject.name}").ToArray();
    }

    public void SetTarget(GameObject go)
    {
        if (go != _targetRootOrGo && !ConfirmDiscardUnsavedEdits("対象 GameObject を変更"))
            return;

        CancelActiveInteractions();
        _editModeActive = false;
        StopPreviewAndRestore();

        _targetRootOrGo = go;
        RefreshCandidateSMRs(go);

        var directSmr = go != null ? go.GetComponent<SkinnedMeshRenderer>() : null;
        if (directSmr != null && _candidateSMRs.Contains(directSmr))
            _activeSMR = directSmr;
        else
            _activeSMR = _candidateSMRs.Count > 0 ? _candidateSMRs[0] : null;

        SetUnsavedEdits(false);
        RebuildContext(preserveDeltas: false);
        Repaint();
        SceneView.RepaintAll();
    }

    public void SetDirectSMR(SkinnedMeshRenderer smr)
    {
        if (smr == null) return;
        if (smr != _activeSMR && !ConfirmDiscardUnsavedEdits("対象 SkinnedMeshRenderer を変更"))
            return;

        CancelActiveInteractions();
        _editModeActive = false;
        StopPreviewAndRestore();

        _targetRootOrGo = smr.gameObject;
        _candidateSMRs = new List<SkinnedMeshRenderer> { smr };
        _candidateSMRNames = new[] { $"0: {smr.gameObject.name}" };
        _activeSMR = smr;

        SetUnsavedEdits(false);
        RebuildContext(preserveDeltas: false);
        Repaint();
        SceneView.RepaintAll();
    }

    private void RebuildContext(bool preserveDeltas)
    {
        CancelActiveInteractions();
        StopPreviewAndRestore();
        _skinning?.Dispose();
        _skinning = null;

        _cachedBaseVertices = null;
        _cachedBaseNormals = null;
        _cachedBaseTangents = null;
        _cachedBaseRecalcNormals = null;
        _previewVertsBuffer = null;
        _hoveredClusterId = -1;
        _hoveredTriangleId = -1;
        _hasHoveredHitPoint = false;

        if (_activeSMR == null || _activeSMR.sharedMesh == null)
        {
            _originalSharedMesh = null;
            _topology = null;
            _localDeltas = null;
            _loadedSourceNormalDeltas = null;
            _loadedSourceTangentDeltas = null;
            _selectedClusters.Clear();
            SyncSelectionToStorage();
            _existingBlendShapeNames = Array.Empty<string>();
            _isMeshReadable = true;
            _isTargetPersistentAsset = false;
            _editModeActive = false;
            SetUnsavedEdits(false);
            return;
        }

        _isTargetPersistentAsset = IsPersistentOrNonSceneSMR(_activeSMR);
        if (_isTargetPersistentAsset)
        {
            _originalSharedMesh = _activeSMR.sharedMesh;
            _topology = null;
            _localDeltas = null;
            _loadedSourceNormalDeltas = null;
            _loadedSourceTangentDeltas = null;
            _selectedClusters.Clear();
            SyncSelectionToStorage();
            _existingBlendShapeNames = Array.Empty<string>();
            _isMeshReadable = _originalSharedMesh.isReadable;
            _editModeActive = false;
            SetUnsavedEdits(false);
            SetStatus("Project 上の Prefab アセットは直接編集できません。シーンに配置するか Prefab モードで開いてから編集してください。", MessageType.Error);
            return;
        }

        Mesh mesh = _activeSMR.sharedMesh;
        _originalSharedMesh = mesh;
        _isMeshReadable = mesh.isReadable;

        if (!_isMeshReadable)
        {
            _topology = null;
            _localDeltas = null;
            _loadedSourceNormalDeltas = null;
            _loadedSourceTangentDeltas = null;
            _selectedClusters.Clear();
            SyncSelectionToStorage();
            _existingBlendShapeNames = Array.Empty<string>();
            _editModeActive = false;
            SetUnsavedEdits(false);
            SetStatus($"「{mesh.name}」の Read/Write Enabled が OFF です。FBX / Mesh の Import Settings で Read/Write を有効にしてください。", MessageType.Error);
            return;
        }

        int vc = mesh.vertexCount;
        if (vc == 0)
        {
            _topology = null;
            _localDeltas = null;
            _loadedSourceNormalDeltas = null;
            _loadedSourceTangentDeltas = null;
            _selectedClusters.Clear();
            SyncSelectionToStorage();
            _existingBlendShapeNames = Array.Empty<string>();
            _editModeActive = false;
            SetUnsavedEdits(false);
            SetStatus($"「{mesh.name}」に頂点が存在しません。", MessageType.Warning);
            return;
        }

        // 元メッシュ属性をキャッシュ
        _cachedBaseVertices = mesh.vertices;
        _cachedBaseNormals = mesh.normals;
        _cachedBaseTangents = mesh.tangents;
        _previewVertsBuffer = new Vector3[vc];

        // トポロジー解析
        _xMirrorThreshold = Mathf.Max(1e-5f, _xMirrorThreshold);
        _topology = new BSEditTopology(mesh);
        _topology.BuildTopology(_weldCoincidentVertices, _xMirrorThreshold);

        // スキニング解析
        _skinning = new BSEditSkinning(_activeSMR, mesh, _topology);
        _skinning.UpdateWorldPositions();

        // 既存 BlendShape 一覧
        int bsCount = mesh.blendShapeCount;
        _existingBlendShapeNames = new string[bsCount];
        for (int i = 0; i < bsCount; i++)
            _existingBlendShapeNames[i] = mesh.GetBlendShapeName(i);

        if (_sourceBlendShapeIndex < 0 || _sourceBlendShapeIndex >= bsCount)
            _sourceBlendShapeIndex = bsCount > 0 ? 0 : -1;

        if (!preserveDeltas || _localDeltas == null || _localDeltas.Length != vc)
        {
            _localDeltas = new Vector3[vc];
            _loadedSourceNormalDeltas = null;
            _loadedSourceTangentDeltas = null;
            _selectedClusters.Clear();
            SyncSelectionToStorage();

            // 既存シェイプ修正モードならデルタを読み込む
            if (_baseShapeMode == BaseShapeMode.ModifyExistingShape && _sourceBlendShapeIndex >= 0 && _sourceBlendShapeIndex < bsCount)
            {
                LoadExistingShapeDeltas(_sourceBlendShapeIndex);
            }
            SetUnsavedEdits(false);
        }
        else
        {
            SyncSelectionFromStorage();
            if (_baseShapeMode == BaseShapeMode.ModifyExistingShape && _sourceBlendShapeIndex >= 0 && _sourceBlendShapeIndex < bsCount)
            {
                CacheSourceNormalTangentDeltas(_sourceBlendShapeIndex);
            }
        }

        if (_editModeActive)
        {
            SuppressSourceShapeWeightIfNeeded();
            HideUnityTools();
            ApplyPreviewMesh();
        }

        SetStatus($"「{_activeSMR.gameObject.name}」を読み込みました（頂点数: {vc:N0} / 三角面数: {_topology.Triangles.Length:N0} / クラスタ数: {_topology.ClusterCount:N0}）。", MessageType.Info);
    }

    private void CacheSourceNormalTangentDeltas(int shapeIndex)
    {
        _loadedSourceNormalDeltas = null;
        _loadedSourceTangentDeltas = null;
        if (_originalSharedMesh == null) return;
        Mesh m = _originalSharedMesh;
        if (shapeIndex < 0 || shapeIndex >= m.blendShapeCount) return;
        int frameCount = m.GetBlendShapeFrameCount(shapeIndex);
        if (frameCount == 0) return;

        int vc = m.vertexCount;
        var dV = new Vector3[vc];
        var dN = new Vector3[vc];
        var dT = new Vector3[vc];
        m.GetBlendShapeFrameVertices(shapeIndex, frameCount - 1, dV, dN, dT);
        _loadedSourceNormalDeltas = dN;
        _loadedSourceTangentDeltas = dT;
    }

    private void LoadExistingShapeDeltas(int shapeIndex)
    {
        if (_activeSMR == null || _originalSharedMesh == null || _localDeltas == null) return;
        Mesh m = _originalSharedMesh;
        if (shapeIndex < 0 || shapeIndex >= m.blendShapeCount) return;

        int vc = m.vertexCount;
        int frameCount = m.GetBlendShapeFrameCount(shapeIndex);
        if (frameCount == 0) return;

        // 以前退避していた別シェイプのウェイトがあれば戻す
        RestoreSuppressedSourceShapeWeight();

        // 最終フレーム（100% デルタ）を読み込む
        var dV = new Vector3[vc];
        var dN = new Vector3[vc];
        var dT = new Vector3[vc];
        m.GetBlendShapeFrameVertices(shapeIndex, frameCount - 1, dV, dN, dT);

        Array.Copy(dV, _localDeltas, vc);
        _loadedSourceNormalDeltas = dN;
        _loadedSourceTangentDeltas = dT;

        // 読み込んだシェイプ名をデフォルト名に反映
        _newShapeName = m.GetBlendShapeName(shapeIndex) + "_Modified";

        // 編集中のみ二重変形防止のため元シェイプのウェイトを 0 に退避
        if (_editModeActive)
        {
            SuppressSourceShapeWeightIfNeeded();
        }
    }

    private void SuppressSourceShapeWeightIfNeeded()
    {
        RestoreSuppressedSourceShapeWeight();
        if (_activeSMR == null || _originalSharedMesh == null) return;
        if (_baseShapeMode != BaseShapeMode.ModifyExistingShape) return;
        if (_sourceBlendShapeIndex < 0 || _sourceBlendShapeIndex >= _originalSharedMesh.blendShapeCount) return;

        _suppressedSourceShapeIndex = _sourceBlendShapeIndex;
        _savedSourceShapeWeight = _activeSMR.GetBlendShapeWeight(_suppressedSourceShapeIndex);
        _activeSMR.SetBlendShapeWeight(_suppressedSourceShapeIndex, 0f);
    }

    private void RestoreSuppressedSourceShapeWeight()
    {
        SkinnedMeshRenderer targetSmr = _previewTargetSMR != null ? _previewTargetSMR : _activeSMR;
        if (_suppressedSourceShapeIndex >= 0 && _savedSourceShapeWeight >= 0f && targetSmr != null && targetSmr.sharedMesh != null)
        {
            if (_suppressedSourceShapeIndex < targetSmr.sharedMesh.blendShapeCount)
            {
                targetSmr.SetBlendShapeWeight(_suppressedSourceShapeIndex, _savedSourceShapeWeight);
            }
        }
        _suppressedSourceShapeIndex = -1;
        _savedSourceShapeWeight = -1f;
    }

    private void RebuildTopologyPreservingSelection()
    {
        if (_topology == null) return;

        var selectedVerts = new HashSet<int>();
        foreach (int c in _selectedClusters)
        {
            if (c >= 0 && c < _topology.ClusterCount)
            {
                int[] verts = _topology.Clusters[c];
                for (int i = 0; i < verts.Length; i++)
                    selectedVerts.Add(verts[i]);
            }
        }

        _xMirrorThreshold = Mathf.Max(1e-5f, _xMirrorThreshold);
        _topology.BuildTopology(_weldCoincidentVertices, _xMirrorThreshold);

        _selectedClusters.Clear();
        foreach (int v in selectedVerts)
        {
            if (v >= 0 && v < _topology.VertexToCluster.Length)
                _selectedClusters.Add(_topology.VertexToCluster[v]);
        }
        SyncSelectionToStorage();

        _hoveredClusterId = -1;
        _hoveredTriangleId = -1;
        _hasHoveredHitPoint = false;

        SceneView.RepaintAll();
        Repaint();
    }

    // ─────────────────────────────────────────────────────────
    //  プレビューシステム（TempMesh リアルタイム生成 & インプレース更新）
    // ─────────────────────────────────────────────────────────

    private void StartEditMode()
    {
        if (_activeSMR == null || _activeSMR.sharedMesh == null || !_isMeshReadable || _isTargetPersistentAsset || IsPersistentOrNonSceneSMR(_activeSMR) || _topology == null) return;
        _editModeActive = true;
        SuppressSourceShapeWeightIfNeeded();
        HideUnityTools();
        ApplyPreviewMesh();
        SceneView.RepaintAll();
        Repaint();
    }

    private void ExitEditMode()
    {
        CancelActiveInteractions();
        _editModeActive = false;
        StopPreviewAndRestore();
        SceneView.RepaintAll();
        Repaint();
    }

    private void ApplyPreviewMesh()
    {
        if (!_editModeActive || _activeSMR == null || _originalSharedMesh == null || _localDeltas == null || !_isMeshReadable || _isTargetPersistentAsset) return;

        int vc = _originalSharedMesh.vertexCount;
        if (_cachedBaseVertices == null || _cachedBaseVertices.Length != vc)
            _cachedBaseVertices = _originalSharedMesh.vertices;
        if (_previewVertsBuffer == null || _previewVertsBuffer.Length != vc)
            _previewVertsBuffer = new Vector3[vc];

        float weight01 = _previewWeight / 100f;
        for (int i = 0; i < vc; i++)
        {
            Vector3 d = _localDeltas[i];
            if (float.IsNaN(d.x) || float.IsNaN(d.y) || float.IsNaN(d.z) ||
                float.IsInfinity(d.x) || float.IsInfinity(d.y) || float.IsInfinity(d.z))
            {
                d = Vector3.zero;
                _localDeltas[i] = Vector3.zero;
            }
            _previewVertsBuffer[i] = _cachedBaseVertices[i] + d * weight01;
        }

        // 初回のみプレビュー用 Mesh を構築（既存 BlendShape コピーは1回だけ行い、以降のドラッグは頂点バッファをインプレース更新）
        if (_tempPreviewMesh == null || _previewTargetSMR != _activeSMR)
        {
            if (_previewTargetSMR != null && _previewTargetSMR != _activeSMR)
            {
                StopPreviewAndRestore();
            }

            Mesh newTemp = CreatePreviewMeshInstance(_originalSharedMesh, _previewVertsBuffer, _recalculateNormals);
            newTemp.hideFlags = HideFlags.HideAndDontSave;

            _previewTargetSMR = _activeSMR;
            _activeSMR.sharedMesh = newTemp;

            if (_tempPreviewMesh != null)
            {
                DestroyImmediate(_tempPreviewMesh);
            }
            _tempPreviewMesh = newTemp;
            _previewApplied = true;
        }
        else
        {
            _tempPreviewMesh.vertices = _previewVertsBuffer;
            if (_recalculateNormals)
            {
                _tempPreviewMesh.RecalculateNormals();
            }
            else if (_cachedBaseNormals != null && _cachedBaseNormals.Length == vc)
            {
                _tempPreviewMesh.normals = _cachedBaseNormals;
                if (_cachedBaseTangents != null && _cachedBaseTangents.Length == vc)
                    _tempPreviewMesh.tangents = _cachedBaseTangents;
            }
            _tempPreviewMesh.RecalculateBounds();

            if (_activeSMR.sharedMesh != _tempPreviewMesh)
            {
                _activeSMR.sharedMesh = _tempPreviewMesh;
            }
            _previewApplied = true;
        }

        // スキニングワールド座標を更新
        if (_skinning != null)
        {
            _skinning.UpdateWorldPositions();
        }

        SceneView.RepaintAll();
    }

    private void StopPreviewAndRestore()
    {
        RestoreUnityTools();

        SkinnedMeshRenderer targetSmr = _previewTargetSMR != null ? _previewTargetSMR : _activeSMR;
        if (_previewApplied && targetSmr != null && _originalSharedMesh != null)
        {
            if (targetSmr.sharedMesh == _tempPreviewMesh || targetSmr.sharedMesh == null)
            {
                targetSmr.sharedMesh = _originalSharedMesh;
            }
        }
        _previewApplied = false;

        RestoreSuppressedSourceShapeWeight();
        _previewTargetSMR = null;

        if (_tempPreviewMesh != null)
        {
            DestroyImmediate(_tempPreviewMesh);
            _tempPreviewMesh = null;
        }

        if (_skinning != null && _activeSMR != null && _activeSMR.sharedMesh != null)
        {
            _skinning.UpdateWorldPositions();
        }
    }

    private static void CopyMeshBaseAttributes(Mesh srcMesh, Mesh dstMesh, Vector3[] customVertices = null)
    {
        int vc = srcMesh.vertexCount;
        dstMesh.vertices = customVertices ?? srcMesh.vertices;

        var srcNormals = srcMesh.normals;
        if (srcNormals != null && srcNormals.Length == vc)
            dstMesh.normals = srcNormals;

        var srcTangents = srcMesh.tangents;
        if (srcTangents != null && srcTangents.Length == vc)
            dstMesh.tangents = srcTangents;

        if (srcMesh.HasVertexAttribute(VertexAttribute.Color))
        {
            if (srcMesh.GetVertexAttributeFormat(VertexAttribute.Color) == VertexAttributeFormat.Float32)
            {
                var cols = srcMesh.colors;
                if (cols != null && cols.Length == vc) dstMesh.colors = cols;
            }
            else
            {
                var cols32 = srcMesh.colors32;
                if (cols32 != null && cols32.Length == vc) dstMesh.colors32 = cols32;
            }
        }

        var bindposes = srcMesh.bindposes;
        if (bindposes != null && bindposes.Length > 0)
            dstMesh.bindposes = bindposes;

        // 全8チャンネルUV（2D/3D/4D 次元保持）のコピー
        for (int ch = 0; ch < 8; ch++)
        {
            var attr = (VertexAttribute)((int)VertexAttribute.TexCoord0 + ch);
            if (!srcMesh.HasVertexAttribute(attr)) continue;

            int dim = srcMesh.GetVertexAttributeDimension(attr);
            if (dim == 2)
            {
                var uv2 = new List<Vector2>();
                srcMesh.GetUVs(ch, uv2);
                if (uv2.Count == vc) dstMesh.SetUVs(ch, uv2);
            }
            else if (dim == 3)
            {
                var uv3 = new List<Vector3>();
                srcMesh.GetUVs(ch, uv3);
                if (uv3.Count == vc) dstMesh.SetUVs(ch, uv3);
            }
            else if (dim == 4)
            {
                var uv4 = new List<Vector4>();
                srcMesh.GetUVs(ch, uv4);
                if (uv4.Count == vc) dstMesh.SetUVs(ch, uv4);
            }
        }

        // 可変長 BoneWeights（5ボーン以上対応）または Legacy BoneWeight
        var bonesPerVert = srcMesh.GetBonesPerVertex();
        var allWeights = srcMesh.GetAllBoneWeights();
        if (bonesPerVert.IsCreated && allWeights.IsCreated && bonesPerVert.Length == vc && allWeights.Length > 0)
        {
            dstMesh.SetBoneWeights(bonesPerVert, allWeights);
        }
        else
        {
            var legacyBw = srcMesh.boneWeights;
            if (legacyBw != null && legacyBw.Length == vc)
            {
                dstMesh.boneWeights = legacyBw;
            }
        }

        // サブメッシュインデックス（非三角面トポロジーも保持）
        dstMesh.subMeshCount = srcMesh.subMeshCount;
        for (int s = 0; s < srcMesh.subMeshCount; s++)
        {
            MeshTopology topo = srcMesh.GetTopology(s);
            if (topo == MeshTopology.Triangles)
                dstMesh.SetTriangles(srcMesh.GetTriangles(s), s);
            else
                dstMesh.SetIndices(srcMesh.GetIndices(s), topo, s);
        }
    }

    private static Mesh CreatePreviewMeshInstance(Mesh srcMesh, Vector3[] previewVerts, bool recalcNormals)
    {
        int vc = srcMesh.vertexCount;
        var tmp = new Mesh
        {
            name = srcMesh.name + "_BSEditPreview",
            indexFormat = vc >= 65536 ? IndexFormat.UInt32 : srcMesh.indexFormat
        };

        CopyMeshBaseAttributes(srcMesh, tmp, previewVerts);

        if (recalcNormals)
        {
            tmp.RecalculateNormals();
            tmp.RecalculateTangents();
        }

        // 既存 BlendShape をすべてコピー
        var fV = new Vector3[vc];
        var fN = new Vector3[vc];
        var fTan = new Vector3[vc];
        for (int bi = 0; bi < srcMesh.blendShapeCount; bi++)
        {
            string shapeName = srcMesh.GetBlendShapeName(bi);
            int frameCount = srcMesh.GetBlendShapeFrameCount(bi);
            for (int fi = 0; fi < frameCount; fi++)
            {
                float fw = srcMesh.GetBlendShapeFrameWeight(bi, fi);
                srcMesh.GetBlendShapeFrameVertices(bi, fi, fV, fN, fTan);
                tmp.AddBlendShapeFrame(shapeName, fw, fV, fN, fTan);
            }
        }

        tmp.RecalculateBounds();
        return tmp;
    }

    private static Vector3[] ComputeRecalculatedNormalsForVertices(Mesh srcMesh, Vector3[] verts)
    {
        int vc = srcMesh.vertexCount;
        var temp = new Mesh
        {
            hideFlags = HideFlags.HideAndDontSave,
            indexFormat = vc >= 65536 ? IndexFormat.UInt32 : srcMesh.indexFormat
        };
        try
        {
            temp.vertices = verts;
            temp.subMeshCount = srcMesh.subMeshCount;
            for (int s = 0; s < srcMesh.subMeshCount; s++)
            {
                if (srcMesh.GetTopology(s) == MeshTopology.Triangles)
                    temp.SetTriangles(srcMesh.GetTriangles(s), s);
            }
            temp.RecalculateNormals();
            return temp.normals;
        }
        finally
        {
            DestroyImmediate(temp);
        }
    }

    // ─────────────────────────────────────────────────────────
    //  GUI 描画（Inspector / Window）
    // ─────────────────────────────────────────────────────────

    private void OnGUI()
    {
        // 外部で対象 SMR が破棄された場合にプレビュー・ツール状態を安全に後片付け
        if (_activeSMR == null && (_previewApplied || _didHideUnityTools || _editModeActive))
        {
            _editModeActive = false;
            StopPreviewAndRestore();
            SetUnsavedEdits(false);
        }

        _scrollMain = EditorGUILayout.BeginScrollView(_scrollMain);

        DrawHeader();
        EditorGUILayout.Space(4f);

        // 編集中 / 未保存バナー
        if (_editModeActive || (_hasUnsavedEdits && HasAnyDeltas()))
        {
            DrawStatusBanner();
            EditorGUILayout.Space(4f);
        }

        DrawTargetAndBaseSection();
        EditorGUILayout.Space(6f);

        bool canEdit = _activeSMR != null && _activeSMR.sharedMesh != null && _isMeshReadable && !_isTargetPersistentAsset && _topology != null;
        using (new EditorGUI.DisabledScope(!canEdit))
        {
            DrawEditModeControlsSection();
            EditorGUILayout.Space(6f);

            DrawProportionalAndMirrorSection();
            EditorGUILayout.Space(6f);

            DrawQuickDeformSection();
            EditorGUILayout.Space(6f);

            DrawSaveSection();
        }

        EditorGUILayout.EndScrollView();

        if (!string.IsNullOrEmpty(_statusMessage))
        {
            EditorGUILayout.Space(2f);
            EditorGUILayout.HelpBox(_statusMessage, _statusType);
            EditorGUILayout.Space(2f);
        }
    }

    private void DrawHeader()
    {
        EditorGUILayout.LabelField("Blendshape Mesh Editor", HeaderTitleStyle);
        EditorGUILayout.LabelField("Cocoa's Toolbox — SceneView 上でメッシュを変形して Blendshape として新規 .mesh 保存", SubHeaderStyle);
        var lineRect = GUILayoutUtility.GetRect(0f, 1f, GUILayout.ExpandWidth(true));
        EditorGUI.DrawRect(lineRect, EditorStyles.label.normal.textColor * 0.3f);
    }

    private void DrawStatusBanner()
    {
        bool unsaved = _hasUnsavedEdits && HasAnyDeltas();
        if (_editModeActive && unsaved)
        {
            EditorGUILayout.HelpBox("SceneView 編集中（未保存の変形あり）— 完了したら下の「.mesh 保存」を実行してください。", MessageType.Warning);
        }
        else if (_editModeActive)
        {
            EditorGUILayout.HelpBox("SceneView 編集モードが有効です（Unity 標準ギズモは一時非表示）。", MessageType.Info);
        }
        else if (unsaved)
        {
            EditorGUILayout.HelpBox("未保存の変形デルタがメモリ上に保持されています。編集モードを再開するか、そのまま .mesh 保存できます。", MessageType.Warning);
        }
    }

    private void DrawTargetAndBaseSection()
    {
        _foldTarget = EditorGUILayout.Foldout(_foldTarget, "① 対象メッシュ ＆ ベースシェイプ設定", true, EditorStyles.foldoutHeader);
        if (!_foldTarget) return;

        using (new EditorGUILayout.VerticalScope("box"))
        {
            // 対象オブジェクト
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                var nextGo = (GameObject)EditorGUILayout.ObjectField("対象 GameObject", _targetRootOrGo, typeof(GameObject), true);
                if (EditorGUI.EndChangeCheck())
                {
                    SetTarget(nextGo);
                }

                using (new EditorGUI.DisabledScope(Selection.activeGameObject == null))
                {
                    if (GUILayout.Button("選択中をセット", EditorStyles.miniButton, GUILayout.Width(92f)))
                    {
                        SetTarget(Selection.activeGameObject);
                    }
                }
            }

            // SMR ドロップダウン
            if (_candidateSMRs.Count > 1)
            {
                int currentIdx = Mathf.Max(0, _candidateSMRs.IndexOf(_activeSMR));
                EditorGUI.BeginChangeCheck();
                int nextIdx = EditorGUILayout.Popup("対象 SkinnedMesh", currentIdx, _candidateSMRNames);
                if (EditorGUI.EndChangeCheck() && nextIdx >= 0 && nextIdx < _candidateSMRs.Count)
                {
                    var nextSmr = _candidateSMRs[nextIdx];
                    if (nextSmr != _activeSMR && ConfirmDiscardUnsavedEdits("対象 SkinnedMesh を変更"))
                    {
                        CancelActiveInteractions();
                        _editModeActive = false;
                        StopPreviewAndRestore();
                        _activeSMR = nextSmr;
                        SetUnsavedEdits(false);
                        RebuildContext(preserveDeltas: false);
                    }
                }
            }
            else if (_activeSMR != null)
            {
                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUILayout.ObjectField("対象 Renderer", _activeSMR, typeof(SkinnedMeshRenderer), true);
                }
            }

            if (_activeSMR != null && _isTargetPersistentAsset)
            {
                EditorGUILayout.HelpBox("Project 上の Prefab アセットは直接編集できません。シーン上に配置するか、Prefab モードで開いた対象を指定してください。", MessageType.Error);
            }
            else if (_activeSMR != null && !_isMeshReadable)
            {
                EditorGUILayout.HelpBox("対象メッシュの Read/Write Enabled が OFF のため編集できません。インポート設定で Read/Write を ON にしてください。", MessageType.Error);
            }

            EditorGUILayout.Space(4f);

            // ベースシェイプモード
            EditorGUI.BeginChangeCheck();
            var nextBaseMode = (BaseShapeMode)EditorGUILayout.EnumPopup("変形ベース", _baseShapeMode);
            if (EditorGUI.EndChangeCheck() && nextBaseMode != _baseShapeMode)
            {
                if (ConfirmDiscardUnsavedEdits("変形ベースを切り替え"))
                {
                    _baseShapeMode = nextBaseMode;
                    if (_baseShapeMode == BaseShapeMode.ModifyExistingShape && _sourceBlendShapeIndex >= 0)
                    {
                        LoadExistingShapeDeltas(_sourceBlendShapeIndex);
                        SetUnsavedEdits(false);
                    }
                    else
                    {
                        RestoreSuppressedSourceShapeWeight();
                        _loadedSourceNormalDeltas = null;
                        _loadedSourceTangentDeltas = null;
                        ResetAllDeltas(recordUndo: false);
                    }
                    if (_editModeActive) ApplyPreviewMesh();
                }
            }

            if (_baseShapeMode == BaseShapeMode.ModifyExistingShape)
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    if (_existingBlendShapeNames.Length > 0)
                    {
                        EditorGUI.BeginChangeCheck();
                        int nextShapeIdx = EditorGUILayout.Popup("読み込む BlendShape", _sourceBlendShapeIndex, _existingBlendShapeNames);
                        if (EditorGUI.EndChangeCheck() && nextShapeIdx != _sourceBlendShapeIndex)
                        {
                            if (ConfirmDiscardUnsavedEdits("読み込む BlendShape を変更"))
                            {
                                _sourceBlendShapeIndex = nextShapeIdx;
                                LoadExistingShapeDeltas(_sourceBlendShapeIndex);
                                SetUnsavedEdits(false);
                                if (_editModeActive) ApplyPreviewMesh();
                            }
                        }
                    }
                    else
                    {
                        EditorGUILayout.HelpBox("メッシュに既存の BlendShape が存在しません。", MessageType.Warning);
                    }
                }
            }

            _newShapeName = EditorGUILayout.TextField("新規 BlendShape 名", _newShapeName);

            EditorGUI.BeginChangeCheck();
            _recalculateNormals = EditorGUILayout.Toggle(new GUIContent("法線デルタを再計算", "ON: 変形した領域の法線・接線デルタを元法線を保ったまま自動計算します。OFF: トゥーンシェーダー等の元法線を維持します。"), _recalculateNormals);
            if (EditorGUI.EndChangeCheck() && _editModeActive)
            {
                ApplyPreviewMesh();
            }
        }
    }

    private void DrawEditModeControlsSection()
    {
        _foldTools = EditorGUILayout.Foldout(_foldTools, "② Blender Edit Mode 風 操作 ＆ ツール設定", true, EditorStyles.foldoutHeader);
        if (!_foldTools) return;

        using (new EditorGUILayout.VerticalScope("box"))
        {
            // 編集モード ON/OFF 大ボタン
            Color prevBg = GUI.backgroundColor;
            if (_editModeActive) GUI.backgroundColor = new Color(0.35f, 0.85f, 1f, 1f);

            string btnLabel = _editModeActive
                ? "🛠️ SceneView 編集モード：編集中（クリックで終了・プレビュー解除）"
                : "🛠️ SceneView 編集モードを開始する（クリックで ON）";

            if (GUILayout.Button(btnLabel, ActionBtnStyle))
            {
                if (_editModeActive) ExitEditMode();
                else StartEditMode();
            }
            GUI.backgroundColor = prevBg;

            EditorGUILayout.Space(4f);

            // 選択単位（頂点 / 辺 / 面 / アイランド）
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel("選択単位");
                if (GUILayout.Toggle(_elementMode == SelectElementMode.Vertex, "頂点 (1)", _elementMode == SelectElementMode.Vertex ? ModeBtnActiveStyle : ModeBtnIdleStyle))
                    _elementMode = SelectElementMode.Vertex;
                if (GUILayout.Toggle(_elementMode == SelectElementMode.Edge, "辺 (2)", _elementMode == SelectElementMode.Edge ? ModeBtnActiveStyle : ModeBtnIdleStyle))
                    _elementMode = SelectElementMode.Edge;
                if (GUILayout.Toggle(_elementMode == SelectElementMode.Face, "面 (3)", _elementMode == SelectElementMode.Face ? ModeBtnActiveStyle : ModeBtnIdleStyle))
                    _elementMode = SelectElementMode.Face;
                if (GUILayout.Toggle(_elementMode == SelectElementMode.Island, "島 (L)", _elementMode == SelectElementMode.Island ? ModeBtnActiveStyle : ModeBtnIdleStyle))
                    _elementMode = SelectElementMode.Island;
            }

            // 変形ツール
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel("変形ツール");
                if (GUILayout.Toggle(_transformTool == TransformTool.GizmoMove, "移動 (G)", _transformTool == TransformTool.GizmoMove ? ModeBtnActiveStyle : ModeBtnIdleStyle))
                    _transformTool = TransformTool.GizmoMove;
                if (GUILayout.Toggle(_transformTool == TransformTool.GizmoRotate, "回転 (R)", _transformTool == TransformTool.GizmoRotate ? ModeBtnActiveStyle : ModeBtnIdleStyle))
                    _transformTool = TransformTool.GizmoRotate;
                if (GUILayout.Toggle(_transformTool == TransformTool.GizmoScale, "拡縮 (S)", _transformTool == TransformTool.GizmoScale ? ModeBtnActiveStyle : ModeBtnIdleStyle))
                    _transformTool = TransformTool.GizmoScale;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel("ブラシ変形");
                if (GUILayout.Toggle(_transformTool == TransformTool.GrabBrush, "グラブ", _transformTool == TransformTool.GrabBrush ? ModeBtnActiveStyle : ModeBtnIdleStyle))
                    _transformTool = TransformTool.GrabBrush;
                if (GUILayout.Toggle(_transformTool == TransformTool.PushPullBrush, "法線押出", _transformTool == TransformTool.PushPullBrush ? ModeBtnActiveStyle : ModeBtnIdleStyle))
                    _transformTool = TransformTool.PushPullBrush;
                if (GUILayout.Toggle(_transformTool == TransformTool.SmoothBrush, "スムーズ", _transformTool == TransformTool.SmoothBrush ? ModeBtnActiveStyle : ModeBtnIdleStyle))
                    _transformTool = TransformTool.SmoothBrush;
            }

            if (IsBrushTool(_transformTool))
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    _brushRadius = EditorGUILayout.Slider("ブラシ半径 (m) [ [ / ] ]", _brushRadius, 0.005f, 0.5f);
                    _brushStrength = EditorGUILayout.Slider("ブラシ強度", _brushStrength, 0.05f, 1.0f);
                    if (_transformTool == TransformTool.PushPullBrush)
                    {
                        EditorGUILayout.LabelField("ヒント: 左ドラッグで押し出し / Ctrl+左ドラッグでへこませ", EditorStyles.miniLabel);
                    }
                }
            }

            // ギズモ座標軸
            if (IsGizmoTool(_transformTool))
            {
                _pivotSpace = (PivotSpace)EditorGUILayout.EnumPopup("ギズモ座標系", _pivotSpace);
            }

            // 選択ツール & オプション
            _selectionTool = (SelectionTool)EditorGUILayout.Popup("選択手法", (int)_selectionTool, new[] { "クリック / 矩形Box選択 (B)", "サークルブラシ選択 (C)" });
            if (_selectionTool == SelectionTool.CircleBrush)
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    _circleSelectRadiusPx = EditorGUILayout.Slider("サークル半径 (px)", _circleSelectRadiusPx, 8f, 150f);
                }
            }

            _xRaySelect = EditorGUILayout.Toggle(new GUIContent("透過選択 (Alt+Z)", "ON: 裏側の隠れた頂点も一緒に貫通選択します。OFF: 表に見えている頂点のみ選択。"), _xRaySelect);

            EditorGUI.BeginChangeCheck();
            _weldCoincidentVertices = EditorGUILayout.Toggle(new GUIContent("同座標頂点を結合 (シーム裂け防止)", "ON: UVシームや法線スプリットで複数に分かれた同一3D座標頂点をまとめて選択・移動します（推奨）。"), _weldCoincidentVertices);
            if (EditorGUI.EndChangeCheck() && _topology != null)
            {
                RebuildTopologyPreservingSelection();
            }

            EditorGUILayout.Space(2f);

            // 選択ショートカットボタン
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("全選択 (A)", EditorStyles.miniButtonLeft)) SelectAll();
                if (GUILayout.Button("全解除", EditorStyles.miniButtonMid)) ClearSelection();
                if (GUILayout.Button("選択反転", EditorStyles.miniButtonMid)) InvertSelection();
                if (GUILayout.Button("選択拡大 (+)", EditorStyles.miniButtonMid)) GrowSelection();
                if (GUILayout.Button("選択縮小 (-)", EditorStyles.miniButtonRight)) ShrinkSelection();
            }

            if (_topology != null && _originalSharedMesh != null)
            {
                int totalVerts = _originalSharedMesh.vertexCount;
                int selVerts = CountSelectedVertices();
                float pct = totalVerts > 0 ? selVerts * 100f / totalVerts : 0f;
                EditorGUILayout.LabelField($"選択中: {_selectedClusters.Count:N0} クラスタ / 頂点 {selVerts:N0} of {totalVerts:N0} ({pct:0.0}%)", EditorStyles.miniBoldLabel);
            }
        }
    }

    private void DrawProportionalAndMirrorSection()
    {
        _foldProportional = EditorGUILayout.Foldout(_foldProportional, "③ プロポーショナル編集 (O) ＆ X軸ミラー (X)", true, EditorStyles.foldoutHeader);
        if (!_foldProportional) return;

        using (new EditorGUILayout.VerticalScope("box"))
        {
            // プロポーショナル編集
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                _proportionalEditing = EditorGUILayout.ToggleLeft("プロポーショナル編集を有効化 (O)", _proportionalEditing, EditorStyles.boldLabel);
                if (EditorGUI.EndChangeCheck()) SceneView.RepaintAll();
            }

            if (_proportionalEditing)
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    EditorGUI.BeginChangeCheck();
                    _proportionalRadius = EditorGUILayout.Slider("影響半径 (m) [ [ / ] ]", _proportionalRadius, 0.005f, 0.5f);
                    if (EditorGUI.EndChangeCheck()) SceneView.RepaintAll();
                    _falloffType = (FalloffType)EditorGUILayout.EnumPopup("減衰カーブ", _falloffType);
                    _proportionalConnectedOnly = EditorGUILayout.Toggle(new GUIContent("接続トポロジーのみ (Connected)", "ON: 空間距離ではなくメッシュのエッジ接続に沿って減衰を計算します（離れた唇や髪の巻き込みを防止）。"), _proportionalConnectedOnly);
                }
            }

            EditorGUILayout.Space(4f);

            // X軸ミラー
            EditorGUI.BeginChangeCheck();
            _xMirror = EditorGUILayout.ToggleLeft("X軸ミラー対称編集 (X-Mirror)", _xMirror, EditorStyles.boldLabel);
            if (EditorGUI.EndChangeCheck()) SceneView.RepaintAll();
            if (_xMirror)
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    EditorGUI.BeginChangeCheck();
                    float nextThreshold = EditorGUILayout.FloatField("対称判定の許容誤差 (m)", _xMirrorThreshold);
                    if (EditorGUI.EndChangeCheck())
                    {
                        _xMirrorThreshold = Mathf.Max(1e-5f, nextThreshold);
                        if (_topology != null)
                        {
                            RebuildTopologyPreservingSelection();
                        }
                    }
                    if (_topology != null)
                    {
                        EditorGUILayout.LabelField($"対称ペア検出数: {_topology.ClusterMirrorMap.Count:N0} / {_topology.ClusterCount:N0} クラスタ", EditorStyles.miniLabel);
                    }
                }
            }
        }
    }

    private void DrawQuickDeformSection()
    {
        _foldQuickDeform = EditorGUILayout.Foldout(_foldQuickDeform, "④ クイック変形 ＆ 変形リセット", true, EditorStyles.foldoutHeader);
        if (!_foldQuickDeform) return;

        using (new EditorGUILayout.VerticalScope("box"))
        {
            // 法線方向押し出し/収縮
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("選択頂点を法線へ膨張 (+0.5cm)", EditorStyles.miniButtonLeft))
                {
                    PushSelectedAlongNormals(0.005f);
                }
                if (GUILayout.Button("選択頂点を法線へ収縮 (-0.5cm)", EditorStyles.miniButtonRight))
                {
                    PushSelectedAlongNormals(-0.005f);
                }
            }

            // スムーズ
            if (GUILayout.Button("選択頂点の変形をスムーズ化（均し）", EditorStyles.miniButton))
            {
                SmoothSelectedDeltas(0.35f);
            }

            EditorGUILayout.Space(2f);

            // リセット
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("選択頂点の変形をリセット", EditorStyles.miniButtonLeft))
                {
                    ResetSelectedDeltas();
                }
                if (GUILayout.Button("全変形を初期化（リセット）", EditorStyles.miniButtonRight))
                {
                    if (EditorUtility.DisplayDialog("変形リセット", "編集中のすべての変形デルタをゼロにリセットしますか？", "リセット", "キャンセル"))
                    {
                        ResetAllDeltas(recordUndo: true);
                    }
                }
            }
        }
    }

    private void DrawSaveSection()
    {
        _foldSave = EditorGUILayout.Foldout(_foldSave, "⑤ プレビューウェイト確認 ＆ .mesh 保存", true, EditorStyles.foldoutHeader);
        if (!_foldSave) return;

        using (new EditorGUILayout.VerticalScope("box"))
        {
            // プレビューウェイト
            EditorGUI.BeginChangeCheck();
            using (new EditorGUILayout.HorizontalScope())
            {
                _previewWeight = EditorGUILayout.Slider("プレビュー Weight (%)", _previewWeight, 0f, 100f);
                if (_previewWeight < 99.9f && GUILayout.Button("100%", EditorStyles.miniButton, GUILayout.Width(42f)))
                {
                    _previewWeight = 100f;
                }
            }
            _livePreview = EditorGUILayout.ToggleLeft("変形中のリアルタイムメッシュ更新 (Live Preview)", _livePreview);
            if (EditorGUI.EndChangeCheck() && _editModeActive)
            {
                ApplyPreviewMesh();
            }

            if (_editModeActive && _previewWeight < 99.9f)
            {
                EditorGUILayout.HelpBox($"プレビュー Weight が {_previewWeight:0}% です。編集中の実際の変形量を確認するには 100% を推奨します。", MessageType.Warning);
            }

            EditorGUILayout.Space(4f);

            // 保存先
            _applyMode = (ApplyMode)EditorGUILayout.Popup("保存後の適用方法", (int)_applyMode, new[]
            {
                "その場で差し替え（SMR.sharedMesh を新規 .mesh に変更・Undo対応）",
                "複製して生成（元のオブジェクトを非表示にして複製側に適用・非破壊）",
                ".mesh アセットの保存のみ"
            });

            _autoSetWeightAfterSave = EditorGUILayout.Toggle("保存後に新規シェイプ Weight を 100 にセット", _autoSetWeightAfterSave);

            using (new EditorGUILayout.HorizontalScope())
            {
                string disp = string.IsNullOrEmpty(_saveFolderPath) ? $"（自動: {ResolveSaveFolder()}）" : _saveFolderPath;
                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUILayout.TextField("保存フォルダ", disp);
                }
                if (GUILayout.Button("…", GUILayout.Width(28f)))
                {
                    string abs = EditorUtility.OpenFolderPanel("保存先フォルダを選択", Application.dataPath, "");
                    if (!string.IsNullOrEmpty(abs))
                    {
                        string dataPath = Application.dataPath.Replace('\\', '/');
                        string normAbs = abs.Replace('\\', '/');
                        if (normAbs.Equals(dataPath, StringComparison.OrdinalIgnoreCase))
                            _saveFolderPath = "Assets";
                        else if (normAbs.StartsWith(dataPath + "/", StringComparison.OrdinalIgnoreCase))
                            _saveFolderPath = "Assets/" + normAbs.Substring(dataPath.Length + 1);
                        else
                            SetStatus("保存先はプロジェクトの Assets フォルダ内を指定してください。", MessageType.Warning);
                    }
                    GUIUtility.ExitGUI();
                }
                if (!string.IsNullOrEmpty(_saveFolderPath) && GUILayout.Button("戻す", EditorStyles.miniButton, GUILayout.Width(42f)))
                {
                    _saveFolderPath = "";
                }
            }

            string trimmedName = _newShapeName != null ? _newShapeName.Trim() : "";
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                EditorGUILayout.HelpBox("新規 BlendShape 名を入力してください。", MessageType.Warning);
            }
            else if (_originalSharedMesh != null && _originalSharedMesh.GetBlendShapeIndex(trimmedName) >= 0)
            {
                EditorGUILayout.HelpBox($"既存の BlendShape「{trimmedName}」と同名です。保存時に新規 .mesh 上で上書きされます。", MessageType.Warning);
            }

            EditorGUILayout.Space(6f);

            // 保存実行ボタン
            bool hasDeltas = HasAnyDeltas();
            using (new EditorGUI.DisabledScope(!hasDeltas || string.IsNullOrWhiteSpace(trimmedName)))
            {
                if (GUILayout.Button("✦  BlendShape を追加して新規 .mesh 保存  ✦", ActionBtnStyle))
                {
                    BakeAndSaveMesh();
                    GUIUtility.ExitGUI();
                }
            }

            if (!hasDeltas)
            {
                EditorGUILayout.HelpBox("メッシュの頂点に変形が加えられていません。SceneView 上で頂点を移動してから保存してください。", MessageType.Info);
            }
        }
    }

    private static bool IsGizmoTool(TransformTool tool)
    {
        return tool == TransformTool.GizmoMove || tool == TransformTool.GizmoRotate || tool == TransformTool.GizmoScale;
    }

    private static bool IsBrushTool(TransformTool tool)
    {
        return tool == TransformTool.GrabBrush || tool == TransformTool.PushPullBrush || tool == TransformTool.SmoothBrush;
    }

    // ─────────────────────────────────────────────────────────
    //  SceneView インタラクション (OnSceneGUI)
    // ─────────────────────────────────────────────────────────

    private void OnSceneGUI(SceneView sceneView)
    {
        if (!_editModeActive) return;

        if (_activeSMR == null || _originalSharedMesh == null || _topology == null || _skinning == null || !_isMeshReadable || _isTargetPersistentAsset)
        {
            ExitEditMode();
            return;
        }

        Event e = Event.current;
        if (e == null) return;

        try
        {
            // Unity 標準のクリック選択・ドラッグ枠と競合しないようパッシブデフォルトコントロールを登録
            int passiveControlId = GUIUtility.GetControlID(FocusType.Passive);
            if (e.type == EventType.Layout)
            {
                HandleUtility.AddDefaultControl(passiveControlId);
                if (!_isManipulatingGizmo && !_isBrushDragging)
                {
                    _skinning.RefreshIfTransformChanged();
                }
            }

            // 1. SceneView HUD 描画
            DrawSceneHUD();
            if (!_editModeActive) return;

            // Escape で進行中の選択・ブラシドラッグを安全にキャンセル
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape &&
                (_isBoxSelecting || _isCircleSelecting || _isBrushDragging))
            {
                CancelActiveInteractions();
                e.Use();
                SceneView.RepaintAll();
                return;
            }

            // 2. キーボードショートカット処理
            HandleShortcuts(e);

            // HUD 上ではメッシュ選択・ホバー・ブラシが貫通しないようにする
            bool overHud = _lastHudRect.Contains(e.mousePosition);
            bool hasActiveDrag = _isManipulatingGizmo || _isBrushDragging || _isBoxSelecting || _isCircleSelecting;

            // 3. ホバー判定 & レイキャスト
            if (!overHud || hasActiveDrag)
            {
                UpdateHoverState(e);
            }

            // 4. マウス操作処理（ギズモ / ブラシ / 選択）
            if (!overHud || hasActiveDrag)
            {
                HandleMouseInteraction(e);
            }

            // 5. GL オーバーレイ描画
            if (e.type == EventType.Repaint)
            {
                DrawSceneOverlays();
            }
        }
        catch (Exception ex)
        {
            if (ex is ExitGUIException) throw;
            Debug.LogException(ex);
            CancelActiveInteractions();
        }
    }

    private void DrawSceneHUD()
    {
        Handles.BeginGUI();
        bool unsaved = _hasUnsavedEdits && HasAnyDeltas();
        float hudHeight = 116f;
        _lastHudRect = new Rect(12f, 12f, 360f, hudHeight);
        EditorGUI.DrawRect(_lastHudRect, new Color(0.12f, 0.12f, 0.12f, 0.90f));
        Color accentColor = unsaved ? new Color(1.0f, 0.72f, 0.2f, 1f) : new Color(0.25f, 0.85f, 1f, 1f);
        EditorGUI.DrawRect(new Rect(_lastHudRect.x, _lastHudRect.y, 4f, _lastHudRect.height), accentColor);

        GUILayout.BeginArea(new Rect(_lastHudRect.x + 8f, _lastHudRect.y + 6f, _lastHudRect.width - 14f, _lastHudRect.height - 10f));
        using (new EditorGUILayout.HorizontalScope())
        {
            string title = unsaved ? "🛠️ Blendshape Mesh Editor [編集中・未保存*]" : "🛠️ Blendshape Mesh Editor [編集中]";
            GUILayout.Label(title, EditorStyles.boldLabel);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("編集終了", EditorStyles.miniButton, GUILayout.Width(60f)))
            {
                ExitEditMode();
            }
        }

        using (new EditorGUILayout.HorizontalScope())
        {
            GUILayout.Label($"選択: {_elementMode} | ツール: {_transformTool}", EditorStyles.miniLabel);
            GUILayout.FlexibleSpace();
            EditorGUI.BeginChangeCheck();
            _proportionalEditing = GUILayout.Toggle(_proportionalEditing, "O: プロポーショナル", EditorStyles.miniButton, GUILayout.Width(116f));
            if (EditorGUI.EndChangeCheck())
            {
                Repaint();
                SceneView.RepaintAll();
            }
        }

        using (new EditorGUILayout.HorizontalScope())
        {
            if (IsBrushTool(_transformTool))
                GUILayout.Label($"ブラシ半径: {_brushRadius * 100f:0.0}cm [ [ / ] ]", EditorStyles.miniLabel);
            else if (_proportionalEditing)
                GUILayout.Label($"影響半径: {_proportionalRadius * 100f:0.0}cm [ [ / ] ]", EditorStyles.miniLabel);
            else if (_selectionTool == SelectionTool.CircleBrush)
                GUILayout.Label($"サークル半径: {_circleSelectRadiusPx:0}px [ [ / ] ]", EditorStyles.miniLabel);
            else
                GUILayout.Label($"X-Ray: {(_xRaySelect ? "ON" : "OFF")} (Alt+Z)", EditorStyles.miniLabel);

            GUILayout.FlexibleSpace();
            EditorGUI.BeginChangeCheck();
            _xMirror = GUILayout.Toggle(_xMirror, "X: ミラー", EditorStyles.miniButton, GUILayout.Width(66f));
            if (EditorGUI.EndChangeCheck())
            {
                Repaint();
                SceneView.RepaintAll();
            }
        }

        using (new EditorGUILayout.HorizontalScope())
        {
            string hint = IsBrushTool(_transformTool)
                ? (_transformTool == TransformTool.PushPullBrush ? "左ドラッグ: 押出  Ctrl+ドラッグ: へこませ" : "左ドラッグ: ブラシ変形  [ / ]: 半径")
                : "左クリック: 選択/変形  Shift: 追加  Ctrl: 解除";
            GUILayout.Label(hint, EditorStyles.miniLabel);
            GUILayout.FlexibleSpace();
            if (_selectedClusters.Count > 0 && GUILayout.Button("選択解除", EditorStyles.miniButton, GUILayout.Width(58f)))
            {
                ClearSelection();
            }
        }

        GUILayout.EndArea();
        Handles.EndGUI();
    }

    private void UpdateHoverState(Event e)
    {
        if (e.type != EventType.MouseMove) return;

        Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
        if (_skinning.RaycastMesh(ray, out int hitTri, out int hitCluster, out Vector3 hitPoint))
        {
            bool changed = _hoveredClusterId != hitCluster || _hoveredTriangleId != hitTri || !_hasHoveredHitPoint ||
                           (_hoveredHitPoint - hitPoint).sqrMagnitude > 1e-8f;
            _hoveredClusterId = hitCluster;
            _hoveredTriangleId = hitTri;
            _hoveredHitPoint = hitPoint;
            _hasHoveredHitPoint = true;
            if (changed) SceneView.RepaintAll();
        }
        else
        {
            if (_hoveredClusterId != -1 || _hoveredTriangleId != -1 || _hasHoveredHitPoint)
            {
                _hoveredClusterId = -1;
                _hoveredTriangleId = -1;
                _hasHoveredHitPoint = false;
                SceneView.RepaintAll();
            }
        }
    }

    private void HandleShortcuts(Event e)
    {
        if (e.type != EventType.KeyDown) return;
        if (GUIUtility.keyboardControl != 0) return;
        // 右クリック押下中の SceneView フライカメラ操作 (WASD) を妨害しない
        if (Tools.viewTool == ViewTool.FPS) return;

        bool noMod = !e.control && !e.alt && !e.command;

        // Alt+Z: 透過選択 (X-Ray) トグル
        if (e.keyCode == KeyCode.Z && e.alt && !e.control && !e.command)
        {
            _xRaySelect = !_xRaySelect;
            e.Use();
            Repaint();
            SceneView.RepaintAll();
            return;
        }

        // 1 / 2 / 3: 選択単位（頂点 / 辺 / 面）
        if (noMod && e.keyCode == KeyCode.Alpha1)
        {
            _elementMode = SelectElementMode.Vertex;
            e.Use();
            Repaint();
            SceneView.RepaintAll();
            return;
        }
        if (noMod && e.keyCode == KeyCode.Alpha2)
        {
            _elementMode = SelectElementMode.Edge;
            e.Use();
            Repaint();
            SceneView.RepaintAll();
            return;
        }
        if (noMod && e.keyCode == KeyCode.Alpha3)
        {
            _elementMode = SelectElementMode.Face;
            e.Use();
            Repaint();
            SceneView.RepaintAll();
            return;
        }

        // O: プロポーショナル編集トグル
        if (noMod && e.keyCode == KeyCode.O)
        {
            _proportionalEditing = !_proportionalEditing;
            e.Use();
            Repaint();
            SceneView.RepaintAll();
            return;
        }

        // X: X軸ミラー対称トグル
        if (noMod && e.keyCode == KeyCode.X)
        {
            _xMirror = !_xMirror;
            e.Use();
            Repaint();
            SceneView.RepaintAll();
            return;
        }

        // G: 移動ツール
        if (noMod && e.keyCode == KeyCode.G)
        {
            _transformTool = TransformTool.GizmoMove;
            e.Use();
            Repaint();
            SceneView.RepaintAll();
            return;
        }

        // R: 回転ツール
        if (noMod && e.keyCode == KeyCode.R)
        {
            _transformTool = TransformTool.GizmoRotate;
            e.Use();
            Repaint();
            SceneView.RepaintAll();
            return;
        }

        // S: スケールツール
        if (noMod && e.keyCode == KeyCode.S)
        {
            _transformTool = TransformTool.GizmoScale;
            e.Use();
            Repaint();
            SceneView.RepaintAll();
            return;
        }

        // B: ボックス選択
        if (noMod && e.keyCode == KeyCode.B)
        {
            _selectionTool = SelectionTool.ClickOrBox;
            e.Use();
            Repaint();
            SceneView.RepaintAll();
            return;
        }

        // C: サークル選択
        if (noMod && e.keyCode == KeyCode.C)
        {
            _selectionTool = SelectionTool.CircleBrush;
            e.Use();
            Repaint();
            SceneView.RepaintAll();
            return;
        }

        // L: リンク（アイランド）選択（Shift/Ctrl で解除）
        if (!e.alt && !e.command && e.keyCode == KeyCode.L)
        {
            if (_hoveredClusterId >= 0)
            {
                SelectIslandByCluster(_hoveredClusterId, removeMode: e.shift || e.control);
                e.Use();
            }
            return;
        }

        // A: 全選択 / 全解除
        if (noMod && e.keyCode == KeyCode.A)
        {
            if (_selectedClusters.Count > 0) ClearSelection();
            else SelectAll();
            e.Use();
            return;
        }

        // + / =: 選択拡大
        if (noMod && (e.keyCode == KeyCode.Plus || e.keyCode == KeyCode.Equals || e.keyCode == KeyCode.KeypadPlus))
        {
            GrowSelection();
            e.Use();
            return;
        }

        // -: 選択縮小
        if (noMod && (e.keyCode == KeyCode.Minus || e.keyCode == KeyCode.KeypadMinus))
        {
            ShrinkSelection();
            e.Use();
            return;
        }

        // [ / ]: アクティブ半径の縮小・拡大（ブラシ半径 / プロポーショナル半径 / サークル選択半径）
        if (noMod && (e.keyCode == KeyCode.LeftBracket || e.keyCode == KeyCode.RightBracket))
        {
            float factor = e.keyCode == KeyCode.LeftBracket ? 0.85f : 1.18f;
            if (IsBrushTool(_transformTool))
            {
                _brushRadius = Mathf.Clamp(_brushRadius * factor, 0.005f, 0.5f);
            }
            else if (_proportionalEditing)
            {
                _proportionalRadius = Mathf.Clamp(_proportionalRadius * factor, 0.005f, 0.5f);
            }
            else if (_selectionTool == SelectionTool.CircleBrush)
            {
                _circleSelectRadiusPx = Mathf.Clamp(_circleSelectRadiusPx * factor, 8f, 150f);
            }
            e.Use();
            Repaint();
            SceneView.RepaintAll();
            return;
        }
    }

    private void HandleMouseInteraction(Event e)
    {
        if (e.alt || e.button == 1 || e.button == 2)
            return; // カメラ操作中はスキップ

        // 1. ギズモ操作（選択頂点が存在し、かつギズモツールの場合）
        if (_selectedClusters.Count > 0 && IsGizmoTool(_transformTool))
        {
            if (HandleTransformGizmo(e))
                return;
        }

        // 2. ブラシ変形操作（Grab / PushPull / Smooth）
        if (IsBrushTool(_transformTool))
        {
            if (HandleBrushDeform(e))
                return;
        }

        // 3. 選択操作（クリック / Box / Circle）
        HandleSelectionInput(e);
    }

    private bool HandleTransformGizmo(Event e)
    {
        Vector3 handlePos = _isManipulatingGizmo ? (_transformTool == TransformTool.GizmoMove ? _dragCurrentWorldPos : _dragStartWorldPos) : GetSelectionPivotPosition();
        Quaternion handleRot = _isManipulatingGizmo
            ? (_transformTool == TransformTool.GizmoRotate ? _dragCurrentWorldRot : _dragStartWorldRot)
            : GetSelectionPivotRotation(handlePos);
        Vector3 handleScale = _isManipulatingGizmo ? _dragCurrentWorldScale : Vector3.one;

        EditorGUI.BeginChangeCheck();
        Vector3 newPos = handlePos;
        Quaternion newRot = handleRot;
        Vector3 newScale = handleScale;

        if (_transformTool == TransformTool.GizmoMove)
        {
            newPos = Handles.PositionHandle(handlePos, handleRot);
        }
        else if (_transformTool == TransformTool.GizmoRotate)
        {
            newRot = Handles.RotationHandle(handleRot, handlePos);
        }
        else if (_transformTool == TransformTool.GizmoScale)
        {
            newScale = Handles.ScaleHandle(handleScale, handlePos, handleRot, HandleUtility.GetHandleSize(handlePos));
        }

        if (EditorGUI.EndChangeCheck())
        {
            if (!_isManipulatingGizmo)
            {
                Undo.RecordObject(this, "Deform Mesh with Gizmo");
                _dragInitialDeltas = (Vector3[])_localDeltas.Clone();
                _dragStartClusterWorldPositions = _skinning.SnapshotClusterWorldPositions();
                _dragStartWorldPos = handlePos;
                _dragCurrentWorldPos = handlePos;
                _dragStartWorldRot = handleRot;
                _dragCurrentWorldRot = handleRot;
                _dragCurrentWorldScale = Vector3.one;
                _dragProportionalWeights = _proportionalEditing
                    ? CalculateProportionalWeights(_dragStartClusterWorldPositions, _proportionalRadius, _falloffType, _proportionalConnectedOnly)
                    : BuildSelectedWeights();
                _isManipulatingGizmo = true;
            }

            // ワールド変形行列を作成（ドラッグ開始時のスナップショットを基準に計算し指数爆発を防ぐ）
            Matrix4x4 deltaMatrix;
            if (_transformTool == TransformTool.GizmoMove)
            {
                _dragCurrentWorldPos = newPos;
                Vector3 deltaMove = _dragCurrentWorldPos - _dragStartWorldPos;
                deltaMatrix = Matrix4x4.Translate(deltaMove);
            }
            else if (_transformTool == TransformTool.GizmoRotate)
            {
                _dragCurrentWorldRot = newRot;
                Quaternion deltaRot = _dragCurrentWorldRot * Quaternion.Inverse(_dragStartWorldRot);
                deltaMatrix = Matrix4x4.TRS(_dragStartWorldPos, deltaRot, Vector3.one) * Matrix4x4.Translate(-_dragStartWorldPos);
            }
            else
            {
                _dragCurrentWorldScale = newScale;
                deltaMatrix = Matrix4x4.TRS(_dragStartWorldPos, _dragStartWorldRot, _dragCurrentWorldScale)
                            * Matrix4x4.TRS(Vector3.zero, Quaternion.Inverse(_dragStartWorldRot), Vector3.one)
                            * Matrix4x4.Translate(-_dragStartWorldPos);
            }

            ApplyDeformationMatrix(deltaMatrix);
            SetUnsavedEdits(true);
            if (_livePreview) ApplyPreviewMesh();
            return true;
        }
        else if (_isManipulatingGizmo && (e.rawType == EventType.MouseUp || (GUIUtility.hotControl == 0 && e.type != EventType.Layout && e.type != EventType.Repaint)))
        {
            _isManipulatingGizmo = false;
            _dragInitialDeltas = null;
            _dragStartClusterWorldPositions = null;
            _dragProportionalWeights = null;
            if (!_livePreview) ApplyPreviewMesh();
            Repaint();
            SceneView.RepaintAll();
        }

        return _isManipulatingGizmo;
    }

    private bool HandleBrushDeform(Event e)
    {
        int controlId = GUIUtility.GetControlID(FocusType.Passive);

        if (e.type == EventType.MouseDown && e.button == 0 && !e.alt)
        {
            Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
            if (_skinning.RaycastMesh(ray, out _, out _, out Vector3 hitPoint))
            {
                GUIUtility.hotControl = controlId;
                _isBrushDragging = true;
                _brushDragStartPoint = hitPoint;
                _brushCurrentPoint = hitPoint;
                Undo.RecordObject(this, "Brush Mesh Deform");
                _dragInitialDeltas = (Vector3[])_localDeltas.Clone();

                if (_transformTool == TransformTool.GrabBrush)
                {
                    _grabBrushWeights = BuildBrushWeights(hitPoint, _brushRadius, _brushStrength);
                }
                else
                {
                    ApplySculptBrushStep(hitPoint, invert: e.control);
                    SetUnsavedEdits(true);
                    ApplyPreviewMesh();
                }

                e.Use();
                return true;
            }

            // ブラシモード中はメッシュ外クリックで意図しないボックス選択が始まらないようにする（SceneView ギズモ等は阻害しない）
            return true;
        }
        else if (e.type == EventType.MouseDrag && _isBrushDragging && GUIUtility.hotControl == controlId)
        {
            Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
            Camera cam = SceneView.currentDrawingSceneView?.camera;
            Vector3 camForward = cam != null ? cam.transform.forward : Vector3.forward;

            if (_transformTool == TransformTool.GrabBrush)
            {
                Plane dragPlane = new Plane(-camForward, _brushDragStartPoint);
                if (dragPlane.Raycast(ray, out float enter))
                {
                    _brushCurrentPoint = ray.GetPoint(enter);
                    Vector3 totalWorldDelta = _brushCurrentPoint - _brushDragStartPoint;
                    ApplyGrabBrushDelta(totalWorldDelta);
                    SetUnsavedEdits(true);
                    if (_livePreview) ApplyPreviewMesh();
                }
            }
            else
            {
                Vector3 brushCenter = _brushCurrentPoint;
                if (_skinning.RaycastMesh(ray, out int hitTri, out int hitCluster, out Vector3 hitPoint))
                {
                    brushCenter = hitPoint;
                    _hoveredTriangleId = hitTri;
                    _hoveredClusterId = hitCluster;
                    _hoveredHitPoint = hitPoint;
                    _hasHoveredHitPoint = true;
                }
                else
                {
                    Plane fallbackPlane = new Plane(-camForward, _brushCurrentPoint);
                    if (fallbackPlane.Raycast(ray, out float enter))
                        brushCenter = ray.GetPoint(enter);
                }

                _brushCurrentPoint = brushCenter;
                ApplySculptBrushStep(brushCenter, invert: e.control);
                SetUnsavedEdits(true);
                if (_livePreview) ApplyPreviewMesh();
            }

            e.Use();
            return true;
        }
        else if ((e.type == EventType.MouseUp || e.rawType == EventType.MouseUp) && _isBrushDragging && GUIUtility.hotControl == controlId)
        {
            GUIUtility.hotControl = 0;
            _isBrushDragging = false;
            _dragInitialDeltas = null;
            _grabBrushWeights = null;
            if (!_livePreview) ApplyPreviewMesh();
            Repaint();
            SceneView.RepaintAll();
            e.Use();
            return true;
        }

        // ブラシモード時は非ドラッグ時の左マウス操作もボックス選択へフォールバックさせない
        return e.button == 0 && (e.type == EventType.MouseDown || e.type == EventType.MouseDrag || e.type == EventType.MouseUp);
    }

    private Dictionary<int, float> BuildBrushWeights(Vector3 centerWorld, float radius, float strength)
    {
        var weights = new Dictionary<int, float>();
        if (radius <= 1e-6f) return weights;
        var affected = _skinning.FindClustersInWorldSphere(centerWorld, radius);
        for (int i = 0; i < affected.Count; i++)
        {
            float falloff = EvaluateFalloff(affected[i].Value / radius, FalloffType.Smooth);
            float factor = falloff * strength;
            if (factor > 1e-5f)
                weights[affected[i].Key] = factor;
        }
        return weights;
    }

    private void ApplyGrabBrushDelta(Vector3 totalWorldDelta)
    {
        if (_dragInitialDeltas == null || _grabBrushWeights == null || _localDeltas == null) return;
        Array.Copy(_dragInitialDeltas, _localDeltas, _localDeltas.Length);

        var moves = new Dictionary<int, (Vector3 rawWorldMove, float weight)>(_grabBrushWeights.Count);
        foreach (var kvp in _grabBrushWeights)
        {
            moves[kvp.Key] = (totalWorldDelta, kvp.Value);
        }
        ApplyClusterWorldMovesWithMirror(moves);
    }

    private void ApplySculptBrushStep(Vector3 centerWorld, bool invert)
    {
        if (_skinning == null || _topology == null || _brushRadius <= 1e-6f) return;

        float r = _brushRadius;
        float strength = _brushStrength;
        var affectedClusters = _skinning.FindClustersInWorldSphere(centerWorld, r);
        if (affectedClusters.Count == 0) return;

        var moves = new Dictionary<int, (Vector3 rawWorldMove, float weight)>(affectedClusters.Count);

        for (int i = 0; i < affectedClusters.Count; i++)
        {
            int cId = affectedClusters[i].Key;
            float dist = affectedClusters[i].Value;
            float falloff = EvaluateFalloff(dist / r, FalloffType.Smooth);
            float factor = falloff * strength;
            if (factor <= 1e-5f) continue;

            Vector3 rawWorldMove = Vector3.zero;
            if (_transformTool == TransformTool.PushPullBrush)
            {
                Vector3 wn = _skinning.GetClusterWorldNormal(cId);
                float dir = invert ? -1f : 1f;
                rawWorldMove = wn * (0.003f * dir);
            }
            else if (_transformTool == TransformTool.SmoothBrush)
            {
                Vector3 currentWp = _skinning.GetClusterWorldPosition(cId);
                Vector3 avgWp = _skinning.GetClusterNeighborAverageWorldPosition(cId);
                rawWorldMove = (avgWp - currentWp) * 0.4f;
            }

            moves[cId] = (rawWorldMove, factor);
        }

        ApplyClusterWorldMovesWithMirror(moves);
    }

    private void HandleSelectionInput(Event e)
    {
        int controlId = GUIUtility.GetControlID(FocusType.Passive);

        if (_selectionTool == SelectionTool.ClickOrBox)
        {
            if (e.type == EventType.MouseDown && e.button == 0 && !e.alt)
            {
                _isBoxSelecting = true;
                _boxSelectStartPos = e.mousePosition;
                _boxSelectCurrentPos = e.mousePosition;
                GUIUtility.hotControl = controlId;
                e.Use();
            }
            else if (e.type == EventType.MouseDrag && _isBoxSelecting && GUIUtility.hotControl == controlId)
            {
                _boxSelectCurrentPos = e.mousePosition;
                SceneView.RepaintAll();
                e.Use();
            }
            else if ((e.type == EventType.MouseUp || e.rawType == EventType.MouseUp) && _isBoxSelecting && GUIUtility.hotControl == controlId)
            {
                GUIUtility.hotControl = 0;
                _isBoxSelecting = false;

                float dragDist = (_boxSelectCurrentPos - _boxSelectStartPos).magnitude;
                bool addMode = e.shift;
                bool removeMode = e.control;

                if (dragDist < 4f)
                {
                    // 単一クリック選択
                    Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
                    if (_skinning.RaycastMesh(ray, out int hitTri, out int hitCluster, out Vector3 hitPoint))
                    {
                        ApplyElementSelection(hitCluster, hitTri, hitPoint, addMode, removeMode);
                    }
                    else if (!addMode && !removeMode)
                    {
                        ClearSelection();
                    }
                }
                else
                {
                    // 矩形ボックス選択
                    Rect selectRect = GetScreenRect(_boxSelectStartPos, _boxSelectCurrentPos);
                    ApplyBoxSelection(selectRect, addMode, removeMode);
                }

                e.Use();
            }
        }
        else if (_selectionTool == SelectionTool.CircleBrush)
        {
            if (e.type == EventType.MouseDown && e.button == 0 && !e.alt)
            {
                Undo.RecordObject(this, "Circle Select Mesh");
                _isCircleSelecting = true;
                GUIUtility.hotControl = controlId;
                ApplyCircleSelection(e.mousePosition, !e.control);
                e.Use();
            }
            else if (e.type == EventType.MouseDrag && _isCircleSelecting && GUIUtility.hotControl == controlId)
            {
                ApplyCircleSelection(e.mousePosition, !e.control);
                e.Use();
            }
            else if ((e.type == EventType.MouseUp || e.rawType == EventType.MouseUp) && _isCircleSelecting && GUIUtility.hotControl == controlId)
            {
                GUIUtility.hotControl = 0;
                _isCircleSelecting = false;
                e.Use();
            }
        }
    }

    private void ApplyElementSelection(int clusterId, int triangleId, Vector3 hitPoint, bool addMode, bool removeMode)
    {
        if (_topology == null) return;
        Undo.RecordObject(this, "Select Mesh Element");

        if (!addMode && !removeMode)
        {
            _selectedClusters.Clear();
        }

        HashSet<int> targetClusters = new HashSet<int>();

        if (_elementMode == SelectElementMode.Vertex)
        {
            targetClusters.Add(clusterId);
        }
        else if (_elementMode == SelectElementMode.Edge)
        {
            // ヒット位置に最も近い三角形の辺の2頂点を選択
            var tri = _topology.Triangles[triangleId];
            Vector3 p0 = _skinning.GetVertexWorldPosition(tri.V0);
            Vector3 p1 = _skinning.GetVertexWorldPosition(tri.V1);
            Vector3 p2 = _skinning.GetVertexWorldPosition(tri.V2);

            float d01 = DistancePointToSegmentSq(hitPoint, p0, p1);
            float d12 = DistancePointToSegmentSq(hitPoint, p1, p2);
            float d20 = DistancePointToSegmentSq(hitPoint, p2, p0);

            if (d01 <= d12 && d01 <= d20)
            {
                targetClusters.Add(_topology.VertexToCluster[tri.V0]);
                targetClusters.Add(_topology.VertexToCluster[tri.V1]);
            }
            else if (d12 <= d20)
            {
                targetClusters.Add(_topology.VertexToCluster[tri.V1]);
                targetClusters.Add(_topology.VertexToCluster[tri.V2]);
            }
            else
            {
                targetClusters.Add(_topology.VertexToCluster[tri.V2]);
                targetClusters.Add(_topology.VertexToCluster[tri.V0]);
            }
        }
        else if (_elementMode == SelectElementMode.Face)
        {
            var tri = _topology.Triangles[triangleId];
            targetClusters.Add(_topology.VertexToCluster[tri.V0]);
            targetClusters.Add(_topology.VertexToCluster[tri.V1]);
            targetClusters.Add(_topology.VertexToCluster[tri.V2]);
        }
        else if (_elementMode == SelectElementMode.Island)
        {
            if (clusterId >= 0 && clusterId < _topology.ClusterToIsland.Length)
            {
                int islandId = _topology.ClusterToIsland[clusterId];
                targetClusters.UnionWith(_topology.Islands[islandId]);
            }
        }

        foreach (int c in targetClusters)
        {
            if (removeMode) _selectedClusters.Remove(c);
            else _selectedClusters.Add(c);
        }

        SyncSelectionToStorage();
        SceneView.RepaintAll();
        Repaint();
    }

    private void ApplyBoxSelection(Rect screenRect, bool addMode, bool removeMode)
    {
        if (_topology == null || _skinning == null) return;
        Undo.RecordObject(this, "Box Select Mesh");

        if (!addMode && !removeMode)
        {
            _selectedClusters.Clear();
        }

        Camera cam = SceneView.currentDrawingSceneView?.camera;
        if (cam == null) return;
        bool isOrtho = cam.orthographic;
        Vector3 orthoToCam = -cam.transform.forward;

        for (int c = 0; c < _topology.ClusterCount; c++)
        {
            Vector3 wp = _skinning.GetClusterWorldPosition(c);
            Vector3 guiPos = HandleUtility.WorldToGUIPointWithDepth(wp);
            if (guiPos.z < 0f) continue; // カメラ背面の頂点を除外

            if (screenRect.Contains(new Vector2(guiPos.x, guiPos.y)))
            {
                if (!_xRaySelect)
                {
                    Vector3 wn = _skinning.GetClusterWorldNormal(c);
                    Vector3 toCam = isOrtho ? orthoToCam : (cam.transform.position - wp).normalized;
                    if (Vector3.Dot(wn, toCam) <= 0.05f) continue;
                }

                if (removeMode) _selectedClusters.Remove(c);
                else _selectedClusters.Add(c);
            }
        }

        SyncSelectionToStorage();
        SceneView.RepaintAll();
        Repaint();
    }

    private void ApplyCircleSelection(Vector2 mousePos, bool addMode)
    {
        if (_topology == null || _skinning == null) return;
        Camera cam = SceneView.currentDrawingSceneView?.camera;
        if (cam == null) return;
        bool isOrtho = cam.orthographic;
        Vector3 orthoToCam = -cam.transform.forward;
        float rSq = _circleSelectRadiusPx * _circleSelectRadiusPx;

        bool changed = false;
        for (int c = 0; c < _topology.ClusterCount; c++)
        {
            Vector3 wp = _skinning.GetClusterWorldPosition(c);
            Vector3 guiPos = HandleUtility.WorldToGUIPointWithDepth(wp);
            if (guiPos.z < 0f) continue; // カメラ背面の頂点を除外

            Vector2 screenPos = new Vector2(guiPos.x, guiPos.y);
            if ((screenPos - mousePos).sqrMagnitude <= rSq)
            {
                if (!_xRaySelect)
                {
                    Vector3 wn = _skinning.GetClusterWorldNormal(c);
                    Vector3 toCam = isOrtho ? orthoToCam : (cam.transform.position - wp).normalized;
                    if (Vector3.Dot(wn, toCam) <= 0.05f) continue;
                }

                if (addMode) changed |= _selectedClusters.Add(c);
                else changed |= _selectedClusters.Remove(c);
            }
        }

        if (changed)
        {
            SyncSelectionToStorage();
            SceneView.RepaintAll();
            Repaint();
        }
    }

    private static float DistancePointToSegmentSq(Vector3 p, Vector3 a, Vector3 b)
    {
        Vector3 ab = b - a;
        float lenSq = ab.sqrMagnitude;
        if (lenSq < 1e-12f) return (p - a).sqrMagnitude;
        float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / lenSq);
        Vector3 proj = a + ab * t;
        return (p - proj).sqrMagnitude;
    }

    // ─────────────────────────────────────────────────────────
    //  変形適用ロジック（逆スキニング ＆ プロポーショナル ＆ ローカルXミラー）
    // ─────────────────────────────────────────────────────────

    private Dictionary<int, float> BuildSelectedWeights()
    {
        var weights = new Dictionary<int, float>(_selectedClusters.Count);
        foreach (int c in _selectedClusters)
            weights[c] = 1f;
        return weights;
    }

    private void ApplyDeformationMatrix(Matrix4x4 worldTransformMatrix)
    {
        if (_dragInitialDeltas == null || _dragStartClusterWorldPositions == null || _dragProportionalWeights == null || _skinning == null || _topology == null)
            return;

        // ドラッグ開始時のデルタに復元してから累積変形を適用
        Array.Copy(_dragInitialDeltas, _localDeltas, _localDeltas.Length);

        var moves = new Dictionary<int, (Vector3 rawWorldMove, float weight)>(_dragProportionalWeights.Count);
        foreach (var kvp in _dragProportionalWeights)
        {
            int cId = kvp.Key;
            float weight = kvp.Value;
            if (weight <= 1e-4f || cId < 0 || cId >= _dragStartClusterWorldPositions.Length) continue;

            Vector3 origWp = _dragStartClusterWorldPositions[cId];
            Vector3 targetWp = worldTransformMatrix.MultiplyPoint3x4(origWp);
            Vector3 fullMove = targetWp - origWp;
            moves[cId] = (fullMove, weight);
        }

        ApplyClusterWorldMovesWithMirror(moves);
    }

    private static Vector3 MirrorLocalX(Vector3 v)
    {
        return new Vector3(-v.x, v.y, v.z);
    }

    private Vector3 ComputeClusterLocalDelta(int clusterId, Vector3 worldDelta)
    {
        int[] vertIndices = _topology.Clusters[clusterId];
        if (vertIndices.Length == 0) return Vector3.zero;
        Vector3 sum = Vector3.zero;
        for (int i = 0; i < vertIndices.Length; i++)
        {
            sum += _skinning.TransformWorldVectorToLocalDelta(vertIndices[i], worldDelta);
        }
        return sum / vertIndices.Length;
    }

    private void AddLocalDeltaToCluster(int clusterId, Vector3 localDelta)
    {
        if (float.IsNaN(localDelta.x) || float.IsNaN(localDelta.y) || float.IsNaN(localDelta.z) ||
            float.IsInfinity(localDelta.x) || float.IsInfinity(localDelta.y) || float.IsInfinity(localDelta.z))
            return;

        int[] vertIndices = _topology.Clusters[clusterId];
        for (int i = 0; i < vertIndices.Length; i++)
        {
            _localDeltas[vertIndices[i]] += localDelta;
        }
    }

    /// <summary>
    /// クラスタごとのワールド移動量をメッシュローカル空間（バインドポーズ）へ逆スキニング変換して加算する。
    /// X-Mirror 有効時はローカル空間で対称反転し、ペアの重複加算や正中線での打ち消しを防止する。
    /// </summary>
    private void ApplyClusterWorldMovesWithMirror(Dictionary<int, (Vector3 rawWorldMove, float weight)> moves)
    {
        if (!_xMirror)
        {
            foreach (var kvp in moves)
            {
                int cId = kvp.Key;
                Vector3 scaledWorldMove = kvp.Value.rawWorldMove * kvp.Value.weight;
                ApplyWorldMoveToCluster(cId, scaledWorldMove);
            }
            return;
        }

        var processed = new HashSet<int>();
        foreach (var kvp in moves)
        {
            int cId = kvp.Key;
            if (!processed.Add(cId)) continue;

            Vector3 rawWorldA = kvp.Value.rawWorldMove;
            float wA = kvp.Value.weight;

            if (_topology.ClusterMirrorMap.TryGetValue(cId, out int mId))
            {
                if (mId == cId)
                {
                    // 正中線（X≈0）上の頂点は X 変位を 0 に拘束して割れを防止
                    Vector3 localCenter = ComputeClusterLocalDelta(cId, rawWorldA * wA);
                    localCenter.x = 0f;
                    AddLocalDeltaToCluster(cId, localCenter);
                }
                else
                {
                    processed.Add(mId);
                    if (moves.TryGetValue(mId, out var mEntry))
                    {
                        float wB = mEntry.weight;
                        Vector3 localA = ComputeClusterLocalDelta(cId, rawWorldA);
                        Vector3 localB = ComputeClusterLocalDelta(mId, mEntry.rawWorldMove);

                        Vector3 finalLocalA;
                        if (Mathf.Abs(wA - wB) < 1e-4f)
                        {
                            // 両側が同ウェイト（例: 両側選択での拡縮・法線押出）→ 1倍で厳密対称化
                            finalLocalA = 0.5f * (localA + MirrorLocalX(localB)) * wA;
                        }
                        else if (wA > wB)
                        {
                            // 左/右の一方が優勢（例: 片側ブラシやプロポーショナル）→ 優勢側を1倍でミラー
                            finalLocalA = localA * wA;
                        }
                        else
                        {
                            finalLocalA = MirrorLocalX(localB) * wB;
                        }

                        AddLocalDeltaToCluster(cId, finalLocalA);
                        AddLocalDeltaToCluster(mId, MirrorLocalX(finalLocalA));
                    }
                    else
                    {
                        Vector3 finalLocalA = ComputeClusterLocalDelta(cId, rawWorldA * wA);
                        AddLocalDeltaToCluster(cId, finalLocalA);
                        AddLocalDeltaToCluster(mId, MirrorLocalX(finalLocalA));
                    }
                }
            }
            else
            {
                ApplyWorldMoveToCluster(cId, rawWorldA * wA);
            }
        }
    }

    private void ApplyWorldMoveToCluster(int clusterId, Vector3 worldDelta)
    {
        int[] vertIndices = _topology.Clusters[clusterId];
        for (int i = 0; i < vertIndices.Length; i++)
        {
            int v = vertIndices[i];
            Vector3 localDeltaMove = _skinning.TransformWorldVectorToLocalDelta(v, worldDelta);
            _localDeltas[v] += localDeltaMove;
        }
    }

    private Dictionary<int, float> CalculateProportionalWeights(Vector3[] clusterPositions, float radius, FalloffType falloff, bool connectedOnly)
    {
        var result = new Dictionary<int, float>();
        if (_selectedClusters.Count == 0 || clusterPositions == null) return result;
        if (radius <= 1e-6f)
        {
            foreach (int c in _selectedClusters) result[c] = 1f;
            return result;
        }

        if (!connectedOnly)
        {
            // 選択クラスタ群への最近接ユークリッド距離による減衰（AABB + 空間ハッシュ高速化）
            Vector3 minB = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 maxB = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            var selectedPosList = new List<Vector3>(_selectedClusters.Count);

            foreach (int c in _selectedClusters)
            {
                result[c] = 1f;
                Vector3 p = clusterPositions[c];
                selectedPosList.Add(p);
                if (p.x < minB.x) minB.x = p.x;
                if (p.y < minB.y) minB.y = p.y;
                if (p.z < minB.z) minB.z = p.z;
                if (p.x > maxB.x) maxB.x = p.x;
                if (p.y > maxB.y) maxB.y = p.y;
                if (p.z > maxB.z) maxB.z = p.z;
            }

            minB -= Vector3.one * radius;
            maxB += Vector3.one * radius;
            float radiusSq = radius * radius;

            // 選択クラスタ数が多い場合はセル幅=radius の空間グリッドで O(1) 近傍探索
            Dictionary<(int, int, int), List<Vector3>> grid = null;
            float invCell = 1f / radius;
            if (selectedPosList.Count > 64)
            {
                grid = new Dictionary<(int, int, int), List<Vector3>>();
                for (int i = 0; i < selectedPosList.Count; i++)
                {
                    Vector3 p = selectedPosList[i];
                    var cell = (Mathf.FloorToInt(p.x * invCell), Mathf.FloorToInt(p.y * invCell), Mathf.FloorToInt(p.z * invCell));
                    if (!grid.TryGetValue(cell, out var list))
                    {
                        list = new List<Vector3>();
                        grid[cell] = list;
                    }
                    list.Add(p);
                }
            }

            for (int c = 0; c < clusterPositions.Length; c++)
            {
                if (_selectedClusters.Contains(c)) continue;

                Vector3 wp = clusterPositions[c];
                if (wp.x < minB.x || wp.x > maxB.x || wp.y < minB.y || wp.y > maxB.y || wp.z < minB.z || wp.z > maxB.z)
                    continue;

                float minDistSq = radiusSq;
                if (grid != null)
                {
                    int cx = Mathf.FloorToInt(wp.x * invCell);
                    int cy = Mathf.FloorToInt(wp.y * invCell);
                    int cz = Mathf.FloorToInt(wp.z * invCell);
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        for (int dy = -1; dy <= 1; dy++)
                        {
                            for (int dz = -1; dz <= 1; dz++)
                            {
                                if (!grid.TryGetValue((cx + dx, cy + dy, cz + dz), out var list)) continue;
                                for (int i = 0; i < list.Count; i++)
                                {
                                    float dSq = (wp - list[i]).sqrMagnitude;
                                    if (dSq < minDistSq) minDistSq = dSq;
                                }
                            }
                        }
                    }
                }
                else
                {
                    for (int i = 0; i < selectedPosList.Count; i++)
                    {
                        float dSq = (wp - selectedPosList[i]).sqrMagnitude;
                        if (dSq < minDistSq) minDistSq = dSq;
                    }
                }

                if (minDistSq < radiusSq)
                {
                    result[c] = EvaluateFalloff(Mathf.Sqrt(minDistSq) / radius, falloff);
                }
            }
        }
        else
        {
            // トポロジー（エッジ接続）距離による Dijkstra 測地線減衰
            var distMap = new Dictionary<int, float>();
            var pq = new SortedSet<(float dist, int cluster)>(Comparer<(float, int)>.Create((a, b) => a.Item1 != b.Item1 ? a.Item1.CompareTo(b.Item1) : a.Item2.CompareTo(b.Item2)));

            foreach (int c in _selectedClusters)
            {
                distMap[c] = 0f;
                pq.Add((0f, c));
                result[c] = 1f;
            }

            while (pq.Count > 0)
            {
                var current = pq.Min;
                pq.Remove(current);

                float d = current.dist;
                int u = current.cluster;

                if (d >= radius) continue;

                Vector3 uPos = clusterPositions[u];

                foreach (int v in _topology.ClusterNeighbors[u])
                {
                    Vector3 vPos = clusterPositions[v];
                    float edgeLen = Vector3.Distance(uPos, vPos);
                    float newDist = d + edgeLen;

                    if (newDist < radius)
                    {
                        if (!distMap.TryGetValue(v, out float oldDist) || newDist < oldDist)
                        {
                            if (oldDist > 0f) pq.Remove((oldDist, v));
                            distMap[v] = newDist;
                            pq.Add((newDist, v));
                            result[v] = EvaluateFalloff(newDist / radius, falloff);
                        }
                    }
                }
            }
        }

        return result;
    }

    private static float EvaluateFalloff(float t, FalloffType type)
    {
        t = Mathf.Clamp01(t);
        switch (type)
        {
            case FalloffType.Smooth:
                return (1f - t * t) * (1f - t * t);
            case FalloffType.Sphere:
                return Mathf.Sqrt(Mathf.Max(0f, 1f - t * t));
            case FalloffType.Root:
                return Mathf.Sqrt(Mathf.Max(0f, 1f - t));
            case FalloffType.Sharp:
                return (1f - t) * (1f - t);
            case FalloffType.Linear:
                return 1f - t;
            case FalloffType.Constant:
                return 1f;
            default:
                return 1f - t;
        }
    }

    // ─────────────────────────────────────────────────────────
    //  クイック変形（法線押し出し・スムーズ・リセット）
    // ─────────────────────────────────────────────────────────

    private void PushSelectedAlongNormals(float amount)
    {
        if (_selectedClusters.Count == 0 || _skinning == null || _topology == null) return;
        Undo.RecordObject(this, "Push Along Normals");

        var moves = new Dictionary<int, (Vector3 rawWorldMove, float weight)>(_selectedClusters.Count);
        foreach (int c in _selectedClusters)
        {
            Vector3 wn = _skinning.GetClusterWorldNormal(c);
            moves[c] = (wn * amount, 1f);
        }

        ApplyClusterWorldMovesWithMirror(moves);
        SetUnsavedEdits(true);
        ApplyPreviewMesh();
    }

    private void SmoothSelectedDeltas(float strength)
    {
        if (_selectedClusters.Count == 0 || _topology == null || _localDeltas == null) return;
        Undo.RecordObject(this, "Smooth Deltas");

        var newDeltas = (Vector3[])_localDeltas.Clone();
        var targets = new HashSet<int>(_selectedClusters);

        if (_xMirror)
        {
            foreach (int c in _selectedClusters)
            {
                if (_topology.ClusterMirrorMap.TryGetValue(c, out int m))
                    targets.Add(m);
            }
        }

        foreach (int c in targets)
        {
            var neighbors = _topology.ClusterNeighbors[c];
            if (neighbors.Count == 0) continue;

            Vector3 avgDelta = Vector3.zero;
            foreach (int nc in neighbors)
            {
                int firstV = _topology.Clusters[nc][0];
                avgDelta += _localDeltas[firstV];
            }
            avgDelta /= neighbors.Count;

            bool isCenter = _xMirror && _topology.ClusterMirrorMap.TryGetValue(c, out int mId) && mId == c;
            foreach (int v in _topology.Clusters[c])
            {
                Vector3 smoothed = Vector3.Lerp(_localDeltas[v], avgDelta, strength);
                if (isCenter) smoothed.x = 0f;
                newDeltas[v] = smoothed;
            }
        }

        _localDeltas = newDeltas;
        SetUnsavedEdits(true);
        ApplyPreviewMesh();
    }

    private void ResetSelectedDeltas()
    {
        if (_selectedClusters.Count == 0 || _localDeltas == null || _topology == null) return;
        Undo.RecordObject(this, "Reset Selected Deltas");

        foreach (int c in _selectedClusters)
        {
            foreach (int v in _topology.Clusters[c])
            {
                _localDeltas[v] = Vector3.zero;
                if (_loadedSourceNormalDeltas != null && v < _loadedSourceNormalDeltas.Length) _loadedSourceNormalDeltas[v] = Vector3.zero;
                if (_loadedSourceTangentDeltas != null && v < _loadedSourceTangentDeltas.Length) _loadedSourceTangentDeltas[v] = Vector3.zero;
            }
            if (_xMirror && _topology.ClusterMirrorMap.TryGetValue(c, out int m))
            {
                foreach (int mv in _topology.Clusters[m])
                {
                    _localDeltas[mv] = Vector3.zero;
                    if (_loadedSourceNormalDeltas != null && mv < _loadedSourceNormalDeltas.Length) _loadedSourceNormalDeltas[mv] = Vector3.zero;
                    if (_loadedSourceTangentDeltas != null && mv < _loadedSourceTangentDeltas.Length) _loadedSourceTangentDeltas[mv] = Vector3.zero;
                }
            }
        }

        SyncUnsavedState();
        ApplyPreviewMesh();
    }

    private void ResetAllDeltas(bool recordUndo = true)
    {
        if (_localDeltas == null) return;
        if (recordUndo) Undo.RecordObject(this, "Reset All Deltas");
        Array.Clear(_localDeltas, 0, _localDeltas.Length);
        if (_loadedSourceNormalDeltas != null) Array.Clear(_loadedSourceNormalDeltas, 0, _loadedSourceNormalDeltas.Length);
        if (_loadedSourceTangentDeltas != null) Array.Clear(_loadedSourceTangentDeltas, 0, _loadedSourceTangentDeltas.Length);
        SetUnsavedEdits(false);
        ApplyPreviewMesh();
    }

    // ─────────────────────────────────────────────────────────
    //  選択ヘルパー
    // ─────────────────────────────────────────────────────────

    private void SelectAll()
    {
        if (_topology == null) return;
        Undo.RecordObject(this, "Select All");
        _selectedClusters.Clear();
        for (int i = 0; i < _topology.ClusterCount; i++) _selectedClusters.Add(i);
        SyncSelectionToStorage();
        SceneView.RepaintAll();
        Repaint();
    }

    private void ClearSelection()
    {
        if (_selectedClusters.Count == 0) return;
        Undo.RecordObject(this, "Clear Selection");
        _selectedClusters.Clear();
        SyncSelectionToStorage();
        SceneView.RepaintAll();
        Repaint();
    }

    private void InvertSelection()
    {
        if (_topology == null) return;
        Undo.RecordObject(this, "Invert Selection");
        for (int i = 0; i < _topology.ClusterCount; i++)
        {
            if (!_selectedClusters.Remove(i))
                _selectedClusters.Add(i);
        }
        SyncSelectionToStorage();
        SceneView.RepaintAll();
        Repaint();
    }

    private void GrowSelection()
    {
        if (_topology == null || _selectedClusters.Count == 0) return;
        Undo.RecordObject(this, "Grow Selection");
        var next = new HashSet<int>(_selectedClusters);
        foreach (int c in _selectedClusters)
        {
            foreach (int n in _topology.ClusterNeighbors[c])
                next.Add(n);
        }
        _selectedClusters.Clear();
        _selectedClusters.UnionWith(next);
        SyncSelectionToStorage();
        SceneView.RepaintAll();
        Repaint();
    }

    private void ShrinkSelection()
    {
        if (_topology == null || _selectedClusters.Count == 0) return;
        Undo.RecordObject(this, "Shrink Selection");
        var next = new HashSet<int>(_selectedClusters);
        foreach (int c in _selectedClusters)
        {
            foreach (int n in _topology.ClusterNeighbors[c])
            {
                if (!_selectedClusters.Contains(n))
                {
                    next.Remove(c);
                    break;
                }
            }
        }
        _selectedClusters.Clear();
        _selectedClusters.UnionWith(next);
        SyncSelectionToStorage();
        SceneView.RepaintAll();
        Repaint();
    }

    private void SelectIslandByCluster(int clusterId, bool removeMode)
    {
        if (_topology == null || clusterId < 0 || clusterId >= _topology.ClusterToIsland.Length) return;
        Undo.RecordObject(this, "Select Island");
        int islandId = _topology.ClusterToIsland[clusterId];
        var island = _topology.Islands[islandId];
        if (removeMode)
            _selectedClusters.ExceptWith(island);
        else
            _selectedClusters.UnionWith(island);
        SyncSelectionToStorage();
        SceneView.RepaintAll();
        Repaint();
    }

    private int CountSelectedVertices()
    {
        if (_topology == null) return 0;
        int count = 0;
        foreach (int c in _selectedClusters)
        {
            if (c >= 0 && c < _topology.ClusterCount)
                count += _topology.Clusters[c].Length;
        }
        return count;
    }

    private Vector3 GetSelectionPivotPosition()
    {
        if (_selectedClusters.Count == 0 || _skinning == null)
            return _activeSMR != null ? _activeSMR.transform.position : Vector3.zero;

        Vector3 sum = Vector3.zero;
        int count = 0;
        foreach (int c in _selectedClusters)
        {
            if (c >= 0 && c < _topology.ClusterCount)
            {
                sum += _skinning.GetClusterWorldPosition(c);
                count++;
            }
        }
        return count > 0 ? sum / count : (_activeSMR != null ? _activeSMR.transform.position : Vector3.zero);
    }

    private Quaternion GetSelectionPivotRotation(Vector3 pivotPos)
    {
        if (_pivotSpace == PivotSpace.Local && _activeSMR != null)
            return _activeSMR.transform.rotation;

        if (_pivotSpace == PivotSpace.Normal && _selectedClusters.Count > 0 && _skinning != null)
        {
            Vector3 avgNormal = Vector3.zero;
            foreach (int c in _selectedClusters)
            {
                if (c >= 0 && c < _topology.ClusterCount)
                    avgNormal += _skinning.GetClusterWorldNormal(c);
            }
            if (avgNormal.sqrMagnitude > 1e-6f)
                return Quaternion.FromToRotation(Vector3.up, avgNormal.normalized);
        }

        return Quaternion.identity;
    }

    private static Rect GetScreenRect(Vector2 p1, Vector2 p2)
    {
        return Rect.MinMaxRect(Mathf.Min(p1.x, p2.x), Mathf.Min(p1.y, p2.y), Mathf.Max(p1.x, p2.x), Mathf.Max(p1.y, p2.y));
    }

    private bool HasAnyDeltas()
    {
        if (_localDeltas == null) return false;
        for (int i = 0; i < _localDeltas.Length; i++)
        {
            if (_localDeltas[i].sqrMagnitude > 1e-10f) return true;
        }
        return false;
    }

    // ─────────────────────────────────────────────────────────
    //  SceneView GL オーバーレイ描画
    // ─────────────────────────────────────────────────────────

    private bool EnsureOverlayMaterials()
    {
        if (_overlayZTestMat == null)
        {
            Shader shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null) return false;
            _overlayZTestMat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            _overlayZTestMat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            _overlayZTestMat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            _overlayZTestMat.SetInt("_Cull", (int)CullMode.Off);
            _overlayZTestMat.SetInt("_ZWrite", 0);
            _overlayZTestMat.SetInt("_ZTest", (int)CompareFunction.LessEqual);
        }

        if (_overlayAlwaysMat == null)
        {
            Shader shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null) return false;
            _overlayAlwaysMat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            _overlayAlwaysMat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            _overlayAlwaysMat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            _overlayAlwaysMat.SetInt("_Cull", (int)CullMode.Off);
            _overlayAlwaysMat.SetInt("_ZWrite", 0);
            _overlayAlwaysMat.SetInt("_ZTest", (int)CompareFunction.Always);
        }

        return _overlayZTestMat != null && _overlayAlwaysMat != null;
    }

    private void CleanupOverlayMaterials()
    {
        if (_overlayZTestMat != null)
        {
            DestroyImmediate(_overlayZTestMat);
            _overlayZTestMat = null;
        }
        if (_overlayAlwaysMat != null)
        {
            DestroyImmediate(_overlayAlwaysMat);
            _overlayAlwaysMat = null;
        }
    }

    private void DrawSceneOverlays()
    {
        if (!EnsureOverlayMaterials()) return;

        // 1. ワイヤーフレーム
        _overlayZTestMat.SetPass(0);
        GL.PushMatrix();
        GL.Begin(GL.LINES);
        GL.Color(new Color(0.7f, 0.7f, 0.7f, 0.22f));

        var tris = _topology.Triangles;
        for (int t = 0; t < tris.Length; t++)
        {
            var tri = tris[t];
            Vector3 p0 = _skinning.GetVertexWorldPosition(tri.V0);
            Vector3 p1 = _skinning.GetVertexWorldPosition(tri.V1);
            Vector3 p2 = _skinning.GetVertexWorldPosition(tri.V2);

            GL.Vertex(p0); GL.Vertex(p1);
            GL.Vertex(p1); GL.Vertex(p2);
            GL.Vertex(p2); GL.Vertex(p0);
        }
        GL.End();
        GL.PopMatrix();

        // 2. 選択頂点（オレンジ色）＆ X軸ミラー連動プレビュー頂点（シアン色）
        if (_selectedClusters.Count > 0)
        {
            _overlayAlwaysMat.SetPass(0);
            GL.PushMatrix();
            GL.Begin(GL.LINES);
            GL.Color(new Color(1.0f, 0.45f, 0.1f, 0.95f));

            foreach (int c in _selectedClusters)
            {
                if (c < 0 || c >= _topology.ClusterCount) continue;
                Vector3 p = _skinning.GetClusterWorldPosition(c);
                float s = Mathf.Clamp(HandleUtility.GetHandleSize(p) * 0.025f, 0.001f, 0.02f);
                GL.Vertex(p - Vector3.right * s); GL.Vertex(p + Vector3.right * s);
                GL.Vertex(p - Vector3.up * s); GL.Vertex(p + Vector3.up * s);
                GL.Vertex(p - Vector3.forward * s); GL.Vertex(p + Vector3.forward * s);
            }

            if (_xMirror)
            {
                GL.Color(new Color(0.2f, 0.85f, 1.0f, 0.75f));
                foreach (int c in _selectedClusters)
                {
                    if (_topology.ClusterMirrorMap.TryGetValue(c, out int m) && m != c && !_selectedClusters.Contains(m))
                    {
                        Vector3 mp = _skinning.GetClusterWorldPosition(m);
                        float ms = Mathf.Clamp(HandleUtility.GetHandleSize(mp) * 0.022f, 0.001f, 0.018f);
                        GL.Vertex(mp - Vector3.right * ms); GL.Vertex(mp + Vector3.right * ms);
                        GL.Vertex(mp - Vector3.up * ms); GL.Vertex(mp + Vector3.up * ms);
                        GL.Vertex(mp - Vector3.forward * ms); GL.Vertex(mp + Vector3.forward * ms);
                    }
                }
            }

            GL.End();
            GL.PopMatrix();
        }

        // 3. ホバー中のクラスタ（黄色）
        if (_hoveredClusterId >= 0 && _hoveredClusterId < _topology.ClusterCount)
        {
            _overlayAlwaysMat.SetPass(0);
            GL.PushMatrix();
            GL.Begin(GL.LINES);
            GL.Color(new Color(1.0f, 0.92f, 0.15f, 1.0f));
            Vector3 hp = _skinning.GetClusterWorldPosition(_hoveredClusterId);
            float hs = Mathf.Clamp(HandleUtility.GetHandleSize(hp) * 0.04f, 0.002f, 0.03f);
            GL.Vertex(hp - Vector3.right * hs); GL.Vertex(hp + Vector3.right * hs);
            GL.Vertex(hp - Vector3.up * hs); GL.Vertex(hp + Vector3.up * hs);
            GL.Vertex(hp - Vector3.forward * hs); GL.Vertex(hp + Vector3.forward * hs);
            GL.End();
            GL.PopMatrix();
        }

        Camera cam = SceneView.currentDrawingSceneView?.camera;
        Vector3 camNormal = cam != null ? cam.transform.forward : Vector3.up;

        // 4a. ブラシ範囲円（プロポーショナル編集のON/OFFに関わらずブラシツール時は常に表示）
        if (IsBrushTool(_transformTool))
        {
            if (_isBrushDragging || _hasHoveredHitPoint)
            {
                Vector3 center = _isBrushDragging ? _brushCurrentPoint : _hoveredHitPoint;
                Handles.color = _isBrushDragging ? new Color(0.25f, 0.9f, 1f, 0.85f) : new Color(0.25f, 0.9f, 1f, 0.55f);
                Handles.DrawWireDisc(center, camNormal, _brushRadius);
            }
        }
        // 4b. プロポーショナル編集の範囲円（選択中かつギズモツール時に常時プレビュー表示）
        else if (_proportionalEditing && _selectedClusters.Count > 0)
        {
            Vector3 center = _isManipulatingGizmo
                ? (_transformTool == TransformTool.GizmoMove ? _dragCurrentWorldPos : _dragStartWorldPos)
                : GetSelectionPivotPosition();
            Handles.color = _isManipulatingGizmo ? new Color(1f, 1f, 1f, 0.70f) : new Color(1f, 1f, 1f, 0.35f);
            Handles.DrawWireDisc(center, camNormal, _proportionalRadius);
        }

        // 5. ボックス選択枠の描画
        if (_isBoxSelecting)
        {
            Handles.BeginGUI();
            Rect r = GetScreenRect(_boxSelectStartPos, _boxSelectCurrentPos);
            EditorGUI.DrawRect(r, new Color(0.2f, 0.6f, 1f, 0.18f));
            Handles.color = new Color(0.3f, 0.7f, 1f, 0.85f);
            Handles.DrawSolidRectangleWithOutline(r, Color.clear, new Color(0.3f, 0.7f, 1f, 0.85f));
            Handles.EndGUI();
        }

        // 6. サークルブラシ枠の描画
        if (!IsBrushTool(_transformTool) && _selectionTool == SelectionTool.CircleBrush && !_isManipulatingGizmo)
        {
            Handles.BeginGUI();
            Vector2 m = Event.current.mousePosition;
            Handles.color = new Color(0.3f, 0.8f, 1f, 0.75f);
            Handles.DrawWireDisc(m, Vector3.forward, _circleSelectRadiusPx);
            Handles.EndGUI();
        }
    }

    // ─────────────────────────────────────────────────────────
    //  .mesh アセット保存処理
    // ─────────────────────────────────────────────────────────

    private static bool IsAssetsPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        string norm = path.Replace('\\', '/');
        return norm.Equals("Assets", StringComparison.OrdinalIgnoreCase) ||
               norm.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase);
    }

    private string ResolveSaveFolder()
    {
        if (!string.IsNullOrEmpty(_saveFolderPath) && IsAssetsPath(_saveFolderPath))
            return _saveFolderPath.Replace('\\', '/').TrimEnd('/');

        if (_originalSharedMesh != null)
        {
            string p = AssetDatabase.GetAssetPath(_originalSharedMesh);
            if (IsAssetsPath(p))
            {
                string dir = Path.GetDirectoryName(p)?.Replace('\\', '/');
                if (IsAssetsPath(dir)) return dir;
            }
        }
        return DEFAULT_SAVE_DIR;
    }

    private bool BakeAndSaveMesh()
    {
        if (_activeSMR == null || _originalSharedMesh == null || !_isMeshReadable)
        {
            SetStatus("保存対象の SkinnedMeshRenderer または読み取り可能な Mesh が見つかりません。", MessageType.Error);
            return false;
        }

        if (_isTargetPersistentAsset || IsPersistentOrNonSceneSMR(_activeSMR))
        {
            SetStatus("Project 上の Prefab アセットは直接編集・保存できません。シーン上のオブジェクトまたは Prefab モードで実行してください。", MessageType.Error);
            return false;
        }

        if (!HasAnyDeltas())
        {
            SetStatus("変形デルタが空のため保存できません。", MessageType.Warning);
            return false;
        }

        string targetShapeName = _newShapeName != null ? _newShapeName.Trim() : "";
        if (string.IsNullOrWhiteSpace(targetShapeName))
        {
            SetStatus("新規 BlendShape 名を入力してください。", MessageType.Warning);
            return false;
        }

        // 同名 BlendShape がある場合は上書き確認
        int existingIdx = _originalSharedMesh.GetBlendShapeIndex(targetShapeName);
        if (existingIdx >= 0)
        {
            int existingFrames = _originalSharedMesh.GetBlendShapeFrameCount(existingIdx);
            string frameNote = existingFrames > 1
                ? $"\n（元のシェイプは {existingFrames} フレーム構成ですが、上書き後は単一 100% フレームになります）"
                : "";
            bool proceed = EditorUtility.DisplayDialog(
                "既存 BlendShape の上書き確認",
                $"新規 .mesh 内で既存の BlendShape「{targetShapeName}」を新しい変形で上書きしますか？{frameNote}\n※元の .mesh アセット自体は変更されません。",
                "上書きして保存",
                "キャンセル");
            if (!proceed) return false;
        }

        bool wasEditMode = _editModeActive;
        CancelActiveInteractions();
        // プレビューを一旦解除して元メッシュ状態に戻す（Undo 記録時に元メッシュを保持するため）
        StopPreviewAndRestore();

        Mesh newMesh = null;
        try
        {
            Mesh srcMesh = _originalSharedMesh;
            int vc = srcMesh.vertexCount;
            if (_localDeltas == null || _localDeltas.Length != vc)
                throw new InvalidOperationException("デルタ配列のサイズがメッシュの頂点数と一致しません。");

            // 新規メッシュインスタンスを作成
            newMesh = new Mesh
            {
                indexFormat = vc >= 65536 ? IndexFormat.UInt32 : srcMesh.indexFormat
            };

            // 全頂点属性・BoneWeights・UV・サブメッシュを完全コピー
            CopyMeshBaseAttributes(srcMesh, newMesh);

            // 頂点・法線・接線デルタの計算
            var dV = new Vector3[vc];
            var dN = new Vector3[vc];
            var dT = new Vector3[vc];
            for (int i = 0; i < vc; i++)
            {
                Vector3 d = _localDeltas[i];
                if (float.IsNaN(d.x) || float.IsNaN(d.y) || float.IsNaN(d.z) ||
                    float.IsInfinity(d.x) || float.IsInfinity(d.y) || float.IsInfinity(d.z))
                {
                    d = Vector3.zero;
                }
                dV[i] = d;
            }

            if (_recalculateNormals)
            {
                // 元メッシュの再計算法線と変形後の再計算法線の回転差分から、
                // 未変形領域のカスタム法線（アニメ顔法線等）を破壊せずに法線・接線デルタを算出する
                Vector3[] baseVerts = _cachedBaseVertices != null && _cachedBaseVertices.Length == vc
                    ? _cachedBaseVertices
                    : srcMesh.vertices;
                Vector3[] posedVerts = new Vector3[vc];
                for (int i = 0; i < vc; i++)
                    posedVerts[i] = baseVerts[i] + dV[i];

                if (_cachedBaseRecalcNormals == null || _cachedBaseRecalcNormals.Length != vc)
                    _cachedBaseRecalcNormals = ComputeRecalculatedNormalsForVertices(srcMesh, baseVerts);

                Vector3[] recalcBase = _cachedBaseRecalcNormals;
                Vector3[] recalcPosed = ComputeRecalculatedNormalsForVertices(srcMesh, posedVerts);
                Vector3[] baseNormals = srcMesh.normals;
                Vector4[] baseTangents = srcMesh.tangents;

                bool hasBaseNormals = baseNormals != null && baseNormals.Length == vc;
                bool hasBaseTangents = baseTangents != null && baseTangents.Length == vc;

                if (recalcBase != null && recalcPosed != null && recalcBase.Length == vc && recalcPosed.Length == vc)
                {
                    for (int i = 0; i < vc; i++)
                    {
                        Vector3 n0 = recalcBase[i];
                        Vector3 n1 = recalcPosed[i];
                        if ((n1 - n0).sqrMagnitude <= 1e-10f)
                            continue; // 周囲の面が変形していない頂点は元法線・接線を100%保持

                        if (n0.sqrMagnitude > 1e-10f && n1.sqrMagnitude > 1e-10f)
                        {
                            Quaternion deltaRot = Quaternion.FromToRotation(n0.normalized, n1.normalized);
                            if (hasBaseNormals && baseNormals[i].sqrMagnitude > 1e-10f)
                            {
                                Vector3 rotatedN = (deltaRot * baseNormals[i]).normalized;
                                dN[i] = rotatedN - baseNormals[i];
                            }
                            else
                            {
                                dN[i] = n1 - n0;
                            }

                            if (hasBaseTangents)
                            {
                                Vector3 bt = new Vector3(baseTangents[i].x, baseTangents[i].y, baseTangents[i].z);
                                if (bt.sqrMagnitude > 1e-10f)
                                {
                                    dT[i] = (deltaRot * bt) - bt;
                                }
                            }
                        }
                        else
                        {
                            dN[i] = n1 - n0;
                        }
                    }
                }
            }
            else if (_baseShapeMode == BaseShapeMode.ModifyExistingShape)
            {
                // 法線再計算OFFかつ既存シェイプ修正時は、元シェイプの法線・接線デルタを維持
                if (_loadedSourceNormalDeltas != null && _loadedSourceNormalDeltas.Length == vc)
                    Array.Copy(_loadedSourceNormalDeltas, dN, vc);
                if (_loadedSourceTangentDeltas != null && _loadedSourceTangentDeltas.Length == vc)
                    Array.Copy(_loadedSourceTangentDeltas, dT, vc);
            }

            // 既存 BlendShape をすべてコピー（Unity 仕様に合わせて Ordinal で一致判定し重複フレーム衝突を防止）
            bool overwritten = false;
            var addedShapeNames = new HashSet<string>(StringComparer.Ordinal);
            var fV = new Vector3[vc];
            var fN = new Vector3[vc];
            var fTan = new Vector3[vc];

            for (int bi = 0; bi < srcMesh.blendShapeCount; bi++)
            {
                string shapeName = srcMesh.GetBlendShapeName(bi);
                int frameCount = srcMesh.GetBlendShapeFrameCount(bi);

                if (shapeName.Equals(targetShapeName, StringComparison.Ordinal))
                {
                    if (addedShapeNames.Add(targetShapeName))
                    {
                        newMesh.AddBlendShapeFrame(targetShapeName, 100f, dV, dN, dT);
                        overwritten = true;
                    }
                    continue;
                }

                if (!addedShapeNames.Add(shapeName))
                    continue;

                var addedWeights = new HashSet<float>();
                for (int fi = 0; fi < frameCount; fi++)
                {
                    float fw = srcMesh.GetBlendShapeFrameWeight(bi, fi);
                    if (!addedWeights.Add(fw)) continue;
                    srcMesh.GetBlendShapeFrameVertices(bi, fi, fV, fN, fTan);
                    newMesh.AddBlendShapeFrame(shapeName, fw, fV, fN, fTan);
                }
            }

            if (!overwritten && addedShapeNames.Add(targetShapeName))
            {
                // 新規シェイプとして追加
                newMesh.AddBlendShapeFrame(targetShapeName, 100f, dV, dN, dT);
            }

            newMesh.RecalculateBounds();

            // 保存先ファイルパスを生成
            string saveDir = ResolveSaveFolder();
            if (!IsAssetsPath(saveDir))
                saveDir = DEFAULT_SAVE_DIR;
            EnsureFolderExists(saveDir);

            string baseName = SanitizeFileName(StripSuffixMarker(srcMesh.name, ASSET_SUFFIX_MARKER));
            string assetPath = GenerateUniqueAssetPath(saveDir, baseName, ASSET_SUFFIX_MARKER, ".mesh");

            newMesh.name = Path.GetFileNameWithoutExtension(assetPath);
            AssetDatabase.CreateAsset(newMesh, assetPath);
            AssetDatabase.SaveAssets();

            var savedMesh = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            if (savedMesh == null)
                throw new IOException($"生成した .mesh アセットを読み込めませんでした: {assetPath}");

            // 適用処理
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Bake Blendshape Mesh");
            int undoGroup = Undo.GetCurrentGroup();

            SkinnedMeshRenderer nextActiveSmr = _activeSMR;

            if (_applyMode == ApplyMode.ReplaceInPlace)
            {
                Undo.RecordObject(_activeSMR, "Assign Edited Mesh");
                _activeSMR.sharedMesh = savedMesh;
                if (_autoSetWeightAfterSave)
                {
                    int newShapeIdx = savedMesh.GetBlendShapeIndex(targetShapeName);
                    if (newShapeIdx >= 0)
                        _activeSMR.SetBlendShapeWeight(newShapeIdx, 100f);
                }
                PrefabUtility.RecordPrefabInstancePropertyModifications(_activeSMR);
                EditorUtility.SetDirty(_activeSMR);
            }
            else if (_applyMode == ApplyMode.DuplicateObject)
            {
                GameObject srcGo = _activeSMR.gameObject;
                GameObject dupGo = Instantiate(srcGo, srcGo.transform.parent);
                dupGo.name = srcGo.name + "_Edited";
                Undo.RegisterCreatedObjectUndo(dupGo, "Create Duplicated Mesh Object");
                dupGo.transform.SetSiblingIndex(srcGo.transform.GetSiblingIndex() + 1);

                var dupSmr = dupGo.GetComponent<SkinnedMeshRenderer>();
                if (dupSmr != null)
                {
                    dupSmr.sharedMesh = savedMesh;
                    if (_autoSetWeightAfterSave)
                    {
                        int newShapeIdx = savedMesh.GetBlendShapeIndex(targetShapeName);
                        if (newShapeIdx >= 0)
                            dupSmr.SetBlendShapeWeight(newShapeIdx, 100f);
                    }
                    EditorUtility.SetDirty(dupSmr);
                    nextActiveSmr = dupSmr;
                }

                Undo.RecordObject(srcGo, "Deactivate Source Object");
                srcGo.SetActive(false);
                PrefabUtility.RecordPrefabInstancePropertyModifications(srcGo);
            }

            Undo.CollapseUndoOperations(undoGroup);

            // 編集モードを終了してコンテキストを再構築
            _editModeActive = false;
            SetUnsavedEdits(false);
            if (_applyMode == ApplyMode.DuplicateObject && nextActiveSmr != _activeSMR)
            {
                _activeSMR = nextActiveSmr;
                if (_targetRootOrGo != null)
                    RefreshCandidateSMRs(_targetRootOrGo);
            }
            RebuildContext(preserveDeltas: false);

            EditorGUIUtility.PingObject(savedMesh);
            string actionVerb = overwritten ? "上書き更新" : "追加";
            SetStatus($"保存完了！新しい .mesh アセットを生成しました: {assetPath} （BlendShape「{targetShapeName}」を{actionVerb}）", MessageType.Info);
            return true;
        }
        catch (Exception ex)
        {
            if (newMesh != null && string.IsNullOrEmpty(AssetDatabase.GetAssetPath(newMesh)))
            {
                DestroyImmediate(newMesh);
            }
            if (wasEditMode && _activeSMR != null && _originalSharedMesh != null)
            {
                _editModeActive = true;
                SuppressSourceShapeWeightIfNeeded();
                HideUnityTools();
                ApplyPreviewMesh();
            }
            Debug.LogException(ex);
            SetStatus($"保存中にエラーが発生しました: {ex.Message}", MessageType.Error);
            return false;
        }
    }

    private static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "EditedMesh";
        char[] invalid = Path.GetInvalidFileNameChars();
        var chars = name.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (Array.IndexOf(invalid, chars[i]) >= 0 || chars[i] == '/' || chars[i] == '\\')
                chars[i] = '_';
        }
        string cleaned = new string(chars).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "EditedMesh" : cleaned;
    }

    private static string StripSuffixMarker(string name, string marker)
    {
        if (string.IsNullOrEmpty(name)) return "EditedMesh";
        int idx = name.LastIndexOf(marker, StringComparison.Ordinal);
        if (idx > 0) return name.Substring(0, idx);
        return name;
    }

    private static string GenerateUniqueAssetPath(string folderPath, string baseName, string suffixMarker, string ext)
    {
        folderPath = folderPath.Replace('\\', '/').TrimEnd('/');
        for (int i = 0; i < 1000; i++)
        {
            string candidate = $"{folderPath}/{baseName}{suffixMarker}{i:000}{ext}";
            if (AssetDatabase.LoadMainAssetAtPath(candidate) == null && !File.Exists(candidate))
                return candidate;
        }
        return AssetDatabase.GenerateUniqueAssetPath($"{folderPath}/{baseName}{suffixMarker}999{ext}");
    }

    private static void EnsureFolderExists(string folderPath)
    {
        string norm = folderPath.Replace('\\', '/').TrimEnd('/');
        if (!IsAssetsPath(norm)) return;
        if (AssetDatabase.IsValidFolder(norm)) return;

        string[] parts = norm.Split('/');
        if (parts.Length == 0 || !parts[0].Equals("Assets", StringComparison.OrdinalIgnoreCase)) return;

        string current = "Assets";
        for (int i = 1; i < parts.Length; i++)
        {
            if (string.IsNullOrEmpty(parts[i])) continue;
            string next = current + "/" + parts[i];
            if (!AssetDatabase.IsValidFolder(next))
            {
                AssetDatabase.CreateFolder(current, parts[i]);
            }
            current = next;
        }
    }

    private void SetStatus(string msg, MessageType type)
    {
        _statusMessage = msg;
        _statusType = type;
        Repaint();
    }
}

// ─────────────────────────────────────────────────────────────
//  トポロジー解析クラス（クラスタリング・隣接・アイランド・Xミラー）
// ─────────────────────────────────────────────────────────────

public class BSEditTopology
{
    public struct Triangle
    {
        public int V0;
        public int V1;
        public int V2;
        public int SubMesh;
    }

    public Mesh SourceMesh { get; private set; }
    public int VertexCount { get; private set; }
    public Triangle[] Triangles { get; private set; } = Array.Empty<Triangle>();

    public int ClusterCount => Clusters.Count;
    public List<int[]> Clusters { get; private set; } = new List<int[]>();
    public int[] VertexToCluster { get; private set; } = Array.Empty<int>();
    public List<HashSet<int>> ClusterNeighbors { get; private set; } = new List<HashSet<int>>();

    public List<HashSet<int>> Islands { get; private set; } = new List<HashSet<int>>();
    public int[] ClusterToIsland { get; private set; } = Array.Empty<int>();

    public Dictionary<int, int> ClusterMirrorMap { get; private set; } = new Dictionary<int, int>();

    public BSEditTopology(Mesh mesh)
    {
        SourceMesh = mesh;
        VertexCount = mesh != null ? mesh.vertexCount : 0;
    }

    private static bool IsFiniteVector(Vector3 v)
    {
        return !float.IsNaN(v.x) && !float.IsNaN(v.y) && !float.IsNaN(v.z) &&
               !float.IsInfinity(v.x) && !float.IsInfinity(v.y) && !float.IsInfinity(v.z);
    }

    private static int FindRoot(int[] parent, int x)
    {
        while (parent[x] != x)
        {
            parent[x] = parent[parent[x]];
            x = parent[x];
        }
        return x;
    }

    private static void Union(int[] parent, int a, int b)
    {
        int ra = FindRoot(parent, a);
        int rb = FindRoot(parent, b);
        if (ra != rb)
        {
            if (ra < rb) parent[rb] = ra;
            else parent[ra] = rb;
        }
    }

    public void BuildTopology(bool weldCoincident, float mirrorThreshold)
    {
        Clusters.Clear();
        ClusterNeighbors.Clear();
        Islands.Clear();
        ClusterMirrorMap.Clear();

        if (SourceMesh == null || VertexCount == 0 || !SourceMesh.isReadable)
        {
            VertexToCluster = Array.Empty<int>();
            Triangles = Array.Empty<Triangle>();
            ClusterToIsland = Array.Empty<int>();
            return;
        }

        var verts = SourceMesh.vertices;
        VertexToCluster = new int[VertexCount];

        // 1. 同一座標頂点クラスタリング（3x3x3 近傍セル探索 + Union-Find によりセル境界での分裂を防止）
        if (weldCoincident)
        {
            Bounds b = SourceMesh.bounds;
            float maxExt = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
            float eps = Mathf.Max(1e-5f, maxExt * 1e-4f);
            float epsSq = eps * eps;
            double invCell = 1.0 / eps;

            var parent = new int[VertexCount];
            for (int v = 0; v < VertexCount; v++) parent[v] = v;

            var spatialGrid = new Dictionary<(long, long, long), List<int>>(VertexCount);
            for (int v = 0; v < VertexCount; v++)
            {
                Vector3 p = verts[v];
                if (!IsFiniteVector(p)) continue;

                long cx = (long)Math.Floor(p.x * invCell);
                long cy = (long)Math.Floor(p.y * invCell);
                long cz = (long)Math.Floor(p.z * invCell);

                for (long dx = -1; dx <= 1; dx++)
                {
                    for (long dy = -1; dy <= 1; dy++)
                    {
                        for (long dz = -1; dz <= 1; dz++)
                        {
                            if (!spatialGrid.TryGetValue((cx + dx, cy + dy, cz + dz), out var bucket)) continue;
                            for (int i = 0; i < bucket.Count; i++)
                            {
                                int ov = bucket[i];
                                if ((verts[ov] - p).sqrMagnitude <= epsSq)
                                {
                                    Union(parent, v, ov);
                                }
                            }
                        }
                    }
                }

                var key = (cx, cy, cz);
                if (!spatialGrid.TryGetValue(key, out var list))
                {
                    list = new List<int>();
                    spatialGrid[key] = list;
                }
                list.Add(v);
            }

            var rootToList = new Dictionary<int, List<int>>(VertexCount);
            for (int v = 0; v < VertexCount; v++)
            {
                int root = FindRoot(parent, v);
                if (!rootToList.TryGetValue(root, out var list))
                {
                    list = new List<int>();
                    rootToList[root] = list;
                }
                list.Add(v);
            }

            foreach (var list in rootToList.Values)
            {
                int cId = Clusters.Count;
                int[] arr = list.ToArray();
                Clusters.Add(arr);
                for (int i = 0; i < arr.Length; i++)
                    VertexToCluster[arr[i]] = cId;
            }
        }
        else
        {
            for (int v = 0; v < VertexCount; v++)
            {
                Clusters.Add(new[] { v });
                VertexToCluster[v] = v;
            }
        }

        // 2. 三角形リストの抽出（非三角面サブメッシュを安全にスキップ）
        var triList = new List<Triangle>();
        int subCount = SourceMesh.subMeshCount;
        for (int s = 0; s < subCount; s++)
        {
            if (SourceMesh.GetTopology(s) != MeshTopology.Triangles) continue;
            int[] idxs = SourceMesh.GetTriangles(s);
            for (int i = 0; i + 2 < idxs.Length; i += 3)
            {
                int i0 = idxs[i];
                int i1 = idxs[i + 1];
                int i2 = idxs[i + 2];
                if (i0 < 0 || i0 >= VertexCount || i1 < 0 || i1 >= VertexCount || i2 < 0 || i2 >= VertexCount)
                    continue;

                triList.Add(new Triangle
                {
                    V0 = i0,
                    V1 = i1,
                    V2 = i2,
                    SubMesh = s
                });
            }
        }
        Triangles = triList.ToArray();

        // 3. クラスタ隣接グラフ
        for (int c = 0; c < ClusterCount; c++)
            ClusterNeighbors.Add(new HashSet<int>());

        for (int t = 0; t < Triangles.Length; t++)
        {
            var tri = Triangles[t];
            int c0 = VertexToCluster[tri.V0];
            int c1 = VertexToCluster[tri.V1];
            int c2 = VertexToCluster[tri.V2];

            if (c0 != c1) { ClusterNeighbors[c0].Add(c1); ClusterNeighbors[c1].Add(c0); }
            if (c1 != c2) { ClusterNeighbors[c1].Add(c2); ClusterNeighbors[c2].Add(c1); }
            if (c2 != c0) { ClusterNeighbors[c2].Add(c0); ClusterNeighbors[c0].Add(c2); }
        }

        // 4. メッシュアイランド（連結成分）分割
        ClusterToIsland = new int[ClusterCount];
        for (int i = 0; i < ClusterCount; i++) ClusterToIsland[i] = -1;

        for (int c = 0; c < ClusterCount; c++)
        {
            if (ClusterToIsland[c] >= 0) continue;

            int islandId = Islands.Count;
            var islandSet = new HashSet<int>();
            var queue = new Queue<int>();
            queue.Enqueue(c);
            ClusterToIsland[c] = islandId;
            islandSet.Add(c);

            while (queue.Count > 0)
            {
                int u = queue.Dequeue();
                foreach (int n in ClusterNeighbors[u])
                {
                    if (ClusterToIsland[n] < 0)
                    {
                        ClusterToIsland[n] = islandId;
                        islandSet.Add(n);
                        queue.Enqueue(n);
                    }
                }
            }
            Islands.Add(islandSet);
        }

        // 5. X軸ミラー対応表（空間ハッシュグリッドによる O(N) 高速マッチング）
        var clusterPos = new Vector3[ClusterCount];
        for (int c = 0; c < ClusterCount; c++)
        {
            Vector3 avg = Vector3.zero;
            int[] vArr = Clusters[c];
            for (int i = 0; i < vArr.Length; i++) avg += verts[vArr[i]];
            clusterPos[c] = avg / vArr.Length;
        }

        float tol = Mathf.Max(1e-5f, mirrorThreshold);
        float tolSq = tol * tol;
        double invTol = 1.0 / tol;

        var mirrorGrid = new Dictionary<(long, long, long), List<int>>(ClusterCount);
        for (int c = 0; c < ClusterCount; c++)
        {
            Vector3 p = clusterPos[c];
            if (!IsFiniteVector(p)) continue;
            var cell = ((long)Math.Floor(p.x * invTol), (long)Math.Floor(p.y * invTol), (long)Math.Floor(p.z * invTol));
            if (!mirrorGrid.TryGetValue(cell, out var list))
            {
                list = new List<int>();
                mirrorGrid[cell] = list;
            }
            list.Add(c);
        }

        for (int c = 0; c < ClusterCount; c++)
        {
            if (ClusterMirrorMap.ContainsKey(c)) continue;

            Vector3 p = clusterPos[c];
            if (!IsFiniteVector(p)) continue;

            if (Mathf.Abs(p.x) <= tol * 0.5f)
            {
                // 中央（正中線）上の頂点は自己ミラー
                ClusterMirrorMap[c] = c;
                continue;
            }

            Vector3 mirrorTarget = new Vector3(-p.x, p.y, p.z);
            long tx = (long)Math.Floor(mirrorTarget.x * invTol);
            long ty = (long)Math.Floor(mirrorTarget.y * invTol);
            long tz = (long)Math.Floor(mirrorTarget.z * invTol);

            int bestMatch = -1;
            float bestDistSq = tolSq;

            for (long dx = -1; dx <= 1; dx++)
            {
                for (long dy = -1; dy <= 1; dy++)
                {
                    for (long dz = -1; dz <= 1; dz++)
                    {
                        if (!mirrorGrid.TryGetValue((tx + dx, ty + dy, tz + dz), out var bucket)) continue;
                        for (int i = 0; i < bucket.Count; i++)
                        {
                            int oc = bucket[i];
                            if (oc == c || ClusterMirrorMap.ContainsKey(oc)) continue;
                            float dSq = (clusterPos[oc] - mirrorTarget).sqrMagnitude;
                            if (dSq < bestDistSq)
                            {
                                bestDistSq = dSq;
                                bestMatch = oc;
                            }
                        }
                    }
                }
            }

            if (bestMatch >= 0)
            {
                ClusterMirrorMap[c] = bestMatch;
                ClusterMirrorMap[bestMatch] = c;
            }
        }
    }
}

// ─────────────────────────────────────────────────────────────
//  スキニング計算 ＆ 逆スキニングクラス
// ─────────────────────────────────────────────────────────────

public class BSEditSkinning : IDisposable
{
    private readonly SkinnedMeshRenderer _smr;
    private readonly Mesh _mesh;
    private readonly BSEditTopology _topology;

    private readonly Vector3[] _bakedWorldVertices;
    private readonly Vector3[] _bakedWorldNormals;

    // 各頂点のスキニング線形変換行列（ボーン変形アフィン変換）
    private readonly Matrix4x4[] _vertexSkinMatrices;
    private readonly Matrix4x4[] _inverseSkinMatrices;

    // ボーン・Transform 変更検知キャッシュ
    private Matrix4x4 _lastSmrL2W;
    private Matrix4x4[] _lastBoneL2W = Array.Empty<Matrix4x4>();
    private bool _hasValidSkinning;

    // BakeMesh 用の再利用一時メッシュ（DestroyImmediate で確実に破棄）
    private Mesh _bakedTempMesh;

    public BSEditSkinning(SkinnedMeshRenderer smr, Mesh mesh, BSEditTopology topology)
    {
        _smr = smr;
        _mesh = mesh;
        _topology = topology;

        int vc = mesh != null ? mesh.vertexCount : 0;
        _bakedWorldVertices = new Vector3[vc];
        _bakedWorldNormals = new Vector3[vc];
        _vertexSkinMatrices = new Matrix4x4[vc];
        _inverseSkinMatrices = new Matrix4x4[vc];

        ComputeVertexSkinMatrices();
    }

    public void Dispose()
    {
        if (_bakedTempMesh != null)
        {
            UnityEngine.Object.DestroyImmediate(_bakedTempMesh);
            _bakedTempMesh = null;
        }
    }

    private static float Determinant3x3(Matrix4x4 m)
    {
        return m.m00 * (m.m11 * m.m22 - m.m12 * m.m21)
             - m.m01 * (m.m10 * m.m22 - m.m12 * m.m20)
             + m.m02 * (m.m10 * m.m21 - m.m11 * m.m20);
    }

    private static bool TryComputeSafeInverse(Matrix4x4 m, out Matrix4x4 inv)
    {
        float det3 = Determinant3x3(m);
        if (Mathf.Abs(det3) < 1e-10f || float.IsNaN(det3) || float.IsInfinity(det3))
        {
            inv = Matrix4x4.identity;
            return false;
        }

        // 並進・射影行を標準アフィン行列に正規化して安全に逆行列を求める
        m.m30 = 0f;
        m.m31 = 0f;
        m.m32 = 0f;
        m.m33 = 1f;
        Matrix4x4 candidate = m.inverse;
        for (int i = 0; i < 16; i++)
        {
            if (float.IsNaN(candidate[i]) || float.IsInfinity(candidate[i]))
            {
                inv = Matrix4x4.identity;
                return false;
            }
        }
        inv = candidate;
        return true;
    }

    private static bool MatrixApproximatelyEqual(Matrix4x4 a, Matrix4x4 b)
    {
        for (int i = 0; i < 16; i++)
        {
            if (Mathf.Abs(a[i] - b[i]) > 1e-5f) return false;
        }
        return true;
    }

    public void RefreshIfTransformChanged()
    {
        if (_smr == null || _mesh == null) return;

        bool changed = !MatrixApproximatelyEqual(_lastSmrL2W, _smr.transform.localToWorldMatrix);
        Transform[] bones = _smr.bones;
        int boneCount = bones != null ? bones.Length : 0;

        if (!changed)
        {
            if (_lastBoneL2W.Length != boneCount)
            {
                changed = true;
            }
            else
            {
                for (int b = 0; b < boneCount; b++)
                {
                    Matrix4x4 cur = bones[b] != null ? bones[b].localToWorldMatrix : Matrix4x4.identity;
                    if (!MatrixApproximatelyEqual(_lastBoneL2W[b], cur))
                    {
                        changed = true;
                        break;
                    }
                }
            }
        }

        if (changed)
        {
            ComputeVertexSkinMatrices();
            UpdateWorldPositions();
        }
    }

    private void ComputeVertexSkinMatrices()
    {
        if (_smr == null || _mesh == null) return;

        int vc = _mesh.vertexCount;
        Transform[] bones = _smr.bones;
        Matrix4x4[] bindposes = _mesh.bindposes;

        Matrix4x4 smrL2W = _smr.transform.localToWorldMatrix;
        _lastSmrL2W = smrL2W;

        if (!TryComputeSafeInverse(smrL2W, out Matrix4x4 safeSmrW2L))
            safeSmrW2L = Matrix4x4.identity;

        int boneCount = bones != null ? bones.Length : 0;
        if (_lastBoneL2W.Length != boneCount)
            _lastBoneL2W = new Matrix4x4[boneCount];

        bool hasBones = bones != null && boneCount > 0 && bindposes != null && bindposes.Length > 0;
        _hasValidSkinning = false;

        if (hasBones)
        {
            // 各ボーンの (Bone.localToWorldMatrix * Bindpose) を事前計算（null ボーン・範囲外 bindpose を安全に分離）
            var boneWorldMatrices = new Matrix4x4[boneCount];
            var boneValid = new bool[boneCount];
            for (int b = 0; b < boneCount; b++)
            {
                if (bones[b] != null)
                {
                    Matrix4x4 boneL2W = bones[b].localToWorldMatrix;
                    _lastBoneL2W[b] = boneL2W;
                    if (b < bindposes.Length)
                    {
                        boneWorldMatrices[b] = boneL2W * bindposes[b];
                        boneValid[b] = true;
                    }
                }
                else
                {
                    _lastBoneL2W[b] = Matrix4x4.identity;
                }
            }

            // BoneWeight1 可変長ウェイトまたは Legacy BoneWeight から頂点ごとのスキニング行列を構築
            var bonesPerVert = _mesh.GetBonesPerVertex();
            var allWeights = _mesh.GetAllBoneWeights();

            if (bonesPerVert.IsCreated && allWeights.IsCreated && bonesPerVert.Length == vc && allWeights.Length > 0)
            {
                _hasValidSkinning = true;
                int weightOffset = 0;
                for (int v = 0; v < vc; v++)
                {
                    byte count = bonesPerVert[v];
                    Matrix4x4 m = Matrix4x4.zero;
                    float totalWeight = 0f;
                    for (int k = 0; k < count; k++)
                    {
                        if (weightOffset + k >= allWeights.Length) break;
                        var bw = allWeights[weightOffset + k];
                        int bIdx = bw.boneIndex;
                        float w = bw.weight;
                        if (bIdx >= 0 && bIdx < boneCount && boneValid[bIdx] && w > 0f)
                        {
                            AccumulateMatrix(ref m, boneWorldMatrices[bIdx], w);
                            totalWeight += w;
                        }
                    }
                    weightOffset += count;

                    AssignVertexSkinMatrix(v, m, totalWeight, smrL2W, safeSmrW2L);
                }
            }
            else
            {
                var legacyBw = _mesh.boneWeights;
                if (legacyBw != null && legacyBw.Length == vc)
                {
                    _hasValidSkinning = true;
                    for (int v = 0; v < vc; v++)
                    {
                        var bw = legacyBw[v];
                        Matrix4x4 m = Matrix4x4.zero;
                        float totalWeight = 0f;
                        if (bw.weight0 > 0f && bw.boneIndex0 >= 0 && bw.boneIndex0 < boneCount && boneValid[bw.boneIndex0])
                        {
                            AccumulateMatrix(ref m, boneWorldMatrices[bw.boneIndex0], bw.weight0);
                            totalWeight += bw.weight0;
                        }
                        if (bw.weight1 > 0f && bw.boneIndex1 >= 0 && bw.boneIndex1 < boneCount && boneValid[bw.boneIndex1])
                        {
                            AccumulateMatrix(ref m, boneWorldMatrices[bw.boneIndex1], bw.weight1);
                            totalWeight += bw.weight1;
                        }
                        if (bw.weight2 > 0f && bw.boneIndex2 >= 0 && bw.boneIndex2 < boneCount && boneValid[bw.boneIndex2])
                        {
                            AccumulateMatrix(ref m, boneWorldMatrices[bw.boneIndex2], bw.weight2);
                            totalWeight += bw.weight2;
                        }
                        if (bw.weight3 > 0f && bw.boneIndex3 >= 0 && bw.boneIndex3 < boneCount && boneValid[bw.boneIndex3])
                        {
                            AccumulateMatrix(ref m, boneWorldMatrices[bw.boneIndex3], bw.weight3);
                            totalWeight += bw.weight3;
                        }

                        AssignVertexSkinMatrix(v, m, totalWeight, smrL2W, safeSmrW2L);
                    }
                }
                else
                {
                    for (int v = 0; v < vc; v++)
                    {
                        _vertexSkinMatrices[v] = smrL2W;
                        _inverseSkinMatrices[v] = safeSmrW2L;
                    }
                }
            }
        }
        else
        {
            for (int v = 0; v < vc; v++)
            {
                _vertexSkinMatrices[v] = smrL2W;
                _inverseSkinMatrices[v] = safeSmrW2L;
            }
        }
    }

    private void AssignVertexSkinMatrix(int v, Matrix4x4 m, float totalWeight, Matrix4x4 fallbackL2W, Matrix4x4 fallbackW2L)
    {
        if (totalWeight <= 1e-6f)
        {
            // ウェイト合計 0（未バインド頂点・null ボーンのみ）は SMR 自身の空間へフォールバック
            _vertexSkinMatrices[v] = fallbackL2W;
            _inverseSkinMatrices[v] = fallbackW2L;
            return;
        }

        if (Mathf.Abs(totalWeight - 1f) > 1e-4f)
        {
            float invW = 1f / totalWeight;
            for (int i = 0; i < 16; i++) m[i] *= invW;
        }

        _vertexSkinMatrices[v] = m;
        if (TryComputeSafeInverse(m, out Matrix4x4 inv))
        {
            _inverseSkinMatrices[v] = inv;
        }
        else
        {
            // ゼロスケールボーン等で特異行列になった場合はフォールバック逆行列を使用（NaN/爆発防止）
            _inverseSkinMatrices[v] = fallbackW2L;
        }
    }

    private static void AccumulateMatrix(ref Matrix4x4 dst, Matrix4x4 src, float weight)
    {
        for (int i = 0; i < 16; i++) dst[i] += src[i] * weight;
    }

    public void UpdateWorldPositions()
    {
        if (_smr == null || _mesh == null || _smr.sharedMesh == null) return;
        int vc = _mesh.vertexCount;
        if (vc == 0) return;

        if (_bakedTempMesh == null)
        {
            _bakedTempMesh = new Mesh
            {
                name = "BSEdit_BakedTemp",
                hideFlags = HideFlags.HideAndDontSave
            };
        }

        _smr.BakeMesh(_bakedTempMesh, false);
        var bVerts = _bakedTempMesh.vertices;
        var bNorms = _bakedTempMesh.normals;

        // スキニングあり SMR は BakeMesh(false) がボーン側スケール込みで SMR の位置・回転空間を返すため TRS(pos, rot, 1) を使用。
        // ボーンなし SMR（BlendShape のみ）は BakeMesh(false) がローカル未スケール座標を返すため localToWorldMatrix を使用。
        Matrix4x4 toWorld;
        Matrix4x4 normalMat;
        bool useNormalMatrix = false;

        if (_hasValidSkinning)
        {
            toWorld = Matrix4x4.TRS(_smr.transform.position, _smr.transform.rotation, Vector3.one);
            normalMat = Matrix4x4.identity;
        }
        else
        {
            toWorld = _smr.transform.localToWorldMatrix;
            if (TryComputeSafeInverse(toWorld, out Matrix4x4 invToWorld))
            {
                normalMat = invToWorld.transpose;
                useNormalMatrix = true;
            }
            else
            {
                normalMat = Matrix4x4.identity;
            }
        }

        Quaternion rot = _smr.transform.rotation;
        bool hasNorms = bNorms != null && bNorms.Length == vc;

        if (bVerts != null && bVerts.Length == vc)
        {
            for (int i = 0; i < vc; i++)
            {
                _bakedWorldVertices[i] = toWorld.MultiplyPoint3x4(bVerts[i]);
                if (hasNorms)
                {
                    Vector3 n = useNormalMatrix ? normalMat.MultiplyVector(bNorms[i]) : (rot * bNorms[i]);
                    _bakedWorldNormals[i] = n.sqrMagnitude > 1e-20f ? n.normalized : Vector3.up;
                }
                else
                {
                    _bakedWorldNormals[i] = Vector3.up;
                }
            }
        }
    }

    public Vector3[] SnapshotClusterWorldPositions()
    {
        int count = _topology.ClusterCount;
        var arr = new Vector3[count];
        for (int c = 0; c < count; c++)
            arr[c] = GetClusterWorldPosition(c);
        return arr;
    }

    public Vector3 GetVertexWorldPosition(int vIdx)
    {
        return _bakedWorldVertices[vIdx];
    }

    public Vector3 GetClusterWorldPosition(int clusterId)
    {
        int[] vArr = _topology.Clusters[clusterId];
        Vector3 sum = Vector3.zero;
        for (int i = 0; i < vArr.Length; i++)
            sum += _bakedWorldVertices[vArr[i]];
        return sum / vArr.Length;
    }

    public Vector3 GetClusterWorldNormal(int clusterId)
    {
        int[] vArr = _topology.Clusters[clusterId];
        Vector3 sum = Vector3.zero;
        for (int i = 0; i < vArr.Length; i++)
            sum += _bakedWorldNormals[vArr[i]];
        return sum.sqrMagnitude > 1e-20f ? sum.normalized : Vector3.up;
    }

    public Vector3 GetClusterNeighborAverageWorldPosition(int clusterId)
    {
        var neighbors = _topology.ClusterNeighbors[clusterId];
        if (neighbors.Count == 0) return GetClusterWorldPosition(clusterId);
        Vector3 sum = Vector3.zero;
        foreach (int n in neighbors)
            sum += GetClusterWorldPosition(n);
        return sum / neighbors.Count;
    }

    /// <summary>
    /// ワールド空間での移動量を、頂点のスキニング逆変換によりローカルバインドポーズの BlendShape デルタへ変換する。
    /// </summary>
    public Vector3 TransformWorldVectorToLocalDelta(int vertexIndex, Vector3 worldVector)
    {
        if (vertexIndex < 0 || vertexIndex >= _inverseSkinMatrices.Length) return Vector3.zero;
        Matrix4x4 inv = _inverseSkinMatrices[vertexIndex];
        Vector3 res = inv.MultiplyVector(worldVector);
        if (float.IsNaN(res.x) || float.IsNaN(res.y) || float.IsNaN(res.z) ||
            float.IsInfinity(res.x) || float.IsInfinity(res.y) || float.IsInfinity(res.z))
        {
            return Vector3.zero;
        }
        return res;
    }

    public bool RaycastMesh(Ray worldRay, out int hitTriangle, out int hitCluster, out Vector3 hitPoint)
    {
        hitTriangle = -1;
        hitCluster = -1;
        hitPoint = Vector3.zero;

        float bestDist = float.MaxValue;
        var tris = _topology.Triangles;

        for (int t = 0; t < tris.Length; t++)
        {
            var tri = tris[t];
            Vector3 v0 = _bakedWorldVertices[tri.V0];
            Vector3 v1 = _bakedWorldVertices[tri.V1];
            Vector3 v2 = _bakedWorldVertices[tri.V2];

            if (RayIntersectsTriangle(worldRay, v0, v1, v2, out float d, out Vector3 p))
            {
                if (d >= 0f && d < bestDist)
                {
                    bestDist = d;
                    hitTriangle = t;
                    hitPoint = p;

                    // 最も近い頂点のクラスタを取得
                    float d0 = (p - v0).sqrMagnitude;
                    float d1 = (p - v1).sqrMagnitude;
                    float d2 = (p - v2).sqrMagnitude;
                    int closestV = (d0 <= d1 && d0 <= d2) ? tri.V0 : ((d1 <= d2) ? tri.V1 : tri.V2);
                    hitCluster = _topology.VertexToCluster[closestV];
                }
            }
        }

        return hitTriangle >= 0;
    }

    public List<KeyValuePair<int, float>> FindClustersInWorldSphere(Vector3 centerWorld, float radius)
    {
        var result = new List<KeyValuePair<int, float>>();
        float rSq = radius * radius;

        for (int c = 0; c < _topology.ClusterCount; c++)
        {
            Vector3 wp = GetClusterWorldPosition(c);
            float dSq = (wp - centerWorld).sqrMagnitude;
            if (dSq <= rSq)
            {
                result.Add(new KeyValuePair<int, float>(c, Mathf.Sqrt(dSq)));
            }
        }

        return result;
    }

    private static bool RayIntersectsTriangle(Ray ray, Vector3 v0, Vector3 v1, Vector3 v2, out float dist, out Vector3 hitPoint)
    {
        dist = 0f;
        hitPoint = Vector3.zero;
        const float EPSILON = 1e-7f;

        Vector3 edge1 = v1 - v0;
        Vector3 edge2 = v2 - v0;
        Vector3 h = Vector3.Cross(ray.direction, edge2);
        float a = Vector3.Dot(edge1, h);

        if (a > -EPSILON && a < EPSILON) return false;

        float f = 1.0f / a;
        Vector3 s = ray.origin - v0;
        float u = f * Vector3.Dot(s, h);
        if (u < 0.0f || u > 1.0f) return false;

        Vector3 q = Vector3.Cross(s, edge1);
        float v = f * Vector3.Dot(ray.direction, q);
        if (v < 0.0f || u + v > 1.0f) return false;

        float t = f * Vector3.Dot(edge2, q);
        if (t > EPSILON)
        {
            dist = t;
            hitPoint = ray.origin + ray.direction * t;
            return true;
        }

        return false;
    }
}
#endif
