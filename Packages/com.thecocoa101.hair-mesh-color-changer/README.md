# Hair Mesh Color Changer

髪メッシュの一本一本（アイランド / 房）を SceneView 上でクリック選択（Blender の編集モード `L` キー風リンク選択）し、4 つの基本色彩調整スライダー（色相・彩度・明度・コントラスト）で部分的に髪色を変更したり、lilToon 用のマスクテクスチャ（`.png`）を生成・自動設定する Unity エディタ拡張ツール（`v0.2.0` / Cocoa's Toolbox）です。

- **メニュー**: `Tools > Cocoa's Toolbox > Hair Mesh Color Changer` / Hierarchy・Renderer 右クリック `Cocoa's Toolbox > Hair Mesh Color Changer`
- **依存パッケージ**: `com.thecocoa101.hair-mesh-core` (`>=0.2.0`)

> [!WARNING]
> **注意事項・免責事項**  
> 本ツールは**バイブコーディング（AI コード生成）**によって作成された実験的・個人向けツールです。  
> 必ずプロジェクトやアセットのバックアップを取った上で自己責任にてご利用ください。

## 主な特徴

- **非破壊テクスチャ出力＆Linear プロジェクト対応**: 元テクスチャを上書きせず `*_HairColor-000.png` として新規保存。非 Readable テクスチャや Linear カラースペースでも色ズレせずに高精度出力します。
- **UV 重複対策（SubMesh 分割）**: 左右ミラーなどで UV が重なっている房だけ色を変えたい場合、選択アイランドを新 SubMesh スロットへ分離して安全にマテリアルを割り当てます。
- **lilToon 2nd マスク生成＆自動設定**: 指定解像度（`MatchSource` / `1024` / `2048` / `4096`）を縮小せずにインポート設定し、lilToon の `_Main2ndBlendMask` へ自動適用できます（非対応シェーダー時は事前警告）。
- **安全なライブプレビュー＆Undo**: シーン／Prefab 保存・Play Mode・ウィンドウ終了時にプレビューを自動復元し、スライダー操作・保存適用の Undo（`Ctrl+Z`）に対応します。

## How To Use

1. **`Tools > Cocoa's Toolbox > Hair Mesh Color Changer`** を開きます（対象の髪オブジェクトを Hierarchy で右クリックして開くこともできます）。
2. **ターゲット** に髪メッシュを持つオブジェクトまたは `SkinnedMeshRenderer` / `MeshRenderer` を設定し、対象マテリアルスロットを選びます。
3. **SceneView 上で色を変えたい髪の房をクリック**（またはドラッグ選択）します。ウィンドウ内の UV テクスチャビュワーからも確認・選択できます。
   - UV 重複がある場合は警告が表示されるため、必要に応じて **UV 重複対策（SubMesh 分割）** を選択してください。
4. **色彩調整スライダー**（色相・彩度・明度・コントラスト・オプションの色乗せ）を調整し、SceneView のライブプレビューで確認します。
5. 用途に応じて出力ボタンを押します：
   - **色変更テクスチャを保存して適用**: 新しい `.png` とマテリアルを非破壊生成して適用します。
   - **lilToon 用マスクテクスチャを生成**: 選択箇所の白黒マスク `.png` を出力（必要なら lilToon 2nd マスクへ自動設定）します。

## 動作環境

- Unity `2022.3` LTS 以降（Editor 専用）
- `com.thecocoa101.hair-mesh-core` (`>=0.2.0`)

## ライセンス

[MIT License](LICENSE.md)
