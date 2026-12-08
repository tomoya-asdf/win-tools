# win-tools

Windows用のツールと起動メニューです。Windows 10/11 x64 向けの C# アプリケーションです。Excel機能にはデスクトップ版Excelが必要です。

## 起動

`Start-WinTools.bat` をダブルクリックするか、リポジトリのルートで実行します。

GitHub Releases の配布 ZIP を展開して使用します。ソース ZIP には実行ファイルがありません。通常のランチャーと標準ツールに PowerShell は不要です。Excel シート一覧の直接読み取りモードには別途 Windows PowerShell が必要です。

検索やカテゴリで絞り込み、項目を選んで「開く」を押します。「セットアップ」タブから、起動キー、一時保存先、右クリックメニューを登録・更新できます。

## アプリを追加

必要に応じて作成する`apps/`に、ショートカット・exe・URLリンク・文書を置きます。フォルダは子メニューになります。

```text
apps/                   # 全体をGit管理から除外
├─ ブラウザ.lnk
├─ ツール.exe
└─ 仕事/
   ├─ 社内サイト.url
   └─ 手順書.pdf
```

追加・削除は「更新」で反映されます。ファイルは既定のアプリで開き、「上の階層へ」で親フォルダへ戻れます。アプリ本体を移動せずに登録するには、ショートカットを置いてください。

## 機能と使い方

| 機能 | ドキュメント |
| --- | --- |
| 起動メニュー・追加アプリ・実行履歴 | [起動メニュー](docs/launcher.md) |
| 起動キー・右クリックメニューの登録と解除 | [セットアップ](docs/setup.md) |
| フォルダの不足項目・サイズ・内容の比較 | [フォルダ比較](docs/files.md) |
| ファイル一覧・Excelシート一覧 | [Excelマクロ](docs/excel-macros.md) |
| 一時保存・コピー品の削除・自動改名 | [一時保存](docs/temporary-save.md) |
| Windowsイベント・フォルダ変更の履歴 | [ログ表示](docs/logs.md) |

実行履歴は `%LOCALAPPDATA%\WinTools\History` に保存されます。一時保存先の既定値は `%USERPROFILE%\一時保存フォルダ` です。

## 開発・検証

実装は`tools/`、環境への登録は `NativeSetup.cs`、検証コードは`tests/`に配置します。

```powershell
./tests/search/Smoke-Test.ps1 -Engine ./bin/WinTools.Search.exe
# ランチャーのスモークテスト
Start-Process ./bin/WinTools.Launcher.exe -ArgumentList --self-test -Wait -PassThru
```

[開発ルール](docs/development.md)に命名・文字コード・Git管理の方針をまとめています。

## ファイル検索・Grep検索

ローカル・ファイルサーバーの検索元を登録し、ユーザー別のSQLiteキャッシュで検索できます。利用者は GitHub Releases の配布 ZIP を使用してください（Python・SDK 不要）。導入方法と機密情報の注意事項は[検索インデックス](docs/search.md)を参照してください。

### Native launcher

Use the compiled distribution ZIP from Releases; the native GUI and built-in tools do not require PowerShell. See [native migration](docs/native-migration.md) for compatibility and command changes.
