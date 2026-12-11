#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// New Blendshape From Mix — Cocoa's Toolbox
/// 複数Blendshapeを任意Weightで合成し、元Meshを非破壊で複製して新規 .mesh へBlendshapeとして追加。
///
/// [プレビュー方式]
/// ・origMesh を完全複製した TempMesh（HideAndDontSave）を生成
/// ・既存 Blendshape を保持したうえで Mix デルタを専用 Blendshape として追加
/// ・SMR.sharedMesh を TempMesh に差し替え、プレビュー用 Weight を 100 にセット
/// ・スキニング（ボーン変形）は Unity に任せるため BakeMesh() は不使用
///   → MA Scale Adjust 等でボーンが動いていても正しくプレビューできる
/// ・停止時 / ウィンドウ終了時 / PlayMode遷移時 / シーン保存時に元 sharedMesh へ自動復元し
///   TempMesh を DestroyImmediate（プロジェクトに跡なし）
/// </summary>
public class NewBlendshapeFromMix : EditorWindow
{
    // ─────────────────────────────────────────────────────────
    //  定数
    // ─────────────────────────────────────────────────────────

    private const float DIVIDER_H = 5f;
    private const float SECTION_MIN_H = 56f;
    private const float HEADER_H = 38f;
    private const float STATUS_H = 44f;

    // ─────────────────────────────────────────────────────────
    //  セクション高さ管理
    // ─────────────────────────────────────────────────────────

    private float _h1 = 136f;
    private float _h2 = 180f;

    private bool _fold1 = true;
    private bool _fold2 = true;
    private bool _fold3 = true;

    private enum DragTarget { None, D12, D23 }
    private DragTarget _drag = DragTarget.None;
    private float _dragStartY;
    private float _dragStartH1, _dragStartH2, _dragStartH3;

    // ─────────────────────────────────────────────────────────
    //  ターゲット
    // ─────────────────────────────────────────────────────────

    private GameObject _rootObject;
    private readonly List<SkinnedMeshRenderer> _smrList = new List<SkinnedMeshRenderer>();
    private readonly List<bool> _smrEnabled = new List<bool>();
    private bool _useRootMode = true;

    // ─────────────────────────────────────────────────────────
    //  Blendshapeデータ
    // ─────────────────────────────────────────────────────────

    private List<string> _bsNames = new List<string>();
    private float[] _weights = Array.Empty<float>();
    private bool[] _enabled = Array.Empty<bool>();
    private string _filter = "";

    // ─────────────────────────────────────────────────────────
    //  プレビュー状態
    // ─────────────────────────────────────────────────────────

    private bool _previewing;

    // SMR → プレビュー前の元 sharedMesh
    private readonly Dictionary<SkinnedMeshRenderer, Mesh> _origMesh
        = new Dictionary<SkinnedMeshRenderer, Mesh>();

    // SMR → メモリ上の TempMesh（HideAndDontSave）
    private readonly Dictionary<SkinnedMeshRenderer, Mesh> _tempMesh
        = new Dictionary<SkinnedMeshRenderer, Mesh>();

    // SMR → TempMesh に追加したプレビュー専用シェイプのインデックス（復元時に Weight を 0 に戻すため保持）
    private readonly Dictionary<SkinnedMeshRenderer, int> _previewShapeIdx
        = new Dictionary<SkinnedMeshRenderer, int>();

    // ─────────────────────────────────────────────────────────
    //  ベイク
    // ─────────────────────────────────────────────────────────

    private string _fileSavePath = ""; // 保存先フォルダ（Assets/... 相対パス）

    private string _newShapeName = "NewShape";
    private string _statusMessage = "";
    private MessageType _statusType = MessageType.Info;

    // ─────────────────────────────────────────────────────────
    //  スクロール・フォールド
    // ─────────────────────────────────────────────────────────

    private Vector2 _scrollSMR;
    private Vector2 _scrollBS;
    private Vector2 _scrollSection3;
    private bool _foldTargetList;       // セクション③ 「対象メッシュ」リストの開閉
    private Vector2 _scrollTargetList;  // 対象メッシュリストのスクロール

    // ─────────────────────────────────────────────────────────
    //  メニュー登録・ライフサイクル
    // ─────────────────────────────────────────────────────────

    [MenuItem("Tools/Cocoa's Toolbox/New Blendshape From Mix")]
    public static void Open()
    {
        var win = GetWindow<NewBlendshapeFromMix>(false, "Blendshape Mix", true);
        win.minSize = new Vector2(380f, 500f);
        win.Show();
    }

    private void OnEnable()
    {
        EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        EditorSceneManager.sceneSaving += OnSceneSaving;
    }

    private void OnDisable()
    {
        EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
        EditorSceneManager.sceneSaving -= OnSceneSaving;
        StopPreview();
    }

    private void OnDestroy()
    {
        StopPreview();
    }

    private void OnPlayModeStateChanged(PlayModeStateChange state)
    {
        if (state == PlayModeStateChange.ExitingEditMode && _previewing)
        {
            StopPreview();
            Repaint();
        }
    }

    private void OnSceneSaving(Scene scene, string path)
    {
        if (_previewing)
        {
            StopPreview();
            Repaint();
        }
    }

    // ─────────────────────────────────────────────────────────
    //  セクション高さ計算
    // ─────────────────────────────────────────────────────────

    private void ComputeSectionHeights(out float h1, out float h2, out float h3, out float statusH)
    {
        statusH = string.IsNullOrEmpty(_statusMessage) ? 0f : STATUS_H;
        float collapsedH = EditorGUIUtility.singleLineHeight + 2f;
        float availableH = Mathf.Max(collapsedH * 3f, position.height - HEADER_H - statusH - DIVIDER_H * 2f);

        int openCount = (_fold1 ? 1 : 0) + (_fold2 ? 1 : 0) + (_fold3 ? 1 : 0);
        if (openCount == 0)
        {
            h1 = collapsedH;
            h2 = collapsedH;
            h3 = collapsedH;
            return;
        }

        float collapsedTotal = (3 - openCount) * collapsedH;
        float remaining = Mathf.Max(SECTION_MIN_H * openCount, availableH - collapsedTotal);

        if (_fold1 && _fold2 && _fold3)
        {
            float maxH1 = Mathf.Max(SECTION_MIN_H, remaining - SECTION_MIN_H * 2f);
            h1 = Mathf.Clamp(_h1, SECTION_MIN_H, maxH1);
            float maxH2 = Mathf.Max(SECTION_MIN_H, remaining - h1 - SECTION_MIN_H);
            h2 = Mathf.Clamp(_h2, SECTION_MIN_H, maxH2);
            h3 = Mathf.Max(SECTION_MIN_H, remaining - h1 - h2);
        }
        else if (_fold1 && _fold2)
        {
            float maxH1 = Mathf.Max(SECTION_MIN_H, remaining - SECTION_MIN_H);
            h1 = Mathf.Clamp(_h1, SECTION_MIN_H, maxH1);
            h2 = Mathf.Max(SECTION_MIN_H, remaining - h1);
            h3 = collapsedH;
        }
        else if (_fold1 && _fold3)
        {
            float maxH1 = Mathf.Max(SECTION_MIN_H, remaining - SECTION_MIN_H);
            h1 = Mathf.Clamp(_h1, SECTION_MIN_H, maxH1);
            h2 = collapsedH;
            h3 = Mathf.Max(SECTION_MIN_H, remaining - h1);
        }
        else if (_fold2 && _fold3)
        {
            h1 = collapsedH;
            float maxH2 = Mathf.Max(SECTION_MIN_H, remaining - SECTION_MIN_H);
            h2 = Mathf.Clamp(_h2, SECTION_MIN_H, maxH2);
            h3 = Mathf.Max(SECTION_MIN_H, remaining - h2);
        }
        else
        {
            h1 = _fold1 ? remaining : collapsedH;
            h2 = _fold2 ? remaining : collapsedH;
            h3 = _fold3 ? remaining : collapsedH;
        }
    }

