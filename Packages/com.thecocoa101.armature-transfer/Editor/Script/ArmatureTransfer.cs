#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Armature Transfer — Cocoa's Toolbox
/// 素体側の Armature の Transform 情報（Position/Rotation/Scale）を
/// 衣装側の Armature の同名ボーンにコピーする。
/// ボーンに付属したコンポーネントのコピーも対応。
/// VRC PhysBone (Collider含む) は別途独立オプションとして用意。
/// </summary>
public class ArmatureTransfer : EditorWindow
{
    // ─────────────────────────────────────────────────────────
    //  型検索キャッシュ（ドメインリロード時に自動リセット）
    // ─────────────────────────────────────────────────────────

    private static readonly Dictionary<string, Type> _componentTypeCache = new Dictionary<string, Type>();

    // ─────────────────────────────────────────────────────────
    //  Source / Destination
    // ─────────────────────────────────────────────────────────

    private Transform _srcArmature = null;   // コピー元（素体）の Armature
    private Transform _dstArmature = null;   // コピー先（衣装）の Armature

    // ─────────────────────────────────────────────────────────
    //  Transform オプション
    // ─────────────────────────────────────────────────────────

    private bool _copyPos   = true;
    private bool _copyRot   = true;
    private bool _copyScale = true;

    // ─────────────────────────────────────────────────────────
    //  コンポーネントコピーオプション（汎用）
    // ─────────────────────────────────────────────────────────

    private bool _copyComponents = false;
    // VRCPhysBone / VRCPhysBoneCollider / Transform 以外の
    // 全コンポーネントを自動的にコピーする

    // ─────────────────────────────────────────────────────────
    //  VRC PhysBone オプション
    // ─────────────────────────────────────────────────────────

    private bool _copyPhysBone = false;

    // ─────────────────────────────────────────────────────────
    //  不足オブジェクトのコピーオプション
    // ─────────────────────────────────────────────────────────

    private bool _copyMissingObjects = false;

    // ─────────────────────────────────────────────────────────
    //  UI 状態
    // ─────────────────────────────────────────────────────────

    private Vector2 _scroll;
    private string _statusMessage = "";
    private MessageType _statusType = MessageType.Info;

    // ─────────────────────────────────────────────────────────
    //  結果ログ（開閉式）
    // ─────────────────────────────────────────────────────────

    private bool _foldLog = false;
    private readonly List<string> _logLines = new List<string>();

    // ─────────────────────────────────────────────────────────
    //  メニュー登録
    // ─────────────────────────────────────────────────────────

    [MenuItem("Tools/Cocoa's Toolbox/Armature Transfer")]
    public static void Open()
    {
        var win = GetWindow<ArmatureTransfer>(false, "Armature Transfer", true);
        win.minSize = new Vector2(380f, 420f);
        win.Show();
    }

    // ─────────────────────────────────────────────────────────
    //  OnGUI
    // ─────────────────────────────────────────────────────────

    private void OnGUI()
    {
        _scroll = EditorGUILayout.BeginScrollView(_scroll);

        DrawHeader();

        EditorGUILayout.Space(4f);

        DrawSourceDestination();

        EditorGUILayout.Space(6f);

        DrawTransformOptions();

        EditorGUILayout.Space(6f);

        DrawComponentOptions();

        EditorGUILayout.Space(6f);

        DrawPhysBoneOptions();

        EditorGUILayout.Space(6f);

        DrawMissingObjectOptions();

        EditorGUILayout.Space(8f);

        DrawApplyButton();

        EditorGUILayout.Space(4f);

        DrawLog();

        EditorGUILayout.EndScrollView();

        // ── ステータスメッセージ ──
        if (!string.IsNullOrEmpty(_statusMessage))
        {
            EditorGUILayout.Space(4f);
            EditorGUILayout.HelpBox(_statusMessage, _statusType);
        }
    }

    // ─────────────────────────────────────────────────────────
    //  ヘッダー
    // ─────────────────────────────────────────────────────────

    private void DrawHeader()
    {
        EditorGUILayout.LabelField("Armature Transfer", EditorStyles.boldLabel);
        EditorGUILayout.LabelField("Cocoa's Toolbox", EditorStyles.miniLabel);
        var rect = GUILayoutUtility.GetRect(0, 1, GUILayout.ExpandWidth(true));
        EditorGUI.DrawRect(rect, EditorStyles.label.normal.textColor * 0.3f);
    }

