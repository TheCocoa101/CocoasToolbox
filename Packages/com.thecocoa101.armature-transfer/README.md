# Armature Transfer

素体側 Armature の Transform（Position / Rotation / Scale）、汎用コンポーネント、VRC PhysBone（Collider 含む）、不足オブジェクトを、衣装側 Armature の同名ボーンへ一括コピーする Unity エディタ拡張ツール（`v0.2.0` / Cocoa's Toolbox）です。

- **メニュー**: `Tools > Cocoa's Toolbox > Armature Transfer`

> [!WARNING]
> **注意事項・免責事項**  
> 本ツールは**バイブコーディング（AI コード生成）**によって作成された実験的・個人向けツールです。  
> 必ずプロジェクトやアセットのバックアップを取った上で自己責任にてご利用ください。

## 主な特徴

- **階層を考慮した同名ボーン一致**: 複数の枝に同名ボーン（例: `HairL/End` と `HairR/End`）がある場合でも、親階層の一致度を考慮して誤上書きを防ぎます。
- **同型コンポーネントの安全な上書きコピー**: 1 ボーンに同型のコンポーネント（複数 `VRCPhysBone` 等）が付いていても既存コンポーネントを破壊せず安全に再利用・コピーし、Prefab オーバーライドと単一ステップ Undo（`Ctrl+Z`）に対応します。
- **ターゲット妥当性ガード**: 同一オブジェクト・親子関係・Project 上の Prefab アセットをコピー先に指定した場合は実行前にエラー表示してブロックします。

## How To Use

1. Unity 上部メニューから **`Tools > Cocoa's Toolbox > Armature Transfer`** を開きます。
2. **コピー元（Source Armature）** に素体側の Armature、**コピー先（Destination Armature）** に衣装側の Armature（Scene 上のオブジェクト）をドラッグ＆ドロップします。
3. コピーしたい項目にチェックを入れます：
   - **Transform**: `Position` / `Rotation` / `Scale`
   - **汎用コンポーネント**: `VRCPhysBone` 系以外のコンポーネントを一括コピー
   - **VRC PhysBone**: `VRCPhysBone` / `VRCPhysBoneCollider` をコピー（※ VRCSDK 未導入環境では警告が表示されます）
   - **不足オブジェクト**: コピー先に存在しない子ボーン・補助オブジェクトを複製作成
4. **適用（Apply）** ボタンを押して実行します。処理結果と一致件数はウィンドウ下部のログで確認でき、**`Ctrl+Z`** で一括アンドゥできます。

## 動作環境

- Unity `2022.3` LTS 以降（Editor 専用）

## ライセンス

[MIT License](LICENSE.md)
