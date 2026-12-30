# 仮想デスクトップと GlazeWM-Helper の検証

## 構成

ランチャーは同一ユーザー・同一セッションに名前付きパイプを公開します。非公開 COM 操作は初回要求で起動する STA ワーカーに集約し、親との標準入出力で直列に処理します。EOF で終了します。

ワークスペースは接続前のタイムアウトや試験 ABI で専用ワーカーを使います。変更要求の送信後に失敗したら再送せず、Win+Tab で状態を確認します。[互換性と診断](virtual-desktop.md)も参照してください。

Alt+S のピン留めは既存の STA ワーカー内で [Windows のビュー単位のピン留め API](https://github.com/MScholtes/VirtualDesktop/blob/master/VirtualDesktop11-24H2.cs) を呼びます。変更前に対象のプロセスと前面 HWND、変更後にピン状態を確認します。公開パイプのコマンドは従来どおりです。

## IPC v1

`\\.\pipe\WinTools.Desktop.v1.<セッション番号>` に1接続1要求で送ります。要求は LF 終端の UTF-8 JSON 文字列配列（8192 バイト以内）、応答は JSON 1行です。失敗時は `error` を確認します。C# は `DesktopClient.Send`、Rust は専用スレッドで `desktop::request` を使います。

| 要求 | 引数・結果 |
| --- | --- |
| `snapshot`、`list`、`current` | `snapshot.Current`、`snapshot.Desktops`、`previous`、`revision`。空 GUID は履歴なし。 |
| `subscribe` | 初期状態と一覧・順序・現在位置の変更を1行ずつ通知。切断後は再購読。revision は起動ごとにリセット。 |
| `switch` | 1始まりの表示順または GUID。例 `["switch","2"]` |
| `next`、`previous`、`recent`、`create`、`capabilities`、`windows` | 引数なし |
| `rename`、`reorder`、`remove` | 対象と、新名称・移動先・別の退避先のいずれか |
| `move`、`move-follow` | HWND の十進文字列と移動先 |

## Windows 実機試験

1. [ビルド](development.md)後、`.\tests\launcher\Measure-Desktop.ps1` で初回を除く30回の ping の中央値と P95 を確認します。COM・描画時間は別に測ります。
2. ランチャーを起動し、`.\bin\wintools-cli.exe desktop snapshot --json` で一覧を確認します。複数デスクトップで切替、連打、空デスクトップ、並べ替え、直前への復帰を試します。
3. 30回切替後も `--desktop-host` の PID が同じこと、アイドル時のワーカー終了後に次の読取で復旧することを確認します。Explorer・GlazeWM 再起動や購読切断も試します。
4. [Alt+マウス](launcher.md#altマウス操作)を連携オン・オフ、個別設定の保存直後、Mouse Without Borders、異なる DPI と負座標で確認します。Esc、別窓上での解放、通常クリックも試します。
5. フォーカス追従は窓の内側と隙間で比較します。倍率の違うモニターでパレットと Alt+? の中央表示・見切れを確認します。
6. 性能は同一環境で60/144 Hz ごとに入力から同期完了までを30回測定します。Windows Performance Recorder でアイドル・操作各60秒の CPU、メモリ、プロセス起動を比較します。
