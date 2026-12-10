🌐 **日本語** ([README_JP.md](README_JP.md)) | [English](README_EN.md)

# UPM Quality of Life

Unity の Package Manager ウィンドウの視認性・操作性・一括インポート体験を向上させる、軽量な Editor 専用拡張パッケージ（`v0.1.1` / Cocoa's Toolbox）です。導入するだけでバックグラウンドで静かに動作し、ゲームビルドには一切影響しません。

![UPM Quality of Life スクリーンショット](Documentation~/images/preview.jpg)

> **バイブコーディングについて**: 本パッケージは **バイブコーディング（Vibe Coding / AI 支援開発）** によって制作されています。内容をご確認のうえ自己責任でご利用ください。バグ報告や改善提案・プルリクエストは歓迎します！

## 主な機能

- **プレビューアイコンの自動表示**：Asset Store アセット（My Assets）の正方形サムネイルを行高さいっぱいに自動表示します。Unity 本体のローカルキャッシュを優先再利用し、未取得分もバックグラウンドで非同期取得します。
- **UPM パッケージアイコン対応**：Unity 標準の `.icon.png`、`package.json` の `"icon"` フィールド、パッケージ内アイコン画像、Unity 標準 Editor アイコンを自動認識し、名前だけに頼らず一目でパッケージを識別できます。
- **複数行パッケージ名表示**：長いパッケージ名を 2〜4 行まで折り返し表示します。ホバー時のツールチップには正式名・パッケージ ID・バージョン・パブリッシャーを表示します。
- **アイコンサイズ・レイアウトのカスタマイズ**：Package Manager ツールバー右上の `Icons: 56px ▾` ボタン、または `Edit > Preferences > Package Manager QOL`（`Tools > Cocoa's Toolbox > UPM Quality of Life`）から、アイコンサイズ（`20px`〜`96px` / プリセット `32 / 48 / 56 / 72px`）、アスペクト比（`Auto / Crop / Fit`）、複数行表示、各機能の ON/OFF をリアルタイムに変更できます。
- **Overview への Images 1 枚目プレビュー挿入**：選択中パッケージの `Images` タブ 1 枚目の高解像度画像を `Overview` タブの説明文の直前に自動表示します。画像をクリックするとそのまま `Images` タブへ移動できます。
- **Unity Version Check（`○ / △ / ×`）**：`Supported Unity Versions` の横に、現在のプロジェクトの Unity バージョンとの互換性を色付きバッジで表示します（ホバーで提出済みバージョン一覧を表示）：
  - **緑 `○`（`Compatible` / `Compatible (In Range)`）**：現在の Unity の Major.Minor 系列で提出済み、または提出済みバージョンの範囲内
  - **黄 `△`（`Forward Compat` / `Patch Below Min`）**：最低要件は満たすが最新提出バージョンより新しい Unity（上位互換）、または同系列のパッチ番号未満
  - **赤 `×`（`Incompatible` / `Legacy`）**：最低要件の Major.Minor 未満、または Unity 5.x 以前の旧世代向けアセット
- **RP Check（`BiRP / URP / HDRP`）（Incomplete）**：既定では OFF（ツールバーポップオーバーまたは Preferences から任意で ON）。現在のプロジェクトの Render Pipeline（`BiRP` / `URP` / `HDRP`）を自動検出し、パッケージのメタデータや説明文から対応状況を簡易判定します。
- **複数選択での一括サイレントインポート**：Asset Store アセットを 2 件以上選択すると、右ペイン上部に **Bulk Silent Import (No Dialog)** パネルを表示します。インポート時のファイル確認ウィンドウを出さずに順次自動インポート（`Silent Import Ready` / 未ダウンロード分も含む `Download & Silent Import All`）できます。`SessionState` で状態を永続化しているため、スクリプトを含むアセットのインポートによるコンパイル／Domain Reload が発生しても残りのキューを自動で再開します。
- **ダウンロード＆インポートキュー一覧（`Queue (N) ▾`）**：Package Manager ツールバーに `Queue (N) ▾` ボタンを追加。複数選択ダウンロード・単体ダウンロード・一括サイレントインポートの進行中キューを一覧で確認でき、進捗バー・転送サイズ・`Pause / Resume / Cancel / Cancel All` を操作できます。
- **パブリッシャー名ソート（同一パブリッシャー内は製品名アルファベット順）**：Unity 標準の `Sort:` ドロップダウンおよび QOL ポップオーバーに `Publisher ↑`（A–Z）・`Publisher ↓`（Z–A）を追加。各行の右端にパブリッシャー名を表示し、ローカルキャッシュで高速に並べ替えます。
- **軽量・省メモリ設計**：
  - Editor 専用アセンブリ（`com.thecocoa101.upm-quality-of-life.Editor.asmdef` + `#if UNITY_EDITOR` ガード）により、プレイヤービルドへの影響ゼロ。
  - 上限付き LRU メモリキャッシュ＋`Library/PackageManagerQOLCache` ディスクキャッシュ＆自動サムネイル縮小。
  - 仮想化 `ListView` のバインド時および Package Manager イベント駆動で更新するため、スクロール時も軽快です。

## インストール方法

### VCC / ALCOM（Cocoa VPM List）から導入

1. 以下の公開ページを開き、**「✦ VCC / ALCOM にワンクリックで追加」** ボタンを押します（初回のみ）：
   - **公開ページ**: `https://thecocoa101.github.io/CocoasToolbox/`
   - **VPM リポジトリ URL（手動登録用）**: `https://thecocoa101.github.io/CocoasToolbox/index.json`
2. VCC / ALCOM のプロジェクト管理画面で **UPM Quality of Life**（`com.thecocoa101.upm-quality-of-life`）の `+` ボタンを押してインストールします。

### Unity Package Manager（Git URL）から導入（非 VRChat プロジェクト向け）

1. Unity で **Window > Package Manager** を開きます。
2. 左上の **`+`** ボタンから **Add package from git URL...** を選択します。
3. 以下の URL を入力します：
   ```text
   https://github.com/TheCocoa101/CocoasToolbox.git?path=Packages/com.thecocoa101.upm-quality-of-life
   ```
   バージョン `v0.1.1` を固定する場合：
   ```text
   https://github.com/TheCocoa101/CocoasToolbox.git?path=Packages/com.thecocoa101.upm-quality-of-life#com.thecocoa101.upm-quality-of-life-v0.1.1
   ```

## 動作環境

- Unity `2022.3` LTS（`2022.3.22f1` で動作確認済み）
- Unity 6（`6000.x`）系のリフレクション構造にもフォールバック対応

## ライセンス

[MIT License](LICENSE.md)
