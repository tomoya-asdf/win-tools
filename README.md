# win-tools

Windows 10/11 x64 向けツール集（v2.10.0）。作業ワークスペースの対応候補は Windows 11 23H2 (.3085 以降)、24H2、25H2・26H2 (.9550 以降、試験操作)。26100 以上の未登録ビルドは明示的な Modern ABI 試験が可能です。試験許可・結果は環境単位で保存します。未対応環境でも登録項目の検索・設定・通常起動・公式ウィンドウ一覧は使用できます。詳細は [互換性と診断](docs/virtual-desktop.md)。

[Releases](https://github.com/tomoya-asdf/win-tools/releases) の ZIP を展開し、直下の `WinTools.Launcher.exe` を実行します。ソースから作る場合は Windows x64 と .NET 10 SDK で `Build-WinTools.bat` を実行し、`bin/WinTools.Launcher.exe` を起動します。

- [ランチャー・常駐・クリップボード・作業ワークスペース](docs/launcher.md)
- [スタートアップ・起動キー・右クリック登録](docs/setup.md)
- [ファイル検索・Grep・暗号化インデックス](docs/search.md)
- [ファイル一覧・Excel シート一覧](docs/excel-macros.md)
- [フォルダ比較](docs/files.md)・[一時保存](docs/temporary-save.md)・[ログ表示](docs/logs.md)
- [開発・検証・リリース](docs/development.md)

更新は設定の「その他 → アップデートの確認」または通知領域から行います。v2.6.0 では旧検索キャッシュを再構築するため、[移行手順](docs/search.md#暗号化と移行) を確認してください。

ライセンス: [MIT](LICENSE)
