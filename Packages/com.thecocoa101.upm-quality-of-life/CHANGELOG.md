# Changelog

All notable changes to this package will be documented in this file.

## [0.2.0] - 2026-12-11

- Usability / Reliability 監査に伴う改善（キャッシュクリア時のダウンロードデッドロック修正とキャンセル対応、GPU 専用サムネイル生成と破損キャッシュ自動修復、一括インポートの一時停止/復号猶予・失敗理由記録・リトライ対応、UIElements フック完全クリーンアップと Queue ポップオーバーのスクロール位置保持、設定画面へ統計・ツールチップ追加）

## [0.1.1] - 2026-12-10

### Fixed
- Fixed Unity 2022.3 UIElements `Assertion failed` (`RenderEvents.DepthFirstOnVisualsChanged` / `GUIUtility.ProcessEvent`) caused by changing `overflow` on `leftContainer` in the same frame preview icons were inserted.
- Removed unnecessary `BringToFront()` calls on toolbar popovers and populated the multi-select bulk import panel before attaching it to the hierarchy.

### Changed
- Integrated into Cocoa's Toolbox (`Cocoa VPM List`) as `com.thecocoa101.upm-quality-of-life` with menu path `Tools > Cocoa's Toolbox > UPM Quality of Life`.
- Added bilingual documentation (`README_JP.md`, `README_EN.md`, with Japanese `README.md` as default) and preview screenshot (`Documentation~/images/preview.jpg`).

## [0.1.0] - 2026-12-10

### Added
- Automatic preview thumbnails for Asset Store packages (My Assets) with bounded LRU memory cache and local disk cache.
- UPM package icon support (`.icon.png`, `package.json` `"icon"`, local icon files, and built-in Unity Editor icons).
- Multi-line package name wrapping (2–4 lines) with full metadata tooltips.
- Live customizable icon size (`20px`–`96px` with `32 / 48 / 56 / 72px` presets) and aspect fit mode (`Auto / Crop / Fit`) via the toolbar popover and `Preferences > Package Manager QOL`.
- Overview 1st image preview inserted above the package description (click to open the `Images` tab).
- Unity Version Check (`○ / △ / ×`) compatibility badge comparing packages against the current project's Unity version.
- Optional Render Pipeline Check (`BiRP / URP / HDRP`) (`Incomplete`, disabled by default).
- Multi-Select Bulk Silent Import (no import confirmation dialog, `SessionState`-persisted across script compilations and Domain Reloads, supporting both ready-on-disk and download-then-import).
- Download & Import Queue Viewer (`Queue (N) ▾`) in the Package Manager toolbar with live progress bars, transferred size, and Pause/Resume/Cancel controls.
- Sort by Publisher Name (`Publisher ↑` / `Publisher ↓`, products sorted alphabetically A–Z within each publisher) with right-aligned publisher labels and local publisher cache.
