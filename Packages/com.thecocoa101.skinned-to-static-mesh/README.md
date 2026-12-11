# Skinned To Static Mesh

ボーン変形や BlendShape 変形後の `SkinnedMeshRenderer` を、見た目上の位置・形状を維持したままボーンなしの StaticMesh（`MeshFilter` + `MeshRenderer` / `.mesh` アセット）へ変換・結合する Unity エディタ拡張ツール（`v0.2.0` / Cocoa's Toolbox）です。

- **メニュー**: `Tools > Cocoa's Toolbox > Skinned To Static Mesh` / Hierarchy 右クリック `Cocoa's Toolbox > Skinned To Static Mesh`

> [!WARNING]
> **注意事項・免責事項**  
> 本ツールは**バイブコーディング（AI コード生成）**によって作成された実験的・個人向けツールです。  
> 必ずプロジェクトやアセットのバックアップを取った上で自己責任にてご利用ください。

## 主な特徴

- **高精度な形状・法線・巻き方向保持**: 非一様スケールや負スケール（ミラー反転）下のメッシュでも、`Triangle` / `Quad` の巻き方向と法線・タンジェントを正確に補正して裏返りを防ぎます。65,535 頂点超のメッシュでは `UInt32` インデックスを自動選択します。
- **ボーンなしマルチフレーム BlendShape 対応**: ボーンを持たない BlendShape 専用 SMR でも、負値含むマルチフレーム BlendShape を正確に評価します。
- **安全な InPlace 変換ガード**: ゼロスケール・循環する配置先・Prefab インスタンス（最外ルート確認ダイアログ）を事前検証し、単一ステップの Undo（`Ctrl+Z`）で復元できます。

## How To Use

1. **`Tools > Cocoa's Toolbox > Skinned To Static Mesh`** を開きます（Hierarchy で対象オブジェクトを右クリックして開く／クイック実行も可能です）。
2. 変換したいアバターのルートまたは個別の `SkinnedMeshRenderer` を登録し、対象にチェックを入れます。
3. 変換オプションを設定します：
   - **変換モード**: **複製して生成（推奨・非破壊）** または **その場で変換（InPlace）**
   - **配置先（任意）**: 変換後の StaticMesh を追従させたいボーン（例: `Head` 等）をドラッグ＆ドロップ
   - **メッシュ結合**: 複数 SMR を 1 つの `.mesh` に結合（同一マテリアルを統合可能）
   - **保存先フォルダ**: `Assets/` 配下のフォルダ（未指定時は元メッシュと同フォルダまたは既定フォルダ）
4. **StaticMesh に変換** ボタンを押すと、`.mesh` アセットが保存されてシーン上に StaticMesh が配置されます。

## 動作環境

- Unity `2022.3` LTS 以降（Editor 専用）

## ライセンス

[MIT License](LICENSE.md)
