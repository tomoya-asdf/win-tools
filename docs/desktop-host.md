# 仮想デスクトップと GlazeWM-Helper の検証（v2.14.0）

## 構成

Launcher が同一ユーザー、同一セッション向けに名前付きパイプを公開します。非公開 COM は Launcher と同じ実行ファイルを専用モードで起動した STA ワーカーが処理します。親は標準入出力の匿名パイプで直列に操作と検証を依頼します。最初の要求時に起動し、通常時は同じ PID を使います。標準入力の EOF で終了します。追加の EXE は不要です。

Workspace は通常対応ビルドで常駐 Launcher を優先します。接続前にタイムアウトした場合や試験 ABI ではプロセス専用ワーカーを使います。変更要求を書いた後の失敗時には再送しません。Explorer 再起動、OS のリビジョン、試験許可の変化でワーカーを更新します。重大な COM 障害時には従来の操作停止を優先します。

## IPC v1

パイプ名は `\\.\pipe\WinTools.Desktop.v1.<セッション番号>` です。1 接続に 1 要求、UTF-8 の JSON 文字列配列を LF で終端し、合計 8192 バイト以内に収めます。結果は JSON 1 行、エラーは error プロパティを持ちます。監視は `["subscribe"]` を送り、初期状態と以降の変更を 1 行ずつ読みます。revision は常駐プロセスの起動ごとにリセットされます。切断時は再購読してください。通知の対象はデスクトップの一覧、順序、現在位置です。名前とウィンドウ所属は必要時に再取得します。

- C# は WinTools.Core の DesktopClient.Send、Rust は tools/glazewm/src/lib.rs の desktop::request を使います。Rust はブロッキングなので専用スレッドから呼びます。
- `["snapshot"]` は snapshot.Current、snapshot.Desktops、previous、revision を返します。list、current も同じ形式です。previous が空 GUID の場合は履歴がありません。
- `["switch","2"]` の 2 は表示順で 1 始まりです。対象は GUID でも指定できます。next、previous、recent、create、capabilities、windows は引数不要です。
- rename は対象と新名称、reorder は対象と移動先、remove は対象と別の退避先を指定します。move、move-follow は HWND の十進文字列と移動先を指定します。更新前に対象を確認してください。
- 設定の許可判定は既存の仮想デスクトップ診断を利用します。MCP に追加した機能は明示的に許可した desktop_snapshot のみです。

Explorer の VirtualDesktops キー変更を再読込の契機にし、値のバイナリ形式には依存しません。非公開 COM の通知 IID は追加していません。Windows 側の通知が使えない場合は従来周期で監視します。通知漏れにも備え定期照合を併用します。GlazeWM はイベント用とコマンド用の接続を分離し、購読成功時は定期照合を 2 秒、失敗時は 350 ms にします。Rust の独立した入力可否判定は残しています。

## Windows 実機試験

1. Launcher を終了し、Build-WinTools.bat でビルドします。PowerShell で `./tests/launcher/Measure-Desktop.ps1` を実行します。初回を除く 30 回の ping の中央値と P95 が出ます。COM や描画時間は含みません。
2. Launcher を 1 つ起動して `./bin/wintools-cli.exe desktop snapshot --json` を実行します。対応環境で 仮想デスクトップを 2 つ以上を用意し、Win+Ctrl+矢印、タスクビュー、GlazeWM、CLI の順に切り替え、空デスクトップ、並べ替え、連打、直前への復帰を確認します。
3. タスクマネージャーでコマンドラインを表示し、--desktop-host の PID がウォームアップ後の 30 回の切り替えで変わらないことを確認します。アイドル時にワーカーを終了し、次の読取で復旧することを確認します。Explorer と GlazeWM の再起動、購読切断も確認します。変更中に失敗した場合は Win+Tab で確認し、二重実行されていないことを確認します。
4. GlazeWM-Helper の稼働中と停止中に Alt+左の移動、Alt+右の四隅・各辺でのサイズ変更、Alt+中の終了要求をテスト用の窓で試します。3つの設定を個別にオフにして再起動し、オフの操作だけ元の入力が届くことを確認します。Esc、別窓上の解放、負座標、100% と 150% 混在も確認します。
   - ボタンを押している間、テキスト欄やリンクの上でも移動・サイズ変更の向きに合う矢印を維持し、解放と Esc で通常のカーソルに戻ることを確認します。
   - タイル窓を2枚以上並べ、Alt+左で並べ替え、Alt+右で分割比を変更します。操作後に `glazewm query windows` で対象の `state.type` が `tiling`、`activeDrag` が空であることを確認します。元からフロートの窓では `floating` を維持することも確認します。
5. v2.13.6 と同じレイアウト・画面構成で各 30 回比較します。入力から COM 呼び出し、同期完了までをデバッガーの時刻付きトレースポイント（HandleShortcut、DesktopHelper.Switch、Synchronize 終端）で記録します。マウス追従は高速度撮影でカーソルと窓枠のずれと解放位置を確認します。60/144 Hz 別にフレーム間隔、中央値、P95 を記録します。
6. Windows Performance Recorder でアイドル 60 秒と操作 60 秒の CPU、メモリ、プロセス起動を記録します。IPC 回数は InvokeAsync、WebSocket 送信は GlazeClient.Exchange と Rust の Glaze::request にカウンターを置きます。プロセス起動、通信、Windows アニメーション、描画を別々に評価します。
7. Mouse Without Borders で別 PC から Alt+左ドラッグで移動、Alt+右ドラッグでサイズ変更を行い、ボタンを離した後に窓が動かないことと、通常の左右クリックがアプリに届くことを確認します。
8. フォーカス追従を有効にし、画面の上下左右の余白と窓同士の隙間でフォーカスが変わらず、別の窓の内側に入ると切り替わることを確認します。追従を無効にして同じ経路で切り替わらないことも確認します。
9. 表示倍率の異なるモニターの右下で交互に Ctrl+Shift+Space を押してコマンドパレットを開き、入力欄、候補一覧のスクロールバー、下部の操作案内が画面に収まることを確認します。
