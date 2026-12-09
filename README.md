# win-tools

Windows 10/11 x64 向けのツール集です。配布 ZIP を展開し、展開先の直下にある `WinTools.Launcher.exe` を実行します。`bin/` には検索エンジンなどの実行に必要なファイルが入っています。ソースから作る場合は .NET 10 SDK を入れ、`Build-WinTools.bat` を実行してください。

- [起動・常駐・クリップボード履歴](docs/launcher.md)
- [スタートアップ・右クリック登録](docs/setup.md)
- [ファイル検索・Grep検索](docs/search.md)
- [ファイル一覧・Excel シート一覧](docs/excel-macros.md)
- [一時保存](docs/temporary-save.md)・[フォルダ比較](docs/files.md)・[ログ表示](docs/logs.md)
- [開発・更新時の確認](docs/development.md)

Win Tools は常駐中に GitHub Releases の新しい安定版を確認します。設定の「その他」から「アップデートの確認」を選ぶと、確認後にアプリ本体と検索エンジンを更新して再起動できます。通知領域の右クリックメニューからも確認できます。

ライセンスは [MIT](LICENSE) です。
