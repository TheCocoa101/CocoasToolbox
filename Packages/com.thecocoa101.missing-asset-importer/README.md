# Missing Asset Importer

プロジェクト移行（Migrate）先で Missing になっている Prefab・Scene・アセットに対し、元プロジェクトから不足ファイル（および連鎖する依存ファイル）だけを GUID を維持したまま `.unitypackage` 化してインポート画面を開く Unity エディタ拡張ツール（`v0.2.0` / Cocoa's Toolbox）です。

- **メニュー**: `Tools > Cocoa's Toolbox > Missing Asset Importer`

> [!WARNING]
> **注意事項・免責事項**  
> 本ツールは**バイブコーディング（AI コード生成）**によって作成された実験的・個人向けツールです。  
> 必ずプロジェクトやアセットのバックアップを取った上で自己責任にてご利用ください。

## 主な特徴

- **幅広い参照検出**: YAML アセット、Nested / Broken Prefab Variant、ShaderGraph のエスケープ JSON GUID、`.asmdef`/`.asmref` の `GUID:`、シェーダーの `#include` / `#include_with_pragmas`（`Packages/...` 不足パッケージ警告付き）、Scene 上の Missing Script まで連鎖的に追跡します。
- **キャンセル可能なストリーミング解析**: 大規模な元プロジェクトでもメモリを圧迫せずストリーミング走査し、全工程で進捗バーの Cancel に対応します。
- **日本語長パス対応 `.unitypackage` ＆上書き保護**: POSIX PAX/USTAR 拡張ヘッダ対応と原子的書き出しにより日本語・100 バイト超のパスでも破損せず、移行先に別 GUID の同名アセット／ドット含むフォルダが既にある場合は自動リネームして上書きを防ぎます。

## How To Use

1. 移行**先**の Unity プロジェクトで **`Tools > Cocoa's Toolbox > Missing Asset Importer`** を開きます。
2. **元プロジェクトフォルダ（Source Project）** に移行**元**の Unity プロジェクトルート（`Assets` と `ProjectSettings` / `Packages` を含むフォルダ）を指定します。
3. **対象アセット / シーン（Target）** に、Missing を含む Prefab・Scene・Material・AnimatorController 等をドラッグ＆ドロップします。
4. 必要に応じて展開オプション（既存アセット内の連鎖依存スキャン・カスタム保存先フォルダなど）を設定します。
5. **`GET` ボタン** を押すと、不足アセットが検索されて一時 `.unitypackage` が生成され、Unity 標準の **Import Unity Package** ダイアログが開きます。内容を確認して **Import** を押してください。
   - 不足パッケージ（VPM/UPM）や元プロジェクトにも見つからない GUID（`[直接]` / `[依存]`）はウィンドウ下部に一覧表示され、**GUID コピー** や **レポートコピー** ができます。

## 動作環境

- Unity `2022.3` LTS 以降（Editor 専用）

## ライセンス

[MIT License](LICENSE.md)
