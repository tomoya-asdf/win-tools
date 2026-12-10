# 開発・検証・リリース

Windows x64 / .NET 10 SDK でリポジトリ直下の `Build-WinTools.bat` を実行します。`bin/` にランチャー・検索エンジンを発行し、ランチャーの `--self-test` を実行します。続けて PowerShell で検索テストを実行します。

```powershell
.\tests\search\Smoke-Test.ps1 -Engine ".\bin\WinTools.Search.exe"
```

## 確認事項

- ランチャー: 連続起動、トレイ復帰、起動キー、設定移行、履歴・定型文、外観設定・リセット。
- 一覧作成・一時保存・フォルダ比較: 出力・中止・削除対象・同名ファイル・アクセス拒否を専用テストデータで確認。
- ワークスペース: 対応/非対応 OS の制限、作成・移動・終了、監視・配置・外観は [手動試験](../tests/launcher/Workspace-Manual-Test.md) を参照。
- 検索: 暗号化・旧キャッシュ移行、UNC 切断・再照合、大規模データでの速度・RAM・容量を確認。

業務資料、履歴、設定・鍵、ビルド成果物はコミットしません。

## リリース

ランチャーの `WinTools.Launcher.csproj` の Version とタグを一致させます。テスト後、変更をコミットし、対象ブランチと注釈付きタグを push します（v2.7.0 の例）。

```powershell
git push origin main
git tag -a v2.7.0 -m "Release v2.7.0"
git push origin v2.7.0
```

`.github/workflows/search-release.yml` が `v*` タグで Windows x64 のビルド、検索・ランチャーのスモークテスト、`WinTools-win-x64.zip` の GitHub Release 公開を行います。Actions の成功と Release の ZIP を確認してください。既に公開したタグは上書きせず、次のバージョンを使用します。

仮想デスクトップの非公開 COM API は `DesktopHelper.cs` に分離し、`--desktop-helper` 経由で呼び出します。`--self-test` は実際の COM を使わず、最低ビルド判定と子プロセスの成功・COM エラー・異常終了・タイムアウトを確認します。実機では [回帰試験](../tests/launcher/Workspace-Manual-Test.md) を実施してください。

仮想デスクトップの ABI 更新・診断・テスト手順は [virtual-desktop.md](virtual-desktop.md) を参照。
