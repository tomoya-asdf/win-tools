# 開発・検証・リリース

Windows x64 に .NET 10 SDK、Rust stable (MSVC)、Visual Studio C++ ビルドツールを用意します。リポジトリ直下で実行してください。

```powershell
.\Build-WinTools.bat
dotnet run --project tests/core/WinTools.Core.Tests.csproj -c Release
.\tests\search\Smoke-Test.ps1 -Engine ".\bin\WinTools.Search.exe"
.\tests\integration\Smoke-Test.ps1 -Bin ".\bin"
```

ビルドは `bin` に各 EXE を発行し、Rust テストとランチャーのセルフテストを実行します。Shell ビューは `.\bin\WinTools.Launcher.exe --self-test-explorer --log explorer-test.log` で確認します。

## ソース構成

| `tools/` 配下 | 役割 |
| --- | --- |
| `core` | WinForms に依存しない共通処理。`Settings` に設定の保存・同期・回復、`GlazeProfile.cs` に YAML 生成 |
| `launcher/native` | `Application` に常駐・ウィンドウ・入力、`Features` に機能別画面、`Infrastructure` に共通 UI |
| `workspace/native`・`explorer/native` | ランチャーとソースを共有する独立プロセス |
| `cli/native`・`mcp/native` | Core を参照するコンソールアプリ |
| `search/engine`・`logs/lib` | 検索・文書抽出と USN Journal |
| `glazewm` | GlazeWM-Helper の Rust 補助ツールと設定 |

### コマンド追加の流れ

1. GUI 定義は `WinTools.Builtins.json` と `GuiRegistry.cs`、共通コマンドは `CommandRegistry.cs` に登録します。保存済みタブやアイコンの識別に使う Kind は維持します。
2. 画面と入力処理は `ToolTabs` や `ToolCommandRunner` へ追加します。組み込み定義は Core に埋め込むため、変更後に再ビルドします。
3. MCP は既定で非公開です。公開時は型付きアダプターと権限テストを追加します。

## 確認事項

- 専用データで設定の同期・復元、検索元の切断、ファイル操作の中止・アクセス拒否を確認します。実データ・鍵・成果物はコミットしません。
- 実機試験は[ワークスペース](../tests/launcher/Workspace-Manual-Test.md)・[デスクトップ IPC](desktop-host.md)・[OS 互換性](virtual-desktop.md)を参照してください。

## リリース

各プロジェクトの Version、Cargo.toml、Cargo.lock、統合テストの期待値と変更履歴を更新します。`search-release.yml` の手動実行で Windows x64 の ZIP を検証できます。`vX.Y.Z` タグのプッシュで GitHub Release に公開します。
