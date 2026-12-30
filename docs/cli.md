# 共通 CLI

配布 ZIP の `bin\wintools-cli.exe` を使います。「設定 → CLI / MCP 連携」でユーザー PATH に登録し、新しいターミナルを開きます。

```powershell
wintools-cli --help
wintools-cli --version
wintools-cli desktop snapshot --json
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

## 引数と出力

- `--help` で使い方を表示します。`--` 以降は位置引数です。
- `--json` は UTF-8 JSON、`--output` はファイルに上書き保存します。エラーは標準エラーに出ます。
- 一覧の `--limit` は 1〜1000（既定100）、`--offset` は 0〜100000（既定0）。`rows` と `nextOffset` で続きが読めます。検索は索引側の上限までです。
- 終了コードは 0 成功、1 実行エラー、2 引数不正、3 アクセス拒否、130 中断です。

## 主な制約

- [検索](search.md)は索引更新後に利用できます。Grep は本文保存の許可が必要です。正規表現は `--regex`、ファイル検索の Everything 連携は `--backend everything` で指定します。
- フォルダー比較は既定でサイズと更新日時、`--hash` で内容を比較します。シート一覧は単一の Open XML ブックが対象です。
- `tool run` は登録済みのアプリ・マクロ・独自ツールを起動します。同名の場合は ID を指定します。ワークスペースの起動には画面での確認が必要な場合があります。
- [デスクトップ操作](desktop-host.md)はランチャー常駐中に使えます。`desktop switch 2` で2番目、`desktop recent` で直前へ移動します。

## コマンドパレット

`wt: search 報告書` や `wt: workspace list` を入力すると結果を JSON で確認できます。`--output` は CLI 専用です。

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
