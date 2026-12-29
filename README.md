# win-tools

[GitHub で設定を同期する](docs/launcher.md#github-で設定を同期する) ｜ [デスクトップ共通 API・実機テスト](docs/desktop-host.md) ｜ [Alt+マウス操作](docs/launcher.md#altマウス操作)

Windows 10/11 x64 向けツール集（v2.14.0）。Alt+W のツリー型アプリランチャー、アイコン付きコマンドパレット、ツール・ワークスペース別のグローバルショートカット、GlazeWM と Windows 仮想デスクトップの同期・モニター別配置保存、Awesome WM 操作の連携、独立プロセスの分割エクスプローラ、カスタムテーマ、Everything連携・正規表現検索・NTFS/USN差分更新、現在のデスクトップのワークスペース登録に対応しています。対応環境と制限は[作業ワークスペース](docs/virtual-desktop.md)・[検索](docs/search.md)を参照してください。

[Releases](https://github.com/tomoya-asdf/win-tools/releases) の ZIP を展開し、直下の `WinTools.Launcher.exe` を実行します。ソースから作る場合は Windows x64、.NET 10 SDK、Rust、Visual Studio C++ ビルドツールを用意して `Build-WinTools.bat` を実行し、`bin/WinTools.Launcher.exe` を起動します。

- [ランチャー・分割エクスプローラ・常駐・クリップボード・作業ワークスペース](docs/launcher.md)
- [スタートアップ・起動キー・右クリック登録](docs/setup.md)
- [GlazeWM-Helper / Awesome WM 操作プロファイル](docs/glazewm.md)
- [ファイル検索・Grep・暗号化インデックス](docs/search.md)
- [ファイル一覧・Excel シート一覧](docs/excel-macros.md)
- [フォルダ比較](docs/files.md)・[一時保存](docs/temporary-save.md)・[ログ表示](docs/logs.md)
- [共通CLI・コマンドパレット](docs/cli.md)
- [MCP Server・権限設定](docs/mcp.md)
- [開発・検証・リリース（WinTools.Core・共通コマンド登録）](docs/development.md)

更新は設定の「その他 → アップデートの確認」または通知領域から行います。v2.6.0 では旧検索キャッシュを再構築するため、[移行手順](docs/search.md#暗号化と移行) を確認してください。

ライセンス: [MIT](LICENSE)
