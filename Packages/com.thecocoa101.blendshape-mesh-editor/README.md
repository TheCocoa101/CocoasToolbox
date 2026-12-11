# Blendshape Mesh Editor

`SkinnedMeshRenderer` に対して、SceneView 上で Blender の編集モードのように頂点・辺・面・アイランドを選択し、プロポーショナル編集・ギズモ・ブラシで変形して、その差分を新しい BlendShape（シェイプキー）として追加した `.mesh` アセットを非破壊保存する Unity エディタ拡張ツール（`v0.2.0` / Cocoa's Toolbox）です。

- **メニュー**: `Tools > Cocoa's Toolbox > Blendshape Mesh Editor` / Hierarchy・`SkinnedMeshRenderer` 右クリック `Cocoa's Toolbox > Blendshape Mesh Editor`

> [!WARNING]
> **注意事項・免責事項**  
> 本ツールは**バイブコーディング（AI コード生成）**によって作成された実験的・個人向けツールです。  
> 必ずプロジェクトやアセットのバックアップを取った上で自己責任にてご利用ください。

## 主な特徴

- **ポーズ・スケール・既存 BlendShape 下での逆スキニング**: 現在のポーズや既存シェイプキーを確認しながら直感的に変形でき、ローカル座標差分へ正確に変換します。
- **高速ローカル X ミラー＆シーム割れ防止**: メッシュローカル空間での O(N) 空間ハッシュ X 軸ミラーと 3x3x3 近傍同座標頂点ウェルドにより、アバターを回転させた状態でも左右対称・シーム割れなしで編集できます。
- **カスタム法線保持＆完全 Undo / 保存保護**: 未編集領域のカスタム法線を維持した法線・タンジェント差分計算、シリアライズされた Undo/Redo（`Ctrl+Z` / `Ctrl+Y`）、Scene / PrefabStage 保存時の自動プレビュー復元、未保存変更の終了確認に対応します。

## How To Use

1. **`Tools > Cocoa's Toolbox > Blendshape Mesh Editor`** を開きます。
2. Scene 上のアバターまたは `SkinnedMeshRenderer` を指定します（※ Project 上の Prefab アセットは保護のため直接編集できません。Scene または Prefab Mode で開いて指定してください）。
3. **編集モードを開始** ボタンを押します（既存 BlendShape をベースに読み込むことも可能です）。
4. SceneView 上で要素を選択して変形します：
   - **選択モード切替**: `1`（頂点） / `2`（辺） / `3`（面） / アイランド選択
   - **選択ツール**: クリック / 矩形選択 / サークル選択 / `Alt+Z`（透過選択トグル） / `+`・`-`（選択拡張・縮小）
   - **変形**: Move / Rotate / Scale ギズモ、または Grab / Push-Pull（`Ctrl` ドラッグで凹ませる） / Smooth ブラシ
   - **補助機能**: `O`（プロポーショナル編集 ON/OFF）、`[` / `]`（影響半径調整）、`X`（X 軸ミラー ON/OFF）、`Ctrl+Z` / `Ctrl+Y`（Undo / Redo）
5. ウィンドウ下部の保存セクションで **新しい BlendShape 名**・**保存先フォルダ**・**適用モード（その場差し替え / 複製 / アセット保存のみ）** を設定し、**BlendShape をベイクして保存** を押します。

## 動作環境

- Unity `2022.3` LTS 以降（Editor 専用）

## ライセンス

[MIT License](LICENSE.md)