    // ─────────────────────────────────────────────────────────
    //  OnGUI
    // ─────────────────────────────────────────────────────────

    private void OnGUI()
    {
        SyncSMREnabled();
        ComputeSectionHeights(out float h1, out float h2, out float h3, out float statusH);
        HandleDividerDrag(h1, h2, h3);

        // ドラッグで値が変わった場合は即座に再計算
        ComputeSectionHeights(out h1, out h2, out h3, out statusH);

        float y = 0f;

        DrawHeader(new Rect(0, y, position.width, HEADER_H));
        y += HEADER_H;

        DrawSection1(new Rect(0, y, position.width, h1));
        y += h1;

        DrawDivider(new Rect(0, y, position.width, DIVIDER_H), _fold1 && _fold2);
        y += DIVIDER_H;

        DrawSection2(new Rect(0, y, position.width, h2));
        y += h2;

        DrawDivider(new Rect(0, y, position.width, DIVIDER_H), _fold2 && _fold3);
        y += DIVIDER_H;

        DrawSection3(new Rect(0, y, position.width, h3));

        if (statusH > 0f)
        {
            float statusY = position.height - statusH;
            EditorGUI.DrawRect(new Rect(0, statusY - 1f, position.width, 1f),
                EditorStyles.label.normal.textColor * 0.25f);
            GUILayout.BeginArea(new Rect(4f, statusY + 2f, position.width - 8f, statusH - 4f));
            EditorGUILayout.HelpBox(_statusMessage, _statusType);
            GUILayout.EndArea();
        }
    }

    // ─────────────────────────────────────────────────────────
    //  ヘッダー
    // ─────────────────────────────────────────────────────────

