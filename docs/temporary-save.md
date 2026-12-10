# 一時保存

ツール検索の「一時保存へコピー」または右クリックの「コピーして開く（一時保存）」を使います。既定の保存先は `%USERPROFILE%/一時保存フォルダ`。コピー名に日時が付き、原本は変更しません。

`%LOCALAPPDATA%/WinTools/TemporaryCopies.db` にコピー元・保存先・日時・識別情報を記録します。「一時保存フォルダを空にする」は確認後に現在の保存先の記録済みコピーのみ削除します。旧版の未記録コピー、後から追加したファイル、同名の別ファイルは残ります。

保存期間は既定7日（1–365日）。設定の「右クリックで一時保存」で変更し、下部の保存ボタンで確定します。起動時・設定保存時・常駐中1時間ごとに、全保存先の期限切れコピーを削除します。使用中などで失敗した項目は次回再試行します。

コマンドライン:

```powershell
WinTools.Launcher.exe --temporary-copy "対象パス"
WinTools.Launcher.exe --temporary-copy "対象パス" --folder "保存先"
WinTools.Launcher.exe --temporary-clear
```
