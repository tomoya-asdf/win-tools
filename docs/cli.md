# 共通CLI（v2.13.9）

常駐 Launcher の起動後に `wintools-cli desktop snapshot --json` で一覧と現在位置を確認できます。`desktop switch 2` は 2 番目へ移動し、`desktop recent` は直前のデスクトップに戻ります。[操作一覧と引数](desktop-host.md)を参照してください。

Windows x64。配布ZIPの `bin/wintools-cli.exe` を実行します。開発時は `Build-WinTools.bat`。
ランチャーの設定 → CLI / MCP連携からユーザーPATHを登録・解除できます。
新しいターミナルで反映されます。既存のユーザーPATH要素は原則維持します。

```powershell
wintools-cli --help
wintools-cli --version
wintools-cli search "報告書" --json
wintools-cli grep "TODO" --path "C:\Work" --limit 50 --offset 0 --json
wintools-cli folder compare "C:\Old" "C:\New" --hash --output "diff.json"
wintools-cli file list "C:\Work" --json
wintools-cli sheet list "C:\Work\Book.xlsx" --json
wintools-cli temporary copy "C:\Work\Book.xlsx" --path "C:\Temp"
wintools-cli ocr "C:\Work\Scan.pdf" --json
wintools-cli logs get Errors 24 --limit 100 --json
wintools-cli workspace list --json
wintools-cli workspace start "開発環境"
wintools-cli tool list --json
wintools-cli tool run "ツール名"
```

- `--help` またはサブコマンドの直後の `--help` で使用方法。
- `--json`: UTF-8 JSON。ページ形式は `rows`, `offset`, `limit`, `nextOffset`, `sourceMayBeCapped`。
- `--output`: JSONをファイルへ保存（既存ファイルは上書き）。`--json`なしの標準出力は行単位のJSONまたは単一結果。エラーは標準エラー。
- `--limit` 1～1000（既定100）、`--offset` 0～100000（既定0）。`--` 以降は位置引数。検索結果は既存エンジンの最大件数設定までであり、ページングでその上限を超えられません。索引・ファイル・設定が変化した場合、ページ間の一貫性は保証されません。
- 終了コード: 0 成功、1 実行エラー、2 引数不正、3 アクセス拒否、130 中断。起動要求が成功しても起動先の処理完了は保証しません。イベントログの個別取得失敗は従来同様にエラー行として返ります。
- `search`/`grep` は既定で内蔵索引。`--regex` に対応し、ファイル検索は `--backend everything` で既存Everything連携を選択できます。GUIで検索元を設定・更新してください。Grepには本文キャッシュ有効化が必要です。CLIの `--path` はディレクトリ境界で結果を再絞り込みします（索引の上限到達前にパスの部分一致も使用するため、件数が少ない場合があります）。
- フォルダ比較の行は既存GUI比較結果と同じ配列（状態、相対パス、備考、左7列、右7列）。既定はサイズ・更新日時比較、`--hash` で内容比較。ファイル一覧は再帰的なメタデータのJSONであり、GUIのExcel出力・フィルタとは別の表示形式。
- Excelシート一覧は `.xlsx/.xlsm/.xltx/.xltm` の単一ブック。旧形式のCOM読取り・一覧Excel出力は既存GUIで利用します。
- `tool list/run` は登録済みアプリ、Excelマクロ、独自ツール。重複名はIDがある場合IDで指定。GUI専用内蔵ツールは専用コマンドまたはGUIを利用。
- `workspace start` は既存の専用EXE/IPCに起動を要求します。仮想デスクトップの互換性確認、制限モードの確認画面等は既存ホストが処理します。未対応環境での確認が必要になる場合があります。
- 管理者USNログ、監視、クリップボード、削除・設定編集は従来のGUIを利用してください。

- `ocr` は既存検索エンジンのOCR/文書テキスト抽出機能を使用し、`text` と `warning` を返します。5分でタイムアウトします。

## コマンドパレット

従来のツール名、キーワード、`cmd:` / `terminal:` は変更しません。
`wt:` を入力すると共通コマンドの候補が表示され、例えば `wt: search 報告書` や
`wt: workspace list` を実行できます。位置引数が不足する場合は編集ダイアログを表示します。
結果はJSONの閲覧ダイアログです。`--output` はCLI専用です。

## Python

```python
import json
import subprocess

result = subprocess.run(
    ["wintools-cli", "search", "報告書", "--json"],
    capture_output=True, encoding="utf-8", check=True,
)
print(json.loads(result.stdout)["rows"])
```

## 構成

`Infrastructure/CommandRegistry.cs` にコマンドID・説明・GUI種別・MCP公開可否・共通実行を置き、
`CommandLine.cs` をCLIとパレットで共有します。既存の実装を呼び出す構成です。
Workspaceと同じソースリンク方式を採用し、CLI/MCPからWinForms画面の初期化は行いません。
ただしWinForms依存を完全に分離した独立Coreライブラリではありません。各EXEはWindows用です。
