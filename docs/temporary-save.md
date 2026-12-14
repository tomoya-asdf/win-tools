# 一時保存

ツール検索の「一時保存の管理」から一時保存をまとめて操作できます。保存済みファイル・フォルダーの一覧、ファイルまたはフォルダーのコピー、保存フォルダーを空にする操作を利用できます。既定の保存先は `%USERPROFILE%/一時保存フォルダ` です。

`%LOCALAPPDATA%/WinTools/TemporaryCopies.db` にコピー元・保存先・日時・識別情報を記録します。「一時保存フォルダーを空にする」は確認後、Win Toolsが記録したコピーだけを削除します。旧版の未記録コピー、後から追加したファイル、同名の別ファイルは残ります。

保存期間は既定7日（1〜365日）です。設定から変更でき、起動時・設定保存時・常駐中1時間ごとに期限切れの記録済みコピーを削除します。使用中などで削除できなかった項目は次回再試行します。

コマンドラインからの操作も引き続き利用できます。

```powershell
WinTools.Launcher.exe --temporary-copy "対象パス"
WinTools.Launcher.exe --temporary-copy "対象パス" --folder "保存先"
WinTools.Launcher.exe --temporary-clear
```
