# GlazeWM / Awesome WM 操作プロファイル

Windows 11 x64 と GlazeWM 3.10.x 向けです。Win Tools の配布 ZIP に `bin/wintools-glazewm.exe`（Rust 補助ツール）と `bin/WinTools.GlazeWM.yaml` を同梱しています。

## 設定・起動

1. `winget install GlazeWM` で GlazeWM をインストールします。
2. Win Tools の設定タブから「GlazeWM / Awesome WM 操作 → 起動・連携を有効化」を選択します。初回は `%LOCALAPPDATA%\WinTools\WinTools.GlazeWM.yaml` に設定を作成します。
3. すでに GlazeWM が起動している場合は、既存の GlazeWM を終了してから改めて起動すると、この設定が使われます。
4. 「設定ファイルを開く」で調整できます。変更した設定は Alt+Ctrl+R で再読み込みします。Win Tools のサインイン時起動を登録しておくと、次回ログオン時も連携が起動します。

「連携を停止」でマウス・キーボード補助と次回の自動起動を解除できます。GlazeWM 自体の終了は Alt+Shift+Q です。連携中も Win Tools を終了すると補助プロセスは終了します。設定ファイルはユーザー領域にコピーするので、Win Tools の更新後も編集内容を保持します。

旧アップデーターで更新した場合は、v2.13.3 起動後にもう一度更新確認を行うと補助 EXE と設定が補完されます。完全版 ZIP からも利用できます。

## 操作

Alt / Win は参考の Awesome WM 設定の Mod1 / Mod4 に対応します。

| キー | 操作 |
|---|---|
| Alt+左ドラッグ | 窓の四隅に応じてサイズ調整。タイル窓では隣接窓との比率も変更 |
| Alt+右ドラッグ | 窓を移動。タイル窓は移動開始時にフロート化 |
| Alt+中クリック | 窓を閉じる |
| Alt+H/J/K/L | 左/下/上/右へフォーカス |
| Win+J/K | 同一ワークスペースの窓を順送り/逆送り |
| Alt+Ctrl+J/K | 次/前のモニターへフォーカス |
| Alt+1〜9 | ワークスペースへ移動 |
| Alt+Shift+1〜9 | 窓をワークスペースへ移動 |
| Alt+←/→ | 前/次のワークスペース |
| Win+←/→ | 現在のモニターのアクティブなワークスペースを巡回 |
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

コマンドパレットを Awesome WM のプロンプトに合わせたい場合は、Win Tools のショートカット設定で Alt+R を割り当てられます。ブラウザー、音量操作、個別アプリ、登録済みワークスペースなどのショートカットも Win Tools で登録できます。GlazeWM のキーと重複しない組み合わせを使用してください。

## 仕組みと操作上の違い

補助ツールは localhost の GlazeWM WebSocket IPC の窓一覧からウィンドウIDを確認し、対象を指定してサイズ・位置・フロート状態を更新します。通常のマウスクリックは各アプリに届き、管理対象の窓に対する指定操作のみフックします。GlazeWM の停止・一時停止を検出すると補助操作を解除します。

GlazeWM は分割ツリー型のウィンドウ管理を採用しています。補助ツールは主窓と残りの窓を左右上下に配置する操作を GlazeWM の分割・方向移動で再現します。複雑な入れ子の配置では水平/垂直分割の切替になります。Awesome WM の主領域の窓数・列数変更、複数タグ同時表示、ウィンドウの sticky、緊急窓への移動、Linux 固有のウィジェット・アプリ連携は水平/垂直分割、方向移動、Windows 標準操作と登録ツールの起動で補います。GlazeWM のワークスペース（タイル管理）と Win Tools の作業ワークスペース（Windows 仮想デスクトップ）は別の管理単位です。

GlazeWM の設定仕様は [GlazeWM 3.10.1 のサンプル設定](https://github.com/glzr-io/glazewm/blob/v3.10.1/resources/assets/sample-config.yaml) を参照してください。
