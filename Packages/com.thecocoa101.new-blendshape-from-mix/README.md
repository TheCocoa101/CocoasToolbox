# New Blendshape From Mix

複数の BlendShape を任意のウェイトでリアルタイムプレビューしながら合成し、元の FBX / Mesh を変更せず非破壊で新しい `.mesh` アセットとしてベイク保存する Unity エディタ拡張ツール（`v0.2.0` / Cocoa's Toolbox）です。

- **メニュー**: `Tools > Cocoa's Toolbox > New Blendshape From Mix`

> [!WARNING]
> **注意事項・免責事項**  
> 本ツールは**バイブコーディング（AI コード生成）**によって作成された実験的・個人向けツールです。  
> 必ずプロジェクトやアセットのバックアップを取った上で自己責任にてご利用ください。

## 主な特徴

- **非破壊 `.mesh` ベイク**: 元の FBX / Mesh は一切書き換えず、全 UV チャンネル（UV1〜UV8）・全ボーンウェイト・既存 BlendShape を保持した新しい `.mesh` アセットを生成して差し替えます。
- **マルチフレーム BlendShape 対応**: 負値フレームや複数フレームを持つ BlendShape でも、中立値（0）を含む区間補間で正確に合成します。
- **安全なリアルタイムプレビュー**: Play Mode 開始・シーン保存（`Ctrl+S`）・ウィンドウ終了時にプレビュー用一時メッシュとウェイトを自動で元に戻します。

## How To Use

1. Unity 上部メニューから **`Tools > Cocoa's Toolbox > New Blendshape From Mix`** を開きます。
2. **① ターゲット設定** で、アバターのルート GameObject（一括モード）または個別の `SkinnedMeshRenderer` を指定し、対象メッシュにチェックを入れます。
3. **② BlendShape ミックス設定** で合成したいシェイプキーにチェックを入れ、スライダーでウェイトを調整します。
   - **リアルタイムプレビュー** を ON にすると、SceneView 上で合成結果を確認しながら調整できます。
   - 検索フィルタ・一括 ON/OFF・ウェイトのリセットボタンも利用できます。
4. **③ 保存・ベイク設定** で新しい BlendShape 名と保存先フォルダ（`Assets/` 配下、空欄なら元メッシュと同じフォルダ）を指定します。
5. **ベイクして保存** ボタンを押すと、新しい `.mesh` アセット（`*_Mix-000.mesh`）が作成されて対象 SMR に適用されます。`Ctrl+Z` で差し替えを元に戻せます。

## 動作環境

- Unity `2022.3` LTS 以降（Editor 専用）

## ライセンス

[MIT License](LICENSE.md)
