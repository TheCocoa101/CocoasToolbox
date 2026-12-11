# Hair Mesh Core

`Hair Mesh Color Changer` / `Hair Mesh Deleter` が共通で使用する、メッシュアイランド解析・ポーズ追従レイキャスト・UV テクスチャビュワー・SceneView オーバーレイ描画・Linear/sRGB テクスチャ処理を提供する共通コアライブラリ（`v0.2.0` / Cocoa's Toolbox）です。

> [!WARNING]
> **注意事項・免責事項**  
> 本ツールは**バイブコーディング（AI コード生成）**によって作成された実験的・個人向けツールです。  
> 必ずプロジェクトやアセットのバックアップを取った上で自己責任にてご利用ください。

## 主な機能（内部共有基盤）

- **ポーズ・BlendShape 追従レイキャスト (`HairMeshContext`)**: ボーン変形・BlendShape・非一様／負スケールを自動検知してワールド座標と AABB を更新し、SceneView 上で髪メッシュの各房（アイランド）を高精度にクリック選択できます。
- **マルチタイル UV 対応 (`HairTextureUVViewer` / `HairTextureProcessor`)**: `[0..1]` 範囲外（ミラー配置された `[1..2]` 等）やタイル境界を跨ぐ UV でもラップ表示・クリック選択・マスクラスタライズ（保護付きパディング＆フェザー）に対応します。
- **Linear / sRGB 正確読取**: 非 Readable テクスチャや Linear カラースペースプロジェクトでも、`GL.sRGBWrite` を適切に制御してガンマズレなく sRGB ピクセルを取得します。
- **安全なオーバーレイ管理 (`HairSceneOverlayRenderer`)**: Domain Reload 時のマテリアル自動破棄と SceneView HUD 領域のクリック貫通防止を備えています。

## How To Use

本パッケージは単体メニューを持たない共通ライブラリです。

- **VCC / ALCOM で導入する場合**: `Hair Mesh Color Changer` または `Hair Mesh Deleter` をインストールすると依存パッケージとして自動的に追加されます。
- **Git URL で手動導入する場合**: `Hair Mesh Color Changer` / `Hair Mesh Deleter` と合わせて `Packages/com.thecocoa101.hair-mesh-core` を導入してください。

## 動作環境

- Unity `2022.3` LTS 以降（Editor 専用）

## ライセンス

[MIT License](LICENSE.md)