    private void DrawHeader(Rect r)
    {
        EditorGUI.LabelField(new Rect(r.x + 8, r.y + 4, r.width - 16, 20),
            "New Blendshape From Mix", EditorStyles.boldLabel);
        EditorGUI.LabelField(new Rect(r.x + 8, r.y + 22, r.width - 16, 14),
            "Cocoa's Toolbox", EditorStyles.miniLabel);
        EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1, r.width, 1),
            EditorStyles.label.normal.textColor * 0.3f);
    }

    // ─────────────────────────────────────────────────────────
    //  仕切りバー
    // ─────────────────────────────────────────────────────────

    private void DrawDivider(Rect r, bool resizable)
    {
        EditorGUI.DrawRect(r, new Color(0.35f, 0.35f, 0.35f, 1f));
        if (resizable)
        {
            float dotW = 24f;
            EditorGUI.DrawRect(new Rect(r.x + (r.width - dotW) * 0.5f, r.y + 1f, dotW, 3f),
                new Color(0.6f, 0.6f, 0.6f, 1f));
            EditorGUIUtility.AddCursorRect(r, MouseCursor.ResizeVertical);
        }
    }

    // ─────────────────────────────────────────────────────────
    //  ドラッグ処理
    // ─────────────────────────────────────────────────────────

    private void HandleDividerDrag(float h1, float h2, float h3)
    {
        var e = Event.current;

        if (e.type == EventType.MouseDown && e.button == 0)
        {
            float div12 = HEADER_H + h1;
            float div23 = div12 + DIVIDER_H + h2;

            if (_fold1 && _fold2 && e.mousePosition.y >= div12 && e.mousePosition.y <= div12 + DIVIDER_H)
            {
                _drag = DragTarget.D12;
                _dragStartY = e.mousePosition.y;
                _dragStartH1 = h1;
                _dragStartH2 = h2;
                e.Use();
            }
            else if (_fold2 && _fold3 && e.mousePosition.y >= div23 && e.mousePosition.y <= div23 + DIVIDER_H)
            {
                _drag = DragTarget.D23;
                _dragStartY = e.mousePosition.y;
                _dragStartH2 = h2;
                _dragStartH3 = h3;
                e.Use();
            }
        }
        else if (e.type == EventType.MouseDrag && _drag != DragTarget.None)
        {
            float delta = e.mousePosition.y - _dragStartY;
            if (_drag == DragTarget.D12 && _fold1 && _fold2)
            {
                float minDelta = SECTION_MIN_H - _dragStartH1;
                float maxDelta = _dragStartH2 - SECTION_MIN_H;
                float clamped = Mathf.Clamp(delta, minDelta, maxDelta);
                _h1 = _dragStartH1 + clamped;
                _h2 = _dragStartH2 - clamped;
            }
            else if (_drag == DragTarget.D23 && _fold2 && _fold3)
            {
                float minDelta = SECTION_MIN_H - _dragStartH2;
                float maxDelta = _dragStartH3 - SECTION_MIN_H;
                float clamped = Mathf.Clamp(delta, minDelta, maxDelta);
                _h2 = _dragStartH2 + clamped;
            }
            Repaint();
            e.Use();
        }
        else if (e.type == EventType.MouseUp && _drag != DragTarget.None)
        {
            _drag = DragTarget.None;
            e.Use();
        }
    }

    // ─────────────────────────────────────────────────────────
    //  セクションヘッダー共通
    // ─────────────────────────────────────────────────────────

    private bool DrawSectionHeader(Rect r, bool fold, string label)
    {
        float lh = EditorGUIUtility.singleLineHeight;
        var hr = new Rect(r.x, r.y, r.width, lh);
        EditorGUI.DrawRect(hr, new Color(0.22f, 0.22f, 0.22f));
        return EditorGUI.Foldout(hr, fold, "  " + label, true, EditorStyles.foldoutHeader);
    }

    // ─────────────────────────────────────────────────────────
    //  セクション① — Target / SMR選択
    // ─────────────────────────────────────────────────────────

    private void DrawSection1(Rect r)
    {
        _fold1 = DrawSectionHeader(r, _fold1, "① Target  —  SkinnedMeshRenderer");
        if (!_fold1) return;

        float lh = EditorGUIUtility.singleLineHeight;
        float sp = EditorGUIUtility.standardVerticalSpacing;
        float pad = 6f;
        float y = r.y + lh + sp;
        float w = r.width - pad * 2;

        // モード選択
        int mode = _useRootMode ? 0 : 1;
        int nextMode = GUI.Toolbar(new Rect(r.x + pad, y, w, lh), mode,
            new[] { "GameObject から自動収集", "SMR を個別に選択" });
        if (nextMode != mode)
        {
            _useRootMode = (nextMode == 0);
            if (_useRootMode && _rootObject != null)
                CollectSMRsFromRoot();
        }
        y += lh + sp;

        if (_useRootMode)
        {
            EditorGUI.LabelField(new Rect(r.x + pad, y, 130f, lh), "Root GameObject");
            EditorGUI.BeginChangeCheck();
            _rootObject = (GameObject)EditorGUI.ObjectField(
                new Rect(r.x + pad + 134f, y, w - 134f, lh),
                _rootObject, typeof(GameObject), true);
            if (EditorGUI.EndChangeCheck()) CollectSMRsFromRoot();
            y += lh + sp;

            if (_rootObject == null)
            {
                float helpH = Mathf.Min(lh * 2, Mathf.Max(0f, r.yMax - y - sp));
                if (helpH >= lh)
                {
                    EditorGUI.HelpBox(new Rect(r.x + pad, y, w, helpH),
                        "GameObjectをセットすると配下のSMRを自動収集します", MessageType.None);
                }
                return;
            }
        }
        else
        {
            if (GUI.Button(new Rect(r.x + pad, y, 60f, lh), "+ 追加"))
            {
                _smrList.Add(null);
                _smrEnabled.Add(true);
            }
            y += lh + sp;
        }

        if (_smrList.Count > 0)
        {
            float footerH = lh + sp;
            float listH = r.yMax - y - footerH - sp;
            if (listH < 18f) listH = 18f;
            float rowH = lh + sp;

            _scrollSMR = GUI.BeginScrollView(
                new Rect(r.x + pad, y, w, listH), _scrollSMR,
                new Rect(0, 0, Mathf.Max(10f, w - 16f), _smrList.Count * rowH));

            bool smrChanged = false;
            float rowW = Mathf.Max(10f, w - 16f);

            for (int i = 0; i < _smrList.Count; i++)
            {
                float ry = i * rowH;
                bool prevEn = _smrEnabled[i];
                bool nextEn = GUI.Toggle(new Rect(0, ry, 18f, lh), prevEn, "");

                if (prevEn != nextEn)
                {
                    _smrEnabled[i] = nextEn;
                    smrChanged = true;
                }

                if (_useRootMode)
                {
                    using (new EditorGUI.DisabledScope(true))
                    {
                        EditorGUI.ObjectField(new Rect(20f, ry, rowW - 22f, lh),
                            _smrList[i], typeof(SkinnedMeshRenderer), true);
                    }
                }
                else
                {
                    EditorGUI.BeginChangeCheck();
                    _smrList[i] = (SkinnedMeshRenderer)EditorGUI.ObjectField(
                        new Rect(20f, ry, rowW - 52f, lh),
                        _smrList[i], typeof(SkinnedMeshRenderer), true);
                    if (EditorGUI.EndChangeCheck()) smrChanged = true;

                    if (GUI.Button(new Rect(rowW - 28f, ry, 26f, lh), "✕"))
                    {
                        _smrList.RemoveAt(i);
                        _smrEnabled.RemoveAt(i);
                        smrChanged = true;
                        break;
                    }
                }
            }
            GUI.EndScrollView();

            if (smrChanged)
            {
                RefreshBSList();
                if (_previewing) ApplyPreview();
            }

            y += listH + sp;

            if (y + lh <= r.yMax + 2f)
            {
                EditorGUI.LabelField(new Rect(r.x + pad, y, w - 80f, lh),
                    $"{ActiveSMRs().Count} / {_smrList.Count} SMR 有効", EditorStyles.miniLabel);
                if (GUI.Button(new Rect(r.xMax - pad - 76f, y, 76f, lh), "リスト更新"))
                {
                    if (_useRootMode) CollectSMRsFromRoot();
                    else
                    {
                        RefreshBSList();
                        if (_previewing) ApplyPreview();
                    }
                }
            }
        }
    }

    // ─────────────────────────────────────────────────────────
    //  セクション② — Blendshape Mix
    // ─────────────────────────────────────────────────────────

    private void DrawSection2(Rect r)
    {
        _fold2 = DrawSectionHeader(r, _fold2, "② Blendshape Mix  —  ウェイト設定");
        if (!_fold2) return;

        float lh = EditorGUIUtility.singleLineHeight;
        float sp = EditorGUIUtility.standardVerticalSpacing;
        float pad = 6f;
        float y = r.y + lh + sp;
        float w = r.width - pad * 2;

        if (_bsNames.Count == 0)
        {
            float helpH = Mathf.Min(lh * 2, Mathf.Max(lh, r.yMax - y - sp));
            EditorGUI.HelpBox(new Rect(r.x + pad, y, w, helpH),
                "有効なSMRをセットするとBlendshapeリストが表示されます", MessageType.None);
            return;
        }

        // 検索バー
        _filter = EditorGUI.TextField(new Rect(r.x + pad, y, w - 28f, lh), _filter);
        if (GUI.Button(new Rect(r.xMax - pad - 26f, y, 26f, lh), "✕"))
        {
            _filter = "";
            GUI.FocusControl(null);
        }
        y += lh + sp;

        // フィルタ適用済みインデックス一覧
        bool hasFilter = !string.IsNullOrEmpty(_filter);
        var filtered = new List<int>(_bsNames.Count);
        for (int i = 0; i < _bsNames.Count; i++)
        {
            if (!hasFilter || _bsNames[i].IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0)
                filtered.Add(i);
        }

        // 一括ボタン（検索中は絞り込み対象に作用）
        float bw = (w - sp * 2) / 3f;
        string onLabel = hasFilter ? "絞込 ON" : "全 ON";
        string offLabel = hasFilter ? "絞込 OFF" : "全 OFF";
        if (GUI.Button(new Rect(r.x + pad, y, bw, lh), onLabel)) SetEnabledForIndices(filtered, true);
        if (GUI.Button(new Rect(r.x + pad + bw + sp, y, bw, lh), offLabel)) SetEnabledForIndices(filtered, false);
        if (GUI.Button(new Rect(r.x + pad + (bw + sp) * 2, y, bw, lh), "Weight リセット")) ResetWeights();
        y += lh + sp;

        // ── プレビュートグル ──
        string previewLabel = _previewing
            ? "■ プレビュー停止  （元のMeshに戻す）"
            : "▶ リアルタイムプレビュー  （既存Weight変形の上に重ねて確認）";
        Color prevBg = GUI.backgroundColor;
        if (_previewing) GUI.backgroundColor = new Color(1f, 0.78f, 0.45f);
        bool nextPrev = GUI.Toggle(new Rect(r.x + pad, y, w, lh), _previewing, previewLabel, GUI.skin.button);
        GUI.backgroundColor = prevBg;

        if (nextPrev != _previewing)
        {
            if (nextPrev) StartPreview();
            else StopPreview();
        }
        y += lh + sp + 2f;

        // カラムヘッダー
        const float valW = 42f;
        const float sldW = 110f;
        const float chkW = 18f;
        float nameW = Mathf.Max(40f, w - chkW - sldW - valW - sp * 3);
        EditorGUI.LabelField(new Rect(r.x + pad + chkW + sp, y, nameW, lh), "Blendshape", EditorStyles.miniLabel);
        EditorGUI.LabelField(new Rect(r.x + pad + chkW + nameW + sp * 2, y, sldW, lh), "Weight (0–100)", EditorStyles.miniLabel);
        EditorGUI.LabelField(new Rect(r.x + pad + chkW + nameW + sldW + sp * 3, y, valW, lh), "Val", EditorStyles.miniLabel);
        y += lh + sp;
        EditorGUI.DrawRect(new Rect(r.x + pad, y, w, 1f), new Color(0.4f, 0.4f, 0.4f));
        y += 2f;

        // Blendshapeリスト
        float listH = r.yMax - y - lh - sp * 2;
        if (listH < 18f) listH = 18f;
        float rowH = lh + sp;
        float rw = Mathf.Max(10f, w - 16f);

        _scrollBS = GUI.BeginScrollView(
            new Rect(r.x + pad, y, w, listH), _scrollBS,
            new Rect(0, 0, rw, filtered.Count * rowH));

        bool mixChanged = false;
        for (int fi = 0; fi < filtered.Count; fi++)
        {
            int i = filtered[fi];
            float ry = fi * rowH;

            bool prevEn = _enabled[i];
            _enabled[i] = GUI.Toggle(new Rect(0, ry, chkW, lh), _enabled[i], "");
            if (prevEn != _enabled[i]) mixChanged = true;

            using (new EditorGUI.DisabledScope(!_enabled[i]))
            {
                EditorGUI.LabelField(
                    new Rect(chkW + sp, ry, Mathf.Max(20f, rw - chkW - sldW - valW - sp * 2), lh),
                    _bsNames[i]);

                float prev = _weights[i];
                float sliderVal = GUI.HorizontalSlider(
                    new Rect(rw - sldW - valW - sp, ry + 2f, sldW, lh - 2f),
                    prev, 0f, 100f);
                float fieldVal = EditorGUI.FloatField(new Rect(rw - valW, ry, valW, lh), sliderVal);

                if (float.IsNaN(fieldVal) || float.IsInfinity(fieldVal))
                    fieldVal = prev;
                fieldVal = Mathf.Clamp(fieldVal, 0f, 100f);
                _weights[i] = fieldVal;

                if (!Mathf.Approximately(prev, _weights[i])) mixChanged = true;
            }
        }

        GUI.EndScrollView();

        // 有効状態または Weight が変わったらプレビューを再適用
        if (mixChanged && _previewing) ApplyPreview();

        y += listH + sp;
        if (y + lh <= r.yMax + 2f)
        {
            int activeBS = 0;
            int nonZeroBS = 0;
            if (_enabled != null && _weights != null)
            {
                for (int i = 0; i < _enabled.Length; i++)
                {
                    if (!_enabled[i]) continue;
                    activeBS++;
                    if (i < _weights.Length && !Mathf.Approximately(_weights[i], 0f))
                        nonZeroBS++;
                }
            }
            EditorGUI.LabelField(new Rect(r.x + pad, y, w, lh),
                $"ミックス対象: {activeBS} シェイプ（Weight > 0: {nonZeroBS} 件）", EditorStyles.miniLabel);
        }
    }

    // ─────────────────────────────────────────────────────────
    //  セクション③ — Bake
    // ─────────────────────────────────────────────────────────

    private void DrawSection3(Rect r)
    {
        _fold3 = DrawSectionHeader(r, _fold3, "③ Bake  —  シェイプキーの保存");
        if (!_fold3) return;

        float lh = EditorGUIUtility.singleLineHeight;
        float sp = EditorGUIUtility.standardVerticalSpacing;
        float pad = 6f;

        Rect viewRect = new Rect(r.x, r.y + lh + 2f, r.width, Mathf.Max(0f, r.height - lh - 2f));

        // 事前に状態を集計（表示・バリデーション・高さ計算用）
        string trimmedShapeName = string.IsNullOrEmpty(_newShapeName) ? "" : _newShapeName.Trim();
        var affected = GetAffectedMeshList(trimmedShapeName, out bool anyDuplicateName, out bool anyPersistentSmr);

        bool hasEnabled = _enabled != null && _enabled.Any(e => e);
        bool hasNonZero = HasAnyNonZeroEnabledWeight();
        string inlineWarning = null;
        if (anyPersistentSmr)
            inlineWarning = "Prefab アセット上の SMR が含まれています（適用時はスキップされます）。";
        else if (string.IsNullOrEmpty(trimmedShapeName))
            inlineWarning = "新規シェイプ名を入力してください。";
        else if (hasEnabled && !hasNonZero)
            inlineWarning = "有効なシェイプの Weight がすべて 0 です。";
        else if (anyDuplicateName)
            inlineWarning = $"「{trimmedShapeName}」は一部の対象メッシュに既に存在します（該当メッシュはスキップされます）。";

        float targetListH = (_foldTargetList && affected.Count > 0)
            ? Mathf.Min(affected.Count * (lh + sp), lh * 5) + sp
            : 0f;

        // コンテンツ総高さを事前算出
        float contentH = sp
            + (lh + sp)                                 // 新規シェイプ名
            + (lh + sp)                                 // 保存先
            + (lh * 2 + 4f + sp)                        // 情報 HelpBox
            + (inlineWarning != null ? lh * 2 + sp : 0f)
            + (affected.Count > 0 ? lh + sp + targetListH : 0f)
            + (2f + lh + 8f + sp);                      // ベイクボタン

        bool needsScroll = contentH > viewRect.height;
        float w = viewRect.width - pad * 2 - (needsScroll ? 14f : 0f);

        _scrollSection3 = GUI.BeginScrollView(
            viewRect, _scrollSection3,
            new Rect(0, 0, viewRect.width - (needsScroll ? 16f : 0f), contentH));

        float y = sp;

        // 新規シェイプ名
        EditorGUI.LabelField(new Rect(pad, y, 90f, lh), "新規シェイプ名");
        _newShapeName = EditorGUI.TextField(
            new Rect(pad + 94f, y, Mathf.Max(40f, w - 94f), lh), _newShapeName);
        y += lh + sp;

        // 保存先フォルダ（誤入力防止のため読み取り専用＋参照・リセットボタン）
        EditorGUI.LabelField(new Rect(pad, y, 60f, lh), "保存先");
        float browseW = 28f;
        bool hasCustomPath = !string.IsNullOrEmpty(_fileSavePath);
        float clearW = hasCustomPath ? 24f : 0f;
        float fieldW = Mathf.Max(40f, w - 64f - browseW - sp - (hasCustomPath ? clearW + sp : 0f));
        string displayPath = hasCustomPath ? _fileSavePath : "（元ファイルと同じフォルダ）";

        using (new EditorGUI.DisabledScope(true))
        {
            EditorGUI.TextField(new Rect(pad + 64f, y, fieldW, lh), displayPath);
        }

        float browseX = pad + 64f + fieldW + sp;
        if (GUI.Button(new Rect(browseX, y, browseW, lh), "…"))
        {
            string startDir = hasCustomPath ? _fileSavePath : "Assets";
            string abs = EditorUtility.OpenFolderPanel("保存先フォルダ（Assets 内）", startDir, "");
            if (!string.IsNullOrEmpty(abs))
            {
                if (TryConvertToAssetsRelativePath(abs, out string relPath))
                {
                    _fileSavePath = relPath;
                }
                else
                {
                    SetStatus("保存先はプロジェクトの Assets フォルダ内を指定してください。", MessageType.Warning);
                }
            }
        }

        if (hasCustomPath && GUI.Button(new Rect(browseX + browseW + sp, y, clearW, lh), "✕"))
        {
            _fileSavePath = "";
        }
        y += lh + sp;

        // ヘルプボックス
        EditorGUI.HelpBox(new Rect(pad, y, w, lh * 2 + 4f),
            "元のFBX/Meshを変更せず、.mesh を別ファイルとして保存します。\n" +
            "ファイル名は \"元名_Mix-000.mesh\" 形式です。", MessageType.Info);
        y += lh * 2 + 4f + sp;

        // 事前警告
        if (inlineWarning != null)
        {
            EditorGUI.HelpBox(new Rect(pad, y, w, lh * 2), inlineWarning, MessageType.Warning);
            y += lh * 2 + sp;
        }

        // ── 対象メッシュリスト（開閉式） ──
        if (affected.Count > 0)
        {
            string foldLabel = $"対象メッシュ ({affected.Count})";
            _foldTargetList = EditorGUI.Foldout(
                new Rect(pad, y, w, lh), _foldTargetList, foldLabel, true);
            y += lh + sp;

            if (_foldTargetList)
            {
                float listH = Mathf.Min(affected.Count * (lh + sp), lh * 5);
                float rowH = lh + sp;

                _scrollTargetList = GUI.BeginScrollView(
                    new Rect(pad + 12f, y, Mathf.Max(20f, w - 12f), listH), _scrollTargetList,
                    new Rect(0, 0, Mathf.Max(20f, w - 28f), affected.Count * rowH));

                for (int i = 0; i < affected.Count; i++)
                {
                    float ry = i * rowH;
                    EditorGUI.LabelField(
                        new Rect(0, ry, Mathf.Max(20f, w - 28f), lh),
                        affected[i], EditorStyles.miniLabel);
                }

                GUI.EndScrollView();
                y += listH + sp;
            }
        }

        // ベイクボタン
        y += 2f;
        bool canBake = affected.Count > 0 && !string.IsNullOrEmpty(trimmedShapeName);
        using (new EditorGUI.DisabledScope(!canBake))
        {
            if (GUI.Button(new Rect(pad, y, w, lh + 8f), "✦  Mix して .mesh 保存  ✦"))
                BakeMix();
        }

        GUI.EndScrollView();
    }

    // ─────────────────────────────────────────────────────────
    //  プレビュー — StartPreview / ApplyPreview / StopPreview
    // ─────────────────────────────────────────────────────────

    // プレビュー用 Blendshape のベース名（TempMesh 内部専用）
    private const string PREVIEW_SHAPE_BASE = "__MixPreview__";

    /// <summary>
    /// プレビュー開始。
    /// origMesh を完全複製した TempMesh を作り、そこに Mix デルタを Blendshape として追加。
    /// SMR.sharedMesh を TempMesh に差し替え、プレビュー Blendshape の Weight を 100 にセット。
    /// </summary>
    private void StartPreview()
    {
        StopPreview();

        foreach (var smr in ActiveSMRs())
        {
            if (smr == null || smr.sharedMesh == null || EditorUtility.IsPersistent(smr)) continue;
            _origMesh[smr] = smr.sharedMesh;
        }

        if (_origMesh.Count == 0)
        {
            _previewing = false;
            SetStatus("プレビュー可能なシーン上の SMR が見つかりません。", MessageType.Warning);
            return;
        }

        _previewing = true;
        ApplyPreview();
    }

    /// <summary>
    /// 現在の ActiveSMRs と Weight に合わせて TempMesh を同期・再構築する。
    /// 無効化された SMR は元の sharedMesh に復元し、新たに有効化された SMR もプレビュー対象に加える。
    /// 旧 TempMesh は新しい Mesh を割り当てた後に破棄する（消える瞬間をなくすため）。
    /// </summary>
    private void ApplyPreview()
    {
        if (!_previewing) return;

        var activeList = ActiveSMRs();
        var activeSet = new HashSet<SkinnedMeshRenderer>(activeList);

        // 1) アクティブでなくなった（または破棄された）SMR を元に戻す
        var toRemove = new List<SkinnedMeshRenderer>();
        foreach (var kv in _origMesh)
        {
            if (kv.Key == null || !activeSet.Contains(kv.Key))
            {
                RestorePreviewForSMR(kv.Key, kv.Value);
                toRemove.Add(kv.Key);
            }
        }
        for (int i = 0; i < toRemove.Count; i++)
            _origMesh.Remove(toRemove[i]);

        // 2) 新たにアクティブになった SMR を登録
        foreach (var smr in activeList)
        {
            if (smr == null || smr.sharedMesh == null || EditorUtility.IsPersistent(smr)) continue;
            if (!_origMesh.ContainsKey(smr))
                _origMesh[smr] = smr.sharedMesh;
        }

        if (_origMesh.Count == 0)
        {
            StopPreview();
            return;
        }

        // 3) 各 SMR の TempMesh を再構築
        foreach (var smr in activeList)
        {
            if (smr == null) continue;
            if (!_origMesh.TryGetValue(smr, out var origMesh) || origMesh == null) continue;

            Mesh next = null;
            try
            {
                string previewShapeName = ResolveUniquePreviewShapeName(origMesh);
                next = BuildTempMesh(origMesh, previewShapeName);
                if (next == null) continue;

                // ① 先に SMR へ割り当て（モデルが消えないよう旧 Mesh より先に繋ぐ）
                smr.sharedMesh = next;

                // ② プレビュー用シェイプのウェイトを 100 にセット
                int previewIdx = next.GetBlendShapeIndex(previewShapeName);
                if (previewIdx >= 0)
                {
                    smr.SetBlendShapeWeight(previewIdx, 100f);
                    _previewShapeIdx[smr] = previewIdx;
                }

                // ③ 旧 TempMesh を破棄（SMR がもう参照していないので安全）
                if (_tempMesh.TryGetValue(smr, out var old) && old != null)
                    DestroyImmediate(old);

                _tempMesh[smr] = next;
                next = null;
            }
            catch (Exception ex)
            {
                if (next != null) DestroyImmediate(next);
                Debug.LogWarning($"[NewBlendshapeFromMix] プレビュー生成に失敗 ({smr.name}): {ex.Message}");
            }
        }

        SceneView.RepaintAll();
        Repaint();
    }

    private void RestorePreviewForSMR(SkinnedMeshRenderer smr, Mesh origMesh)
    {
        if (smr != null)
        {
            // TempMesh 割り当て中にセットしたプレビュー用スロットの Weight を 0 に戻してから
            // 元の sharedMesh を復元する（直後に新規シェイプをベイクした際、Weight=100 が残留するのを防ぐ）
            if (_tempMesh.TryGetValue(smr, out var oldTmp) && oldTmp != null && smr.sharedMesh == oldTmp)
            {
                if (_previewShapeIdx.TryGetValue(smr, out int previewIdx)
                    && previewIdx >= 0 && previewIdx < oldTmp.blendShapeCount)
                {
                    smr.SetBlendShapeWeight(previewIdx, 0f);
                }
            }

            if (origMesh != null)
                smr.sharedMesh = origMesh;
        }

        if (!ReferenceEquals(smr, null))
        {
            if (_tempMesh.TryGetValue(smr, out var oldTmp))
            {
                if (oldTmp != null) DestroyImmediate(oldTmp);
                _tempMesh.Remove(smr);
            }
            _previewShapeIdx.Remove(smr);
        }
    }

    private static string ResolveUniquePreviewShapeName(Mesh mesh)
    {
        string name = PREVIEW_SHAPE_BASE;
        int suffix = 0;
        while (mesh.GetBlendShapeIndex(name) >= 0)
        {
            suffix++;
            name = $"{PREVIEW_SHAPE_BASE}_{suffix}";
        }
        return name;
    }

    /// <summary>
    /// origMesh を完全複製し、Mix デルタを 1 フレームの Blendshape として追加した TempMesh を返す。
    /// ・Instantiate を用いることで全 UV(UV1-8)・ボーンウェイト(>4本対応)・サブメッシュトポロジー・
    ///   既存 Blendshape を高速かつ欠損なく複製する
    /// ・HideAndDontSave → プロジェクトに一切保存されない
    /// </summary>
    private Mesh BuildTempMesh(Mesh origMesh, string previewShapeName)
    {
        if (origMesh == null || origMesh.vertexCount == 0) return null;

        AccumulateMixDeltas(origMesh, out Vector3[] dV, out Vector3[] dN, out Vector3[] dT, out _);

        Mesh tmp = Instantiate(origMesh);
        tmp.name = origMesh.name + "_MixPreview";
        tmp.hideFlags = HideFlags.HideAndDontSave;

        try
        {
            tmp.AddBlendShapeFrame(previewShapeName, 100f, dV, dN, dT);
            tmp.RecalculateBounds();
            return tmp;
        }
        catch
        {
            DestroyImmediate(tmp);
            throw;
        }
    }

    /// <summary>
    /// プレビュー停止。プレビュー用 Weight を 0 に戻し、元の sharedMesh を復元してから TempMesh を破棄。
    /// </summary>
    private void StopPreview()
    {
        foreach (var kv in _origMesh)
        {
            RestorePreviewForSMR(kv.Key, kv.Value);
        }

        DestroyTempMeshes();
        _origMesh.Clear();
        _previewShapeIdx.Clear();

        if (_previewing)
        {
            _previewing = false;
            SceneView.RepaintAll();
        }
    }

    private void DestroyTempMeshes()
    {
        foreach (var kv in _tempMesh)
        {
            if (kv.Value != null)
                DestroyImmediate(kv.Value);
        }
        _tempMesh.Clear();
    }

    // ─────────────────────────────────────────────────────────
    //  BlendShape デルタ合成（単一フレーム / マルチフレーム両対応）
    // ─────────────────────────────────────────────────────────

    private void AccumulateMixDeltas(
        Mesh mesh,
        out Vector3[] dV,
        out Vector3[] dN,
        out Vector3[] dT,
        out bool any)
    {
        int vc = mesh.vertexCount;
        dV = new Vector3[vc];
        dN = new Vector3[vc];
        dT = new Vector3[vc];
        any = false;

        if (_bsNames == null || _enabled == null || _weights == null || vc == 0)
            return;

        var tV = new Vector3[vc];
        var tN = new Vector3[vc];
        var tTan = new Vector3[vc];
        Vector3[] pV = null;
        Vector3[] pN = null;
        Vector3[] pTan = null;

        int count = Mathf.Min(_bsNames.Count, Mathf.Min(_enabled.Length, _weights.Length));
        for (int si = 0; si < count; si++)
        {
            if (!_enabled[si]) continue;
            float w = _weights[si];
            if (float.IsNaN(w) || float.IsInfinity(w) || Mathf.Approximately(w, 0f)) continue;

            int idx = mesh.GetBlendShapeIndex(_bsNames[si]);
            if (idx < 0) continue;

            int fc = mesh.GetBlendShapeFrameCount(idx);
            if (fc <= 0) continue;

            if (fc == 1)
            {
                float fw = mesh.GetBlendShapeFrameWeight(idx, 0);
                if (fw <= 0f || Mathf.Approximately(fw, 0f)) continue;

                mesh.GetBlendShapeFrameVertices(idx, 0, tV, tN, tTan);
                float t = w / fw;
                for (int v = 0; v < vc; v++)
                {
                    dV[v] += tV[v] * t;
                    dN[v] += tN[v] * t;
                    dT[v] += tTan[v] * t;
                }
                any = true;
            }
            else
            {
                // マルチフレーム（中間フレーム・負ウェイトフレーム含む）の区分線形補間
                // w > 0 の範囲では、暗黙のニュートラル (weight=0, delta=0) を下端として補間する
                int upperIdx = -1;
                for (int fi = 0; fi < fc; fi++)
                {
                    float fw = mesh.GetBlendShapeFrameWeight(idx, fi);
                    if (fw > 0f && w <= fw)
                    {
                        upperIdx = fi;
                        break;
                    }
                }

                if (upperIdx < 0)
                {
                    // 全フレームが w 未満: 最終フレームが正のウェイトならそのまま加算、非正なら無視
                    float lastW = mesh.GetBlendShapeFrameWeight(idx, fc - 1);
                    if (lastW <= 0f) continue;

                    mesh.GetBlendShapeFrameVertices(idx, fc - 1, tV, tN, tTan);
                    for (int v = 0; v < vc; v++)
                    {
                        dV[v] += tV[v];
                        dN[v] += tN[v];
                        dT[v] += tTan[v];
                    }
                    any = true;
                }
                else
                {
                    float nextW = mesh.GetBlendShapeFrameWeight(idx, upperIdx);
                    bool hasPositivePrev = upperIdx > 0 && mesh.GetBlendShapeFrameWeight(idx, upperIdx - 1) > 0f;

                    if (!hasPositivePrev)
                    {
                        // ニュートラル (0, delta=0) ～ nextW 間の線形補間（prevW <= 0 の負→正跨ぎも含む）
                        if (Mathf.Approximately(nextW, 0f)) continue;
                        mesh.GetBlendShapeFrameVertices(idx, upperIdx, tV, tN, tTan);
                        float t = w / nextW;
                        for (int v = 0; v < vc; v++)
                        {
                            dV[v] += tV[v] * t;
                            dN[v] += tN[v] * t;
                            dT[v] += tTan[v] * t;
                        }
                        any = true;
                    }
                    else
                    {
                        float prevW = mesh.GetBlendShapeFrameWeight(idx, upperIdx - 1);
                        float span = nextW - prevW;
                        float alpha = Mathf.Approximately(span, 0f) ? 1f : (w - prevW) / span;
                        float oneMinus = 1f - alpha;

                        if (pV == null)
                        {
                            pV = new Vector3[vc];
                            pN = new Vector3[vc];
                            pTan = new Vector3[vc];
                        }

                        mesh.GetBlendShapeFrameVertices(idx, upperIdx - 1, pV, pN, pTan);
                        mesh.GetBlendShapeFrameVertices(idx, upperIdx, tV, tN, tTan);

                        for (int v = 0; v < vc; v++)
                        {
                            dV[v] += pV[v] * oneMinus + tV[v] * alpha;
                            dN[v] += pN[v] * oneMinus + tN[v] * alpha;
                            dT[v] += pTan[v] * oneMinus + tTan[v] * alpha;
                        }
                        any = true;
                    }
                }
            }
        }
    }

    // ─────────────────────────────────────────────────────────
    //  コアロジック
    // ─────────────────────────────────────────────────────────

    private void CollectSMRsFromRoot()
    {
        if (_previewing) StopPreview();
        _smrList.Clear();
        _smrEnabled.Clear();
        if (_rootObject == null)
        {
            RefreshBSList();
            return;
        }

        var found = _rootObject.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        _smrList.AddRange(found);
        for (int i = 0; i < _smrList.Count; i++)
            _smrEnabled.Add(true);

        RefreshBSList();
        SetStatus($"{_smrList.Count} 件の SMR を検出しました", MessageType.Info);
    }

    private void RefreshBSList()
    {
        var actives = ActiveSMRs();
        if (actives.Count == 0)
        {
            _bsNames.Clear();
            _weights = Array.Empty<float>();
            _enabled = Array.Empty<bool>();
            Repaint();
            return;
        }

        var nameSet = new HashSet<string>();
        foreach (var smr in actives)
        {
            if (smr == null || smr.sharedMesh == null) continue;
            // プレビュー中は origMesh を参照して正しいシェイプリストを得る
            Mesh m = (_previewing && _origMesh.TryGetValue(smr, out var orig) && orig != null)
                ? orig
                : smr.sharedMesh;
            for (int i = 0; i < m.blendShapeCount; i++)
                nameSet.Add(m.GetBlendShapeName(i));
        }

        var oldNames = _bsNames;
        var oldWeights = _weights;
        var oldEnabled = _enabled;

        _bsNames = nameSet.OrderBy(n => n, StringComparer.Ordinal).ToList();
        _weights = new float[_bsNames.Count];
        _enabled = new bool[_bsNames.Count];

        var oldIndexMap = new Dictionary<string, int>(oldNames != null ? oldNames.Count : 0);
        if (oldNames != null)
        {
            for (int i = 0; i < oldNames.Count; i++)
                oldIndexMap[oldNames[i]] = i;
        }

        for (int i = 0; i < _bsNames.Count; i++)
        {
            if (oldIndexMap.TryGetValue(_bsNames[i], out int oi)
                && oldWeights != null && oi < oldWeights.Length
                && oldEnabled != null && oi < oldEnabled.Length)
            {
                _weights[i] = oldWeights[oi];
                _enabled[i] = oldEnabled[oi];
            }
        }

        Repaint();
    }

    private void BakeMix()
    {
        string shapeName = string.IsNullOrEmpty(_newShapeName) ? "" : _newShapeName.Trim();
        if (string.IsNullOrEmpty(shapeName))
        {
            SetStatus("新規シェイプ名を入力してください。", MessageType.Warning);
            return;
        }

        // プレビュー中は停止してから書き込み（TempMesh 参照ではなく元 Mesh を複製する）
        if (_previewing) StopPreview();

        var actives = ActiveSMRs();
        var targets = new List<SkinnedMeshRenderer>();
        foreach (var smr in actives)
        {
            if (smr == null || smr.sharedMesh == null) continue;
            if (MeshMatchesAnyActiveWeight(smr.sharedMesh))
                targets.Add(smr);
        }

        if (targets.Count == 0)
        {
            SetStatus("対象のブレンドシェイプを含むメッシュが見つかりませんでした。", MessageType.Warning);
            return;
        }

        int ok = 0;
        var errors = new List<string>();
        var reservedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Undo.SetCurrentGroupName("New Blendshape From Mix");
        int undoGroup = Undo.GetCurrentGroup();

        try
        {
            for (int i = 0; i < targets.Count; i++)
            {
                var smr = targets[i];
                EditorUtility.DisplayProgressBar(
                    "New Blendshape From Mix",
                    $"ベイク中: {smr.name} ({i + 1}/{targets.Count})",
                    (float)(i + 1) / targets.Count);

                string err = BakeMixToMeshFile(smr, shapeName, reservedPaths);
                if (err == null) ok++;
                else errors.Add($"{smr.name}: {err}");
            }

            if (ok > 0)
            {
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
            }
        }
        finally
        {
            Undo.CollapseUndoOperations(undoGroup);
            EditorUtility.ClearProgressBar();
        }

        RefreshBSList();

        if (errors.Count == 0)
        {
            SetStatus($"{ok} 件のメッシュに「{shapeName}」を適用完了", MessageType.Info);
        }
        else
        {
            string summary = $"{ok} 件適用完了（{errors.Count} 件エラー: {errors[0]}）";
            if (errors.Count > 1) summary += $" 他 {errors.Count - 1} 件（詳細は Console を確認）";
            Debug.LogWarning("[NewBlendshapeFromMix] ベイクエラー詳細:\n" + string.Join("\n", errors));
            SetStatus(summary, MessageType.Warning);
        }
    }

    /// <summary>
    /// 非破壊モード: 元 Mesh を複製 → シェイプキー追加 → .mesh として保存 → SMR に割り当て
    /// 元の FBX/Mesh アセットは一切変更しない。
    /// ファイル名は "元名_Mix-000.mesh" 形式で連番。
    /// </summary>
    private string BakeMixToMeshFile(SkinnedMeshRenderer smr, string shapeName, HashSet<string> reservedPaths)
    {
        if (smr == null) return "SMR が無効です";
        if (EditorUtility.IsPersistent(smr))
            return "Prefab アセット上の SMR には直接適用できません（シーン上のオブジェクトを指定してください）";

        var srcMesh = smr.sharedMesh;
        if (srcMesh == null) return "Mesh が設定されていません";
        if (srcMesh.vertexCount == 0) return "頂点数が 0 のメッシュです";

        // 複製・計算前に同名チェック（無駄な処理とリークを防止）
        if (srcMesh.GetBlendShapeIndex(shapeName) >= 0)
            return $"「{shapeName}」は既に存在します";

        Vector3[] dV, dN, dT;
        bool any;
        try
        {
            AccumulateMixDeltas(srcMesh, out dV, out dN, out dT, out any);
        }
        catch (Exception ex)
        {
            return $"メッシュの読み取りに失敗しました（Read/Write 設定等を確認してください）: {ex.Message}";
        }

        if (!any) return "ウェイトが0でないシェイプが存在しません";

        // ── Step1: 保存先パスを決定・検証 ──
        string srcPath = AssetDatabase.GetAssetPath(srcMesh);
        string saveDir = ResolveSaveDir(srcPath);
        if (!EnsureFolder(saveDir))
            return $"保存先フォルダを作成できませんでした: {saveDir}";

        string rawBase = string.IsNullOrEmpty(srcPath)
            ? srcMesh.name
            : Path.GetFileNameWithoutExtension(srcPath);
        string srcNameNoExt = SanitizeFileName(StripMixSuffix(rawBase));

        int mixNum = ResolveNextMixNumber(saveDir, srcNameNoExt, ".mesh");
        string newFileName;
        string assetPath;
        do
        {
            newFileName = $"{srcNameNoExt}_Mix-{mixNum:D3}.mesh";
            assetPath = saveDir + "/" + newFileName;
            mixNum++;
        }
        while (reservedPaths.Contains(assetPath)
            || !string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(assetPath))
            || File.Exists(ToAbsoluteProjectPath(assetPath)));

        // ── Step2: 元 Mesh を完全複製して新規シェイプキーを追加 ──
        Mesh newMesh = null;
        bool assetCreated = false;
        try
        {
            newMesh = Instantiate(srcMesh);
            newMesh.hideFlags = HideFlags.None;
            newMesh.name = Path.GetFileNameWithoutExtension(newFileName);

            newMesh.AddBlendShapeFrame(shapeName, 100f, dV, dN, dT);
            newMesh.RecalculateBounds();

            // ── Step3: .mesh アセットとして保存 ──
            AssetDatabase.CreateAsset(newMesh, assetPath);
            assetCreated = true;
            reservedPaths.Add(assetPath);

            // ── Step4: SMR の sharedMesh を新しい .mesh に差し替え ──
            Undo.RecordObject(smr, $"Assign .mesh: {assetPath}");
            smr.sharedMesh = newMesh;
            PrefabUtility.RecordPrefabInstancePropertyModifications(smr);
            EditorUtility.SetDirty(smr);

            Debug.Log($"[NewBlendshapeFromMix] .mesh 保存完了: {assetPath}");
            return null;
        }
        catch (Exception ex)
        {
            if (newMesh != null && !assetCreated)
                DestroyImmediate(newMesh);
            return $"保存に失敗しました: {ex.Message}";
        }
    }

    // ─────────────────────────────────────────────────────────
    //  ファイル保存ユーティリティ
    // ─────────────────────────────────────────────────────────

    private static bool TryConvertToAssetsRelativePath(string absolutePath, out string assetsRelativePath)
    {
        assetsRelativePath = null;
        if (string.IsNullOrEmpty(absolutePath)) return false;

        string dataPath = Application.dataPath.Replace("\\", "/").TrimEnd('/');
        string normalized = absolutePath.Replace("\\", "/").TrimEnd('/');

        if (string.Equals(normalized, dataPath, StringComparison.OrdinalIgnoreCase))
        {
            assetsRelativePath = "Assets";
            return true;
        }
        if (normalized.StartsWith(dataPath + "/", StringComparison.OrdinalIgnoreCase))
        {
            assetsRelativePath = "Assets" + normalized.Substring(dataPath.Length);
            return true;
        }
        return false;
    }

    private static string ToAbsoluteProjectPath(string assetPath)
    {
        string projectRoot = Path.GetDirectoryName(Application.dataPath).Replace("\\", "/");
        return projectRoot + "/" + assetPath.Replace("\\", "/");
    }

    private static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Mesh";
        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = name;
        for (int i = 0; i < invalid.Length; i++)
            cleaned = cleaned.Replace(invalid[i], '_');
        cleaned = cleaned.Trim();
        return string.IsNullOrEmpty(cleaned) ? "Mesh" : cleaned;
    }

    /// <summary>
    /// 保存先ディレクトリを解決する。ユーザー指定があればそれ、なければ元ファイルと同じフォルダ。
    /// Assets 配下にならない場合（Packages 内やビルトイン Mesh 等）は "Assets" にフォールバックする。
    /// </summary>
    private string ResolveSaveDir(string srcAssetPath)
    {
        string candidate = null;
        if (!string.IsNullOrEmpty(_fileSavePath))
        {
            candidate = _fileSavePath.Replace("\\", "/").TrimEnd('/');
        }
        else if (!string.IsNullOrEmpty(srcAssetPath))
        {
            string dir = Path.GetDirectoryName(srcAssetPath);
            if (!string.IsNullOrEmpty(dir))
                candidate = dir.Replace("\\", "/").TrimEnd('/');
        }

        if (string.IsNullOrEmpty(candidate))
            return "Assets";

        if (string.Equals(candidate, "Assets", StringComparison.Ordinal)
            || candidate.StartsWith("Assets/", StringComparison.Ordinal))
            return candidate;

        return "Assets";
    }

    /// <summary>
    /// フォルダが存在しなければ再帰的に作成する。
    /// </summary>
    private static bool EnsureFolder(string folderPath)
    {
        if (string.IsNullOrEmpty(folderPath)) return false;
        if (AssetDatabase.IsValidFolder(folderPath)) return true;

        string[] parts = folderPath.Split('/');
        if (parts.Length == 0 || !string.Equals(parts[0], "Assets", StringComparison.Ordinal))
            return false;

        string current = parts[0]; // "Assets"
        for (int i = 1; i < parts.Length; i++)
        {
            if (string.IsNullOrEmpty(parts[i])) continue;
            string next = current + "/" + parts[i];
            if (!AssetDatabase.IsValidFolder(next))
            {
                string guid = AssetDatabase.CreateFolder(current, parts[i]);
                if (string.IsNullOrEmpty(guid)) return false;
            }
            current = next;
        }
        return AssetDatabase.IsValidFolder(current);
    }

    /// <summary>
    /// 指定フォルダ内の既存ファイルから「元名_Mix-NNN.ext」形式の最大番号を探し、
    /// 次に使うべき番号を返す。
    /// </summary>
    private static int ResolveNextMixNumber(string dir, string baseName, string ext)
    {
        if (!AssetDatabase.IsValidFolder(dir)) return 0;

        int maxNum = -1;
        string prefix = baseName + "_Mix-";

        string[] guids = AssetDatabase.FindAssets("", new[] { dir });
        foreach (string guid in guids)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            string fileName = Path.GetFileName(path);

            if (!fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (!fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) continue;

            int numLen = fileName.Length - prefix.Length - ext.Length;
            if (numLen <= 0) continue;

            string numPart = fileName.Substring(prefix.Length, numLen);
            if (int.TryParse(numPart, out int num) && num > maxNum)
                maxNum = num;
        }

        return maxNum + 1;
    }

    /// <summary>
    /// 「Name_Mix-000」のような _Mix-NNN サフィックスを全て剥ぎ取り、元のベース名を返す。
    /// 二回以上の連続適用でサフィックスが重ならないようこれで防ぐ。
    /// </summary>
    private static string StripMixSuffix(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";

        const string marker = "_Mix-";
        int idx;
        while ((idx = name.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            string rest = name.Substring(idx + marker.Length);
            if (Regex.IsMatch(rest, @"^\d+$"))
                name = name.Substring(0, idx);
            else
                break;
        }
        return name;
    }

    // ─────────────────────────────────────────────────────────
    //  ユーティリティ
    // ─────────────────────────────────────────────────────────

    private void SyncSMREnabled()
    {
        while (_smrEnabled.Count < _smrList.Count)
            _smrEnabled.Add(true);
        if (_smrEnabled.Count > _smrList.Count)
            _smrEnabled.RemoveRange(_smrList.Count, _smrEnabled.Count - _smrList.Count);
    }

    /// <summary>
    /// 有効な SMR を重複を除いて返す。
    /// </summary>
    private List<SkinnedMeshRenderer> ActiveSMRs()
    {
        SyncSMREnabled();
        var result = new List<SkinnedMeshRenderer>();
        var seen = new HashSet<SkinnedMeshRenderer>();
        for (int i = 0; i < _smrList.Count; i++)
        {
            var smr = _smrList[i];
            if (smr == null || !_smrEnabled[i]) continue;
            if (seen.Add(smr))
                result.Add(smr);
        }
        return result;
    }

    private bool HasAnyNonZeroEnabledWeight()
    {
        if (_enabled == null || _weights == null) return false;
        int count = Mathf.Min(_enabled.Length, _weights.Length);
        for (int i = 0; i < count; i++)
        {
            if (_enabled[i] && !Mathf.Approximately(_weights[i], 0f))
                return true;
        }
        return false;
    }

    private bool MeshMatchesAnyActiveWeight(Mesh m)
    {
        if (m == null || _bsNames == null || _enabled == null || _weights == null) return false;
        int count = Mathf.Min(_bsNames.Count, Mathf.Min(_enabled.Length, _weights.Length));
        for (int si = 0; si < count; si++)
        {
            if (!_enabled[si] || Mathf.Approximately(_weights[si], 0f)) continue;
            if (m.GetBlendShapeIndex(_bsNames[si]) >= 0)
                return true;
        }
        return false;
    }

    /// <summary>
    /// 現在の Mix 設定で変更が入るメッシュの表示用リストを返す。
    /// 各 SMR の Mesh が、有効かつ Weight > 0 の Blendshape を 1 つでも持つかチェック。
    /// </summary>
    private List<string> GetAffectedMeshList(
        string trimmedShapeName,
        out bool anyDuplicateName,
        out bool anyPersistentSmr)
    {
        var result = new List<string>();
        anyDuplicateName = false;
        anyPersistentSmr = false;
        if (_enabled == null || _bsNames.Count == 0) return result;

        foreach (var smr in ActiveSMRs())
        {
            if (smr == null || smr.sharedMesh == null) continue;

            if (EditorUtility.IsPersistent(smr))
            {
                anyPersistentSmr = true;
                continue;
            }

            Mesh m = (_previewing && _origMesh.TryGetValue(smr, out var orig) && orig != null)
                ? orig
                : smr.sharedMesh;

            if (!MeshMatchesAnyActiveWeight(m)) continue;

            bool isDup = !string.IsNullOrEmpty(trimmedShapeName)
                && m.GetBlendShapeIndex(trimmedShapeName) >= 0;
            if (isDup) anyDuplicateName = true;

            string meshName = m.name;
            string assetPath = AssetDatabase.GetAssetPath(m);
            string dupTag = isDup ? "  [同名あり]" : "";
            string display = string.IsNullOrEmpty(assetPath)
                ? $"  {smr.name}  →  {meshName}{dupTag}"
                : $"  {smr.name}  →  {meshName}  ({assetPath}){dupTag}";
            result.Add(display);
        }

        return result;
    }

    private void SetEnabledForIndices(List<int> indices, bool value)
    {
        if (_enabled == null || indices == null) return;
        bool changed = false;
        for (int i = 0; i < indices.Count; i++)
        {
            int idx = indices[i];
            if (idx >= 0 && idx < _enabled.Length && _enabled[idx] != value)
            {
                _enabled[idx] = value;
                changed = true;
            }
        }
        if (changed && _previewing) ApplyPreview();
    }

    private void ResetWeights()
    {
        if (_weights == null) return;
        bool changed = false;
        for (int i = 0; i < _weights.Length; i++)
        {
            if (!Mathf.Approximately(_weights[i], 0f))
            {
                _weights[i] = 0f;
                changed = true;
            }
        }
        if (changed && _previewing) ApplyPreview();
    }

    private void SetStatus(string msg, MessageType t)
    {
        _statusMessage = msg;
        _statusType = t;
        Repaint();
    }
}
#endif