    // ─────────────────────────────────────────────────────────
    //  Source / Destination
    // ─────────────────────────────────────────────────────────

    private void DrawSourceDestination()
    {
        EditorGUILayout.LabelField("コピー元 / コピー先", EditorStyles.boldLabel);

        using (new EditorGUI.IndentLevelScope())
        {
            _srcArmature = (Transform)EditorGUILayout.ObjectField(
                "Original Armature（素体）", _srcArmature, typeof(Transform), true);
            _dstArmature = (Transform)EditorGUILayout.ObjectField(
                "衣装 Armature", _dstArmature, typeof(Transform), true);
        }

        if (_srcArmature == null || _dstArmature == null)
        {
            EditorGUILayout.HelpBox(
                "素体と衣装それぞれの Armature（Transform）を設定してください。\n" +
                "Original Armature 配下の全ボーンを走査し、衣装側の同名ボーンへコピーします。",
                MessageType.None);
        }
        else if (!ValidateTargets(out string targetError))
        {
            EditorGUILayout.HelpBox(targetError, MessageType.Error);
        }
    }

    // ─────────────────────────────────────────────────────────
    //  Transform オプション
    // ─────────────────────────────────────────────────────────

    private void DrawTransformOptions()
    {
        EditorGUILayout.LabelField("Transform コピー", EditorStyles.boldLabel);

        using (new EditorGUI.IndentLevelScope())
        {
            EditorGUILayout.BeginHorizontal();
            _copyPos   = EditorGUILayout.ToggleLeft("Position", _copyPos, GUILayout.Width(100f));
            _copyRot   = EditorGUILayout.ToggleLeft("Rotation", _copyRot, GUILayout.Width(100f));
            _copyScale = EditorGUILayout.ToggleLeft("Scale",    _copyScale, GUILayout.Width(100f));
            EditorGUILayout.EndHorizontal();
        }
    }

    // ─────────────────────────────────────────────────────────
    //  コンポーネントコピーオプション（汎用）
    // ─────────────────────────────────────────────────────────

    private void DrawComponentOptions()
    {
        EditorGUILayout.LabelField("コンポーネントコピー（汎用）", EditorStyles.boldLabel);

        using (new EditorGUI.IndentLevelScope())
        {
            _copyComponents = EditorGUILayout.ToggleLeft(
                "コンポーネントをコピーする（VRC PhysBone 以外）", _copyComponents);

            if (_copyComponents)
            {
                EditorGUILayout.HelpBox(
                    "ボーンに付属する全コンポーネントをコピーします（同型の既存コンポーネントは上書きされます）。\n" +
                    "VRCPhysBone / VRCPhysBoneCollider は下の専用オプションで制御されるため除外されます。",
                    MessageType.None);
            }
        }
    }

    // ─────────────────────────────────────────────────────────
    //  VRC PhysBone オプション
    // ─────────────────────────────────────────────────────────

    private void DrawPhysBoneOptions()
    {
        EditorGUILayout.LabelField("VRC PhysBone コピー", EditorStyles.boldLabel);

        using (new EditorGUI.IndentLevelScope())
        {
            _copyPhysBone = EditorGUILayout.ToggleLeft(
                "VRC PhysBone をコピーする（PhysBone + Collider）", _copyPhysBone);

            if (_copyPhysBone)
            {
                bool hasPhysBone = FindComponentTypeByName("VRCPhysBone") != null
                    || FindComponentTypeByName("VRCPhysBoneCollider") != null;

                if (!hasPhysBone)
                {
                    EditorGUILayout.HelpBox(
                        "VRCPhysBone / VRCPhysBoneCollider がプロジェクト内に見つかりません。\n" +
                        "VRChat SDK が未導入の可能性があります。",
                        MessageType.Warning);
                }
                else
                {
                    EditorGUILayout.HelpBox(
                        "VRCPhysBone と VRCPhysBoneCollider を同名ボーンにコピーします。\n" +
                        "既存のコンポーネントがある場合は上書きされます。",
                        MessageType.None);
                }
            }
        }
    }

