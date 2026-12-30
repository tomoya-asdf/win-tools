# GlazeWM-Helper

Windows 11 x64、GlazeWM 3.10.x 向けです。[Alt+マウス操作](launcher.md#altマウス操作)は Win Tools の常駐中に単独で使えます。

## 設定・起動

1. `winget install GlazeWM` で本体をインストールします。
2. ツール検索で「GlazeWM-Helper 設定」を開き、デスクトップ同期、タイトルバー、フォーカス追従、枠線、余白を設定します。
3. 「適用・起動」を押します。別設定の GlazeWM が動作中なら再起動します。次回ログオン時も使うには [Win Tools の自動起動](setup.md)を登録します。

「連携を停止」で補助操作と次回の自動起動を解除します。同期モードでは GlazeWM を独立構成で再起動し、Windows 側のデスクトップと窓の所属を保ちます。

## ショートカットと除外ルール

- **Alt+?（Alt+Shift+/）** で画面中央に一覧を表示します。`j/k` で行移動、Ctrl+F/B でページ移動、Ctrl+D/U で半ページ移動、`gg/G` で先頭・末尾へ移動します。`/` で検索、Enter で一覧に戻り、Esc で閉じます。
- 「キー設定」でモードと操作を選び、「キー登録」で割り当てます。Windows より優先する設定は既定でオフです。単独の文字キーは文字入力にも影響します。
- 「除外ルール」でプロセス名・タイトル・クラス名を指定します。同じ行の条件はすべて一致したときに適用されます。解除した窓は開き直してください。
- 「YAML に保存」→「適用・起動」で反映します。保存時に書式やコメントが変わる場合があります。

## Windows 仮想デスクトップ同期

各デスクトップとモニターの組み合わせにワークスペースを作り、タスクビューや Win+Ctrl+←/→ に追従します。Alt+1〜9 で未作成の番号を選ぶと、必要なデスクトップを作成します。[対応ビルドと試験操作](virtual-desktop.md)を確認してください。

フォーカス追従は管理対象の窓の内側で動作します。画面端・窓の隙間・Alt 押下中・Win Tools の操作中は切り替えません。

## 配置の保存・復元

「モニター・ワークスペース別の配置」で対象を選び、保存・復元します。「主窓左」は左に1枚、残りを右に並べます。フロート・最小化・全画面の窓は自動整列から外れます。区別できない同名の窓は自動復元を見送り、複雑な分割では比率が変わる場合があります。

`%LOCALAPPDATA%\WinTools` の `WinToolsSettings.json` に表示・動作、`GlazeWM.Layouts.json` に配置を保存します。編集対象は `WinTools.GlazeWM.yaml`、バックアップは同名の `.bak`、生成先は `WinTools.GlazeWM.Active.yaml` です。

## 操作

| キー | 操作 |
|---|---|
| Alt+?（Alt+Shift+/） | ショートカット一覧の表示・非表示 |
| Alt+H/J/K/L | 左/下/上/右へフォーカス |
| Win+J/K | 同一ワークスペースの窓を順送り/逆送り |
| Alt+Ctrl+J/K | 次/前のモニターへフォーカス |
| Alt+1〜9 | ワークスペースへ移動 |
| Alt+Shift+1〜9 | 窓をワークスペースへ移動 |
| Alt+←/→ | 前/次のワークスペース |
| Win+←/→ | 使用中の Windows デスクトップを巡回（独立モードでは現在のモニターのアクティブなワークスペース） |
| Alt+Esc | 直前のワークスペース |
| Alt+Shift+H/L/J/K | 窓の並び順・位置を変更 |
| Alt+Shift+矢印 | タイルの幅・高さの比率を変更 |
| Alt+Ctrl+H/L | 水平/垂直分割 |
| Ctrl+Space / Alt+Shift+Space | フロート・主窓左・主窓右・主窓下・主窓上の配置を循環 |
| Alt+Ctrl+Shift+R | 現在のワークスペースのタイル配置をリセット |
| Alt+Ctrl+Space | フロート切替 |
| Alt+F / Alt+M | 全画面 / 最大化 |
| Alt+Ctrl+M / Alt+Shift+M | 垂直方向 / 水平方向の最大化と復元 |
| Alt+Ctrl+Shift+M | 中央にフロート表示 |
| Alt+T | 最前面切替 |
| Alt+N / Alt+Shift+N | 最小化 / 最近最小化した窓を復元 |
| Alt+Shift+C | 閉じる |
| Alt+O | 右のモニターの作業領域へ窓を移動 |
| Alt+Ctrl+Return | 左方向へ窓を移動 |
| Alt+Ctrl+Shift+F | リサイズモード。H/J/K/L と矢印で調整、Esc/Enter で解除 |
| Alt+Ctrl+Shift+Space / Enter | GlazeWM の一時停止・再開 |
| Alt+Ctrl+R / Alt+Shift+Q | 設定再読み込み / GlazeWM 終了 |
| Alt+W | Win Tools アプリランチャー |
| Ctrl+Shift+Space | Win Tools コマンドパレット |
| Alt+Enter / Win+Enter | Windows Terminal |

[GlazeWM 3.10.1 の設定例](https://github.com/glzr-io/glazewm/blob/v3.10.1/resources/assets/sample-config.yaml)
