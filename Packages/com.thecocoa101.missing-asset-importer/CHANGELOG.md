# Changelog

## [0.2.0] - 2026-12-11

- Usability / Reliability 監査に伴う改善（全工程キャンセル可能な進捗バー、ShaderGraph エスケープ JSON / .asmdef GUID / #include_with_pragmas / シーン Missing Script 検出対応、ストリーミング読込、POSIX PAX/USTAR .unitypackage 原子的出力と日本語長パス対応、上書き保護とレポートコピー機能を追加）

## [0.1.1] - 2026-12-02

- Broken Prefab Asset を Prefab 編集画面で開かずに Project ウィンドウから直接 D&D できるように改善
- Prefab 編集画面で中身が `Placeholder for referenced GameObject in Prefab instance` になる Prefab や Scene 上の Missing / Placeholder インスタンスからも不足アセットを検出・取得できるように修正
- ネストされた Variant チェーンの複数パス再インポートと、修復後のターゲット参照自動再バインドに対応

## [0.1.0] - 2026-11-16

- 個別パッケージとして初回リリース（`com.thecocoa101.cocoas-toolbox` から分割）