    // ─────────────────────────────────────────────────────────
    //  不足オブジェクトのコピーオプション
    // ─────────────────────────────────────────────────────────

    private void DrawMissingObjectOptions()
    {
        EditorGUILayout.LabelField("不足オブジェクトの処理", EditorStyles.boldLabel);

        using (new EditorGUI.IndentLevelScope())
        {
            _copyMissingObjects = EditorGUILayout.ToggleLeft(
                "コピー先に存在しないオブジェクトを作成する", _copyMissingObjects);

            if (_copyMissingObjects)
            {
                EditorGUILayout.HelpBox(
                    "コピー元にあるがコピー先に同名のオブジェクトが無い場合、\n" +
                    "親ボーンの下に新しいGameObjectを作成してコピーします。",
                    MessageType.None);
            }
        }
    }

    // ─────────────────────────────────────────────────────────
    //  適用ボタン
    // ─────────────────────────────────────────────────────────

    private void DrawApplyButton()
    {
        bool hasAnyOption = _copyPos || _copyRot || _copyScale || _copyComponents || _copyPhysBone || _copyMissingObjects;
        bool targetsValid = ValidateTargets(out _);
        bool canApply = targetsValid && hasAnyOption;

        using (new EditorGUI.DisabledScope(!canApply))
        {
            if (GUILayout.Button("✦  Armature Transfer 適用  ✦", GUILayout.Height(30f)))
            {
                ApplyTransfer();
            }
        }

        if (targetsValid && !hasAnyOption)
        {
            EditorGUILayout.HelpBox(
                "コピーする項目が何も選択されていません。",
                MessageType.Warning);
        }
    }

    // ─────────────────────────────────────────────────────────
    //  ログ表示（開閉式）
    // ─────────────────────────────────────────────────────────

    private void DrawLog()
    {
        if (_logLines.Count == 0) return;

        EditorGUILayout.BeginHorizontal();
        _foldLog = EditorGUILayout.Foldout(_foldLog,
            $"結果ログ ({_logLines.Count} 件)", true);
        if (GUILayout.Button("クリア", EditorStyles.miniButton, GUILayout.Width(48f)))
        {
            _logLines.Clear();
            EditorGUILayout.EndHorizontal();
            return;
        }
        EditorGUILayout.EndHorizontal();

        if (_foldLog)
        {
            using (new EditorGUI.IndentLevelScope())
            {
                foreach (var line in _logLines)
                    EditorGUILayout.LabelField(line, EditorStyles.miniLabel);
            }
        }
    }

    // ─────────────────────────────────────────────────────────
    //  入力バリデーション
    // ─────────────────────────────────────────────────────────

    private bool ValidateTargets(out string errorMessage)
    {
        if (_srcArmature == null)
        {
            errorMessage = "コピー元 Armature が未設定です。";
            return false;
        }
        if (_dstArmature == null)
        {
            errorMessage = "コピー先 Armature が未設定です。";
            return false;
        }
        if (_srcArmature == _dstArmature)
        {
            errorMessage = "コピー元とコピー先に同じオブジェクトが指定されています。";
            return false;
        }
        if (_dstArmature.IsChildOf(_srcArmature) || _srcArmature.IsChildOf(_dstArmature))
        {
            errorMessage = "コピー元とコピー先が親子関係になっています。独立した階層を指定してください。";
            return false;
        }
        if (EditorUtility.IsPersistent(_dstArmature))
        {
            errorMessage = "コピー先に Prefab アセットは直接指定できません。シーン上のオブジェクトを指定してください。";
            return false;
        }

        errorMessage = null;
        return true;
    }

    // ─────────────────────────────────────────────────────────
    //  ロジック — 適用処理
    // ─────────────────────────────────────────────────────────

