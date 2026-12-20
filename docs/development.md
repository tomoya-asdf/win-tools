# 開発・検証・リリース

Windows x64 / .NET 10 SDK でリポジトリ直下の `Build-WinTools.bat` を実行します。`bin/` にランチャー・検索エンジン・分割エクスプローラ・ワークスペース・CLI・MCP Serverを発行し、ランチャーの `--self-test` を実行します。続けて PowerShell で検索テストを実行します。

## ソース構成

- `tools/launcher/native/Program.cs`: プロセス起動・引数処理。プロジェクト、実行ファイル名、ビルトイン定義の配置は維持します。
- `tools/launcher/native/Application/`: 常駐処理、ランチャー画面、ツールカタログ、起動キー、更新。
- `tools/launcher/native/Features/`: 検索、設定、クリップボード、履歴、ツール、ワークスペース。仮想デスクトップ関連は `Features/Workspaces/VirtualDesktop/`。
- `tools/launcher/native/Infrastructure/`: 画面共通部品、アイコン描画、一覧並べ替え、共通コマンド実行・引数解析・MCPポリシー。
- `tools/search/engine/`: 検索インデックス、走査、文書抽出、進捗、定時更新。
- `tools/workspace/native/`: ランチャーの共通ソースをリンクするワークスペース専用 EXE。単一 UI プロセスと名前付きパイプで管理、カード、メモを隔離します。
- `tools/explorer/native/`: 分割エクスプローラの独立 EXE。Shell ビュー、配置保存、テーマの実装はランチャーと共有します。
- `tools/cli/native/`, `tools/mcp/native/`: 共通ソースをリンクするコンソールEXE。GUIとは別のエントリーポイントを持ちます。
- `tools/logs/lib/`: NTFS USN Journal の読み取りライブラリ。

SDK の既定の C# ファイル glob でサブフォルダもビルド対象です。GitHub Actions、`Build-WinTools.bat`、配布物が参照する csproj、実行ファイル、`WinTools.Builtins.json` の場所は維持します。

```powershell
.\tests\search\Smoke-Test.ps1 -Engine ".\bin\WinTools.Search.exe"
.\tests\integration\Smoke-Test.ps1 -Bin ".\bin"
```

Windows Shell ビューの実機試験は `WinTools.Launcher.exe --self-test-explorer --log explorer-test.log` で実行します。専用一時フォルダーを使ったナビゲーション・検索結果・戻る操作・表示モード変更、ペイン名保存、操作メニューの繰り返し表示、狭いウィンドウでの表示を確認します。

## 確認事項

- ランチャー: 連続起動、トレイ復帰、起動キー、設定移行、履歴・定型文、外観設定・リセット。
- 一覧作成・一時保存・フォルダ比較: 出力・中止・削除対象・同名ファイル・アクセス拒否を専用テストデータで確認。
- ワークスペース: 対応/非対応 OS の制限、作成・移動・終了、監視・配置・外観は [手動試験](../tests/launcher/Workspace-Manual-Test.md) を参照。
- 壁紙: ワークスペース別の色・画像・既定画像、切替連動、Windows 10の任意設定を確認。
- 一時保存: 管理画面の一覧・ファイル/フォルダーコピー・記録済み項目の一括削除を確認。
- ファイル監視: 作成・削除・名前変更の通知、通知オフ、監視停止後の通知停止を確認。
- 検索: 暗号化・旧キャッシュ移行、UNC 切断・再照合、大規模データでの速度・RAM・容量を確認。

業務資料、履歴、設定・鍵、ビルド成果物はコミットしません。

## リリース

Launcher / Search / Explorer / Workspace / CLI / MCP の各 `.csproj` の Version、変更履歴、タグを一致させます。テスト後、変更をコミットし、対象ブランチと注釈付きタグを push します。

```powershell
git push origin main
git tag -a vX.Y.Z -m "Release vX.Y.Z"
git push origin vX.Y.Z
```

`.github/workflows/search-release.yml` が `v*` タグで Windows x64 のビルド、検索・ランチャー・CLI/MCPのスモークテスト、`WinTools-win-x64.zip` の GitHub Release 公開を行います。Actions の成功と Release の ZIP を確認してください。既に公開したタグは上書きせず、次のバージョンを使用します。

仮想デスクトップの非公開 COM API は [`DesktopHelper.cs`](../tools/launcher/native/Features/Workspaces/DesktopHelper.cs) に分離し、`--desktop-helper` 経由で呼び出します。`--self-test` は実際の COM を使わず、最低ビルド判定と子プロセスの成功・COM エラー・異常終了・タイムアウトを確認します。実機では [回帰試験](../tests/launcher/Workspace-Manual-Test.md) を実施してください。

仮想デスクトップの ABI 更新・診断・テスト手順は [virtual-desktop.md](virtual-desktop.md) を参照。
