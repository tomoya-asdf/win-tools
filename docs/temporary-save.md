# 一時保存ツール

ツール検索または右クリックメニューから利用できます。既定の保存先は `%USERPROFILE%\一時保存フォルダ` です。セットアップタブから変更できます。

## コピー

```cmd
bin\WinTools.Launcher.exe --temporary-copy "C:\Work\案件.xlsx" --folder "D:\一時保存"
```

ファイル・フォルダを `【一時保存】＜YYYYMMDDHHmmss＞元の名前` でコピーして開きます。同名が存在する場合は連番を付け、上書きしません。コピー元配下へのコピーやリンクを含む項目は拒否します。`tools/temporary-save/Copy-TemporaryItem.bat` にドラッグしても実行できます。

## 削除

```cmd
bin\WinTools.Launcher.exe --temporary-clear "D:\一時保存"
```

対象フォルダ直下の一時保存名（14桁、従来のミリ秒付き、8桁形式）の項目だけを対象とし、個別に確認して削除します。通常の項目は対象外です。旧 WhatIf 引数はありません。

## 監視

```cmd
bin\WinTools.Launcher.exe --temporary-watch "D:\一時保存"
```

自動リネーム監視はタスクトレイの Exit で終了できます。同じ保存先の多重起動を防止します。旧 PowerShell 引数は使用できません。