    private void ApplyTransfer()
    {
        _logLines.Clear();
        _foldLog = true;

        if (!ValidateTargets(out string targetError))
        {
            SetStatus(targetError, MessageType.Warning);
            return;
        }
        if (!_copyPos && !_copyRot && !_copyScale && !_copyComponents && !_copyPhysBone && !_copyMissingObjects)
        {
            SetStatus("コピーする項目が何も選択されていません", MessageType.Warning);
            return;
        }

        // VRC PhysBone 系の型を事前解決（キャッシュ利用）
        Type physBoneType = FindComponentTypeByName("VRCPhysBone");
        Type colliderType = FindComponentTypeByName("VRCPhysBoneCollider");

        var physBoneTypes = new List<Type>();
        if (_copyPhysBone)
        {
            if (physBoneType != null) physBoneTypes.Add(physBoneType);
            if (colliderType != null) physBoneTypes.Add(colliderType);
        }

        // ── コピー先の全ボーンを辞書化（同名ボーン対応のため List で保持）──
        var dstBones = new Dictionary<string, List<Transform>>();
        CollectBonesByName(_dstArmature, dstBones);
        var matchedDstBones = new HashSet<Transform>();

        int totalSrcBones = CountDescendantBones(_srcArmature);
        int processedBones = 0;
        bool showProgress = totalSrcBones >= 50;

        int boneCount = 0;
        int generalCompCount = 0;
        int physBoneCompCount = 0;
        int createdObjCount = 0;
        int warningCount = 0;

        Undo.SetCurrentGroupName("Armature Transfer");
        int undoGroup = Undo.GetCurrentGroup();

        try
        {
            CopyBonesRecursive(
                _srcArmature, _dstArmature, dstBones, matchedDstBones,
                physBoneType, colliderType, physBoneTypes,
                totalSrcBones, showProgress, ref processedBones,
                ref boneCount, ref generalCompCount, ref physBoneCompCount,
                ref createdObjCount, ref warningCount);
        }
        catch (Exception ex)
        {
            warningCount++;
            _logLines.Add($"  [エラー] 処理中に例外が発生しました: {ex.Message}");
            Debug.LogException(ex);
        }
        finally
        {
            Undo.CollapseUndoOperations(undoGroup);
            if (showProgress)
                EditorUtility.ClearProgressBar();
        }

        // ── 結果メッセージ ──
        var parts = new List<string>();
        if (boneCount > 0)
            parts.Add($"{boneCount} ボーンに Transform をコピー");
        if (generalCompCount > 0)
            parts.Add($"{generalCompCount} 件のコンポーネントをコピー");
        if (physBoneCompCount > 0)
            parts.Add($"{physBoneCompCount} 件の VRC PhysBone 系コンポーネントをコピー");
        if (createdObjCount > 0)
            parts.Add($"{createdObjCount} 件のオブジェクトを新規作成");
        if (warningCount > 0)
            parts.Add($"{warningCount} 件の警告");

        string result = string.Join("、", parts);
        MessageType msgType;
        if (parts.Count == 0)
        {
            result = "コピー対象のボーンが見つかりませんでした";
            msgType = MessageType.Warning;
        }
        else
        {
            msgType = warningCount > 0 ? MessageType.Warning : MessageType.Info;
        }

        SetStatus(result, msgType);
        Debug.Log($"[ArmatureTransfer] {result}");
    }

    /// <summary>
    /// src の local Transform 値を dst にそのままコピーする。
    /// 素体・衣装ともに同名のボーン階層を持つ前提のため、
    /// localPosition / localRotation / localScale を直接コピーする。
    /// NaN / Infinity を含む異常値は安全のためコピーしない。
    /// </summary>
    private void CopyLocalTransform(Transform dst, Transform src, bool forceAll = false)
    {
        if (forceAll || _copyPos)
        {
            Vector3 pos = src.localPosition;
            if (IsValidVector3(pos))
                dst.localPosition = pos;
        }

        if (forceAll || _copyRot)
        {
            Quaternion rot = src.localRotation;
            if (IsValidQuaternion(rot))
                dst.localRotation = rot;
        }

        if (forceAll || _copyScale)
        {
            Vector3 scale = src.localScale;
            if (IsValidVector3(scale))
                dst.localScale = scale;
        }
    }

    // ─────────────────────────────────────────────────────────
    //  ボーン名前正規化ユーティリティ
    // ─────────────────────────────────────────────────────────

    /// <summary>
    /// 接頭辞の除去、小文字化、Hip/Hips の揺れなどを吸収した比較用の名前を返す。
    /// </summary>
    private static string NormalizeBoneName(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";

        // 接頭辞（mixamorig: や Armature| など）をカット
        int idx = name.LastIndexOf(':');
        if (idx >= 0) name = name.Substring(idx + 1);
        idx = name.LastIndexOf('|');
        if (idx >= 0) name = name.Substring(idx + 1);

        name = name.ToLowerInvariant().Trim();

        // Hip / Hips の表記揺れを統一
        if (name == "hips") name = "hip";

        return name;
    }

    // ─────────────────────────────────────────────────────────
    //  ボーン収集・マッチング
    // ─────────────────────────────────────────────────────────

    private static int CountDescendantBones(Transform root)
    {
        int count = 0;
        var stack = new Stack<Transform>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            for (int i = 0; i < cur.childCount; i++)
            {
                count++;
                stack.Push(cur.GetChild(i));
            }
        }
        return count;
    }

    private static void CollectBonesByName(Transform root, Dictionary<string, List<Transform>> dict)
    {
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            // Armature ルート自身は辞書に含めない（ルートは dstParent として別途扱う）
            if (t == root) continue;
            string norm = NormalizeBoneName(t.name);
            if (!dict.TryGetValue(norm, out var list))
            {
                list = new List<Transform>();
                dict[norm] = list;
            }
            list.Add(t);
        }
    }

    /// <summary>
    /// 同名ボーンが存在する場合でも階層構造を考慮して最適なコピー先ボーンを解決する。
    /// 優先順位:
    /// 1) dstParent の直下にある未割当の同名ボーン
    /// 2) dstParent 配下にある未割当の同名ボーン
    /// 3) 親ボーン名が一致する未割当の同名ボーン
    /// 4) その他、最初に見つかった未割当の同名ボーン
    /// </summary>
    private static Transform FindMatchingDstBone(
        Transform src,
        Transform dstParent,
        string normName,
        Dictionary<string, List<Transform>> dstMap,
        HashSet<Transform> matchedDstBones,
        out bool alreadyMatchedDuplicate)
    {
        alreadyMatchedDuplicate = false;

        // 1) dstParent の直下の子を最優先
        if (dstParent != null)
        {
            for (int i = 0; i < dstParent.childCount; i++)
            {
                Transform child = dstParent.GetChild(i);
                if (!matchedDstBones.Contains(child) && NormalizeBoneName(child.name) == normName)
                    return child;
            }
        }

        if (!dstMap.TryGetValue(normName, out var candidates) || candidates.Count == 0)
            return null;

        // 未割当の候補のみを抽出
        Transform fallback = null;
        Transform sameParentNameMatch = null;
        string srcParentNorm = src.parent != null ? NormalizeBoneName(src.parent.name) : "";

        for (int i = 0; i < candidates.Count; i++)
        {
            Transform c = candidates[i];
            if (c == null || matchedDstBones.Contains(c)) continue;

            // 2) dstParent 配下の候補
            if (dstParent != null && c.IsChildOf(dstParent))
                return c;

            // 3) 親ボーン名が一致する候補
            if (sameParentNameMatch == null && c.parent != null
                && !string.IsNullOrEmpty(srcParentNorm)
                && NormalizeBoneName(c.parent.name) == srcParentNorm)
            {
                sameParentNameMatch = c;
            }

            // 4) フォールバック候補
            if (fallback == null)
                fallback = c;
        }

        if (sameParentNameMatch != null) return sameParentNameMatch;
        if (fallback != null) return fallback;

        // 候補は存在したが全て既に別ボーンに割当済み
        alreadyMatchedDuplicate = true;
        return null;
    }

    // ─────────────────────────────────────────────────────────
    //  再帰コピー処理
    // ─────────────────────────────────────────────────────────

    private void CopyBonesRecursive(
        Transform src,
        Transform dstParent,
        Dictionary<string, List<Transform>> dstMap,
        HashSet<Transform> matchedDstBones,
        Type physBoneType,
        Type colliderType,
        List<Type> physBoneTypes,
        int totalSrcBones,
        bool showProgress,
        ref int processedBones,
        ref int boneCount,
        ref int generalCompCount,
        ref int physBoneCompCount,
        ref int createdObjCount,
        ref int warningCount)
    {
        if (src == null) return;

        Transform dst = null;
        bool created = false;

        // ルートオブジェクト（ユーザーが指定した Armature 自体）はコピーから除外する
        bool isRoot = (src == _srcArmature);
        string normName = NormalizeBoneName(src.name);

        if (!isRoot)
        {
            processedBones++;
            if (showProgress && (processedBones % 10 == 0 || processedBones == totalSrcBones))
            {
                EditorUtility.DisplayProgressBar(
                    "Armature Transfer",
                    $"処理中: {src.name} ({processedBones}/{totalSrcBones})",
                    totalSrcBones > 0 ? (float)processedBones / totalSrcBones : 1f);
            }

            dst = FindMatchingDstBone(src, dstParent, normName, dstMap, matchedDstBones, out bool duplicateUsed);

            if (dst != null)
            {
                matchedDstBones.Add(dst);
            }
            else if (_copyMissingObjects && dstParent != null)
            {
                // コピー先にオブジェクトが無い場合、新規作成
                var newObj = new GameObject(src.name);
                Undo.RegisterCreatedObjectUndo(newObj, "Armature Transfer: Create " + src.name);
                newObj.transform.SetParent(dstParent, false);
                newObj.SetActive(src.gameObject.activeSelf);

                // 新規オブジェクトはコピー元のローカル Transform で初期化
                CopyLocalTransform(newObj.transform, src, forceAll: true);
                EditorUtility.SetDirty(newObj);

                dst = newObj.transform;
                matchedDstBones.Add(dst);
                if (!dstMap.TryGetValue(normName, out var list))
                {
                    list = new List<Transform>();
                    dstMap[normName] = list;
                }
                list.Add(dst);

                createdObjCount++;
                created = true;
            }
            else
            {
                string reason = duplicateUsed
                    ? "同名ボーンは既に割当済み（重複）"
                    : "コピー先に該当ボーンがありません";
                _logLines.Add($"  {src.name}  [スキップ] {reason}");
            }
        }
        else
        {
            // ルート自身の場合はコピー先のルートを dstParent の引き継ぎ用にする
            dst = dstParent;
        }

        if (dst != null && !isRoot)
        {
            bool transformCopied = false;

            // ── ローカル Transform コピー ──
            if (!created && (_copyPos || _copyRot || _copyScale))
            {
                Undo.RecordObject(dst, "Armature Transfer: " + src.name);
                CopyLocalTransform(dst, src, forceAll: false);
                PrefabUtility.RecordPrefabInstancePropertyModifications(dst);
                EditorUtility.SetDirty(dst);
                boneCount++;
                transformCopied = true;
            }

            // ── 汎用コンポーネントコピー ──
            int genCopied = 0;
            if (_copyComponents)
            {
                genCopied = CopyAllComponents(src, dst, physBoneType, colliderType, ref warningCount);
                generalCompCount += genCopied;
            }

            // ── VRC PhysBone コピー ──
            int pbCopied = 0;
            if (_copyPhysBone && physBoneTypes.Count > 0)
            {
                pbCopied = CopyComponentsByTypes(src, dst, physBoneTypes, ref warningCount);
                physBoneCompCount += pbCopied;
            }

            // ログ出力
            if (created)
            {
                var createdParts = new List<string> { $"新規作成 parent={dstParent.name}" };
                if (genCopied > 0) createdParts.Add($"Component×{genCopied}");
                if (pbCopied > 0)  createdParts.Add($"PhysBone×{pbCopied}");
                _logLines.Add($"  {src.name}  [{string.Join(", ", createdParts)}]");
            }
            else if (transformCopied || genCopied > 0 || pbCopied > 0)
            {
                var logParts = new List<string>();
                if (transformCopied)
                {
                    var items = new List<string>();
                    if (_copyPos)   items.Add("Pos");
                    if (_copyRot)   items.Add("Rot");
                    if (_copyScale) items.Add("Scale");
                    logParts.Add($"Transform({string.Join("/", items)})");
                }
                if (genCopied > 0)
                    logParts.Add($"Component×{genCopied}");
                if (pbCopied > 0)
                    logParts.Add($"PhysBone×{pbCopied}");

                _logLines.Add($"  {src.name} -> {dst.name}  [{string.Join(", ", logParts)}]");
            }
        }

        // 子ボーンを再帰処理
        // dst が確定している場合はそれを次の親として渡す。
        // dst が null（スキップされた場合）は dstParent を引き継ぐことで
        // 孫ボーンのマッチングが途切れないようにする。
        Transform nextParent = dst ?? dstParent;
        int childCount = src.childCount;
        for (int i = 0; i < childCount; i++)
        {
            CopyBonesRecursive(
                src.GetChild(i), nextParent, dstMap, matchedDstBones,
                physBoneType, colliderType, physBoneTypes,
                totalSrcBones, showProgress, ref processedBones,
                ref boneCount, ref generalCompCount, ref physBoneCompCount,
                ref createdObjCount, ref warningCount);
        }
    }

    // ─────────────────────────────────────────────────────────
    //  汎用コンポーネントコピー（VRC PhysBone 以外の全コンポーネント）
    // ─────────────────────────────────────────────────────────

    /// <summary>
    /// VRCPhysBone / VRCPhysBoneCollider / Transform (RectTransform含む) 以外の
    /// 全コンポーネントを src から dst にコピーする。
    /// 同型コンポーネントが複数ある場合も正しくすべてコピーし、既存コンポーネントは可能な限り再利用して上書きする。
    /// </summary>
    private int CopyAllComponents(
        Transform src,
        Transform dst,
        Type physBoneType,
        Type colliderType,
        ref int warningCount)
    {
        var typeOrder = new List<Type>();
        var grouped = new Dictionary<Type, List<Component>>();

        var srcComps = src.GetComponents<Component>();
        foreach (var srcComp in srcComps)
        {
            if (srcComp == null) continue;
            Type compType = srcComp.GetType();

            // Transform / RectTransform は常にスキップ
            if (typeof(Transform).IsAssignableFrom(compType)) continue;

            // VRC PhysBone 系はスキップ（専用オプション側で処理）
            if (physBoneType != null && physBoneType.IsAssignableFrom(compType)) continue;
            if (colliderType != null && colliderType.IsAssignableFrom(compType)) continue;

            if (!grouped.TryGetValue(compType, out var list))
            {
                list = new List<Component>();
                grouped[compType] = list;
                typeOrder.Add(compType);
            }
            list.Add(srcComp);
        }

        int count = 0;
        for (int i = 0; i < typeOrder.Count; i++)
        {
            Type compType = typeOrder[i];
            count += CopyComponentGroup(src, dst, compType, grouped[compType], ref warningCount);
        }
        return count;
    }

    // ─────────────────────────────────────────────────────────
    //  型指定コンポーネントコピー（VRC PhysBone 専用）
    // ─────────────────────────────────────────────────────────

    private int CopyComponentsByTypes(
        Transform src,
        Transform dst,
        List<Type> targetTypes,
        ref int warningCount)
    {
        int count = 0;
        for (int i = 0; i < targetTypes.Count; i++)
        {
            Type baseType = targetTypes[i];
            if (baseType == null) continue;

            var srcComps = src.GetComponents(baseType);
            if (srcComps == null || srcComps.Length == 0) continue;

            // 実際の具象型ごとにグループ化
            var typeOrder = new List<Type>();
            var grouped = new Dictionary<Type, List<Component>>();
            foreach (var c in srcComps)
            {
                if (c == null) continue;
                Type exactType = c.GetType();
                if (!grouped.TryGetValue(exactType, out var list))
                {
                    list = new List<Component>();
                    grouped[exactType] = list;
                    typeOrder.Add(exactType);
                }
                list.Add(c);
            }

            for (int t = 0; t < typeOrder.Count; t++)
            {
                Type exactType = typeOrder[t];
                count += CopyComponentGroup(src, dst, exactType, grouped[exactType], ref warningCount);
            }
        }
        return count;
    }

    /// <summary>
    /// 同一具象型のコンポーネント群を src から dst に安全にコピーする。
    /// ・既存の同型コンポーネントは破棄せず再利用して上書き（Prefab インスタンス・RequireComponent 安全）
    /// ・不足分のみ Undo.AddComponent で追加
    /// ・余剰の既存コンポーネントは破棄可能な場合のみ Undo.DestroyObjectImmediate で削除
    /// </summary>
    private int CopyComponentGroup(
        Transform src,
        Transform dst,
        Type compType,
        List<Component> srcList,
        ref int warningCount)
    {
        // dst 上の完全一致型の既存コンポーネントを収集
        var existingAll = dst.GetComponents(compType);
        var existingList = new List<Component>();
        if (existingAll != null)
        {
            for (int i = 0; i < existingAll.Length; i++)
            {
                if (existingAll[i] != null && existingAll[i].GetType() == compType)
                    existingList.Add(existingAll[i]);
            }
        }

        int copied = 0;
        for (int i = 0; i < srcList.Count; i++)
        {
            Component srcComp = srcList[i];
            if (srcComp == null) continue;

            try
            {
                Component dstComp;
                if (i < existingList.Count)
                {
                    dstComp = existingList[i];
                    Undo.RecordObject(dstComp, "Armature Transfer: " + compType.Name);
                }
                else
                {
                    dstComp = Undo.AddComponent(dst.gameObject, compType);
                }

                if (dstComp == null)
                {
                    warningCount++;
                    _logLines.Add($"  {src.name}  [警告] {compType.Name} を追加できませんでした");
                    continue;
                }

                EditorUtility.CopySerialized(srcComp, dstComp);
                PrefabUtility.RecordPrefabInstancePropertyModifications(dstComp);
                EditorUtility.SetDirty(dstComp);
                EditorUtility.SetDirty(dst.gameObject);
                copied++;
            }
            catch (Exception ex)
            {
                warningCount++;
                _logLines.Add($"  {src.name}  [警告] {compType.Name} のコピーに失敗: {ex.Message}");
            }
        }

        // コピー元より余剰の既存コンポーネントを削除（Prefab 元コンポーネントは破壊できないため保護）
        for (int i = srcList.Count; i < existingList.Count; i++)
        {
            Component extra = existingList[i];
            if (extra == null) continue;

            bool canDestroy = !PrefabUtility.IsPartOfPrefabInstance(extra)
                || PrefabUtility.IsAddedComponentOverride(extra);

            if (canDestroy)
            {
                try
                {
                    Undo.DestroyObjectImmediate(extra);
                }
                catch (Exception ex)
                {
                    warningCount++;
                    _logLines.Add($"  {dst.name}  [警告] 余剰コンポーネント {compType.Name} の削除に失敗: {ex.Message}");
                }
            }
            else
            {
                warningCount++;
                _logLines.Add($"  {dst.name}  [警告] Prefab インスタンス由来の余剰 {compType.Name} は削除できませんでした");
            }
        }

        return copied;
    }

    // ─────────────────────────────────────────────────────────
    //  型名検索（キャッシュ付き）
    // ─────────────────────────────────────────────────────────

    /// <summary>
    /// 型名の短縮形（名前空間なし）でロード済みアセンブリから Component 派生型を検索しキャッシュする。
    /// </summary>
    private static Type FindComponentTypeByName(string typeName)
    {
        if (string.IsNullOrEmpty(typeName)) return null;
        if (_componentTypeCache.TryGetValue(typeName, out Type cached))
            return cached;

        Type found = null;
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try
            {
                types = asm.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types;
            }
            catch
            {
                continue;
            }

            if (types == null) continue;
            for (int i = 0; i < types.Length; i++)
            {
                Type t = types[i];
                if (t != null && t.Name == typeName && typeof(Component).IsAssignableFrom(t))
                {
                    found = t;
                    break;
                }
            }
            if (found != null) break;
        }

        _componentTypeCache[typeName] = found;
        return found;
    }

    // ─────────────────────────────────────────────────────────
    //  ユーティリティ
    // ─────────────────────────────────────────────────────────

    private static bool IsValidFloat(float f) => !float.IsNaN(f) && !float.IsInfinity(f);

    private static bool IsValidVector3(Vector3 v)
        => IsValidFloat(v.x) && IsValidFloat(v.y) && IsValidFloat(v.z);

    private static bool IsValidQuaternion(Quaternion q)
        => IsValidFloat(q.x) && IsValidFloat(q.y) && IsValidFloat(q.z) && IsValidFloat(q.w);

    private void SetStatus(string msg, MessageType t)
    {
        _statusMessage = msg;
        _statusType = t;
        Repaint();
    }
}
#endif
