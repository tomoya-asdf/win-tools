# セットアップ

[README](../README.md)

Win Tools の「セットアップ」タブで、起動キー、一時保存先、Excel の読み取り専用メニューを登録・更新・解除できます。登録は現在のユーザーが対象で、管理者権限は不要です。

旧 JScript 方式の起動キーと右クリックメニューは、キーと保存先を確認してから「登録・更新」を押してください。起動キーで開くときのコンソール表示は、[パレットの設定](launcher.md#パレットの見た目と起動時のコンソール)で変更できます。一時保存先を変更すると、ランチャー内のコピー・削除・監視でもそのフォルダが初期値になります。右クリックメニューの解除後はプロファイル直下の一時保存フォルダに戻ります。

PowerShell で設定する場合は、以下のコマンドをリポジトリのルートで実行します。

## 起動ショートカットキー

スタートメニューに`Win Tools.lnk`を作成し、既定で **Ctrl + Alt + W** を割り当てます。

```powershell
./setup/Register-WinToolsShortcut.ps1

# キーを変更
./setup/Register-WinToolsShortcut.ps1 -HotKey 'CTRL+ALT+T'

# 登録内容の確認のみ / 解除
./setup/Register-WinToolsShortcut.ps1 -WhatIf
./setup/Register-WinToolsShortcut.ps1 -Unregister
```

通常権限で起動します。他のアプリとのキー競合は自動判定しません。リポジトリを移動した場合は再登録してください。

## 右クリックメニュー

```powershell
# 一時保存へコピー
./setup/Register-WinToolsMenus.ps1 -RegisterContextMenu

# Excelを読み取り専用で開く
./setup/Register-WinToolsMenus.ps1 -RegisterExcelReadOnly

# 起動キーと両メニューをまとめて登録（-WhatIfで事前確認）
./setup/Register-WinToolsMenus.ps1 -RegisterShortcut -RegisterContextMenu -RegisterExcelReadOnly
```

一時保存先は`%USERPROFILE%\一時保存フォルダ`です。変更する場合は`-TemporaryFolderPath 'D:\一時保存'`を付け、コピー・削除・監視にも同じ保存先を指定します。[一時保存の詳細](temporary-save.md)

Excelの対象は`.xlsx`・`.xlsm`・`.xls`・`.xlsb`・`.csv`です。デスクトップ版 Excel がインストールされている環境で登録でき、`EXCEL.EXE /r` を直接実行します。登録先は `HKCU\Software\Classes\SystemFileAssociations\<拡張子>\shell\OpenReadOnly` です。

## 右クリックメニューの解除

```powershell
./setup/Unregister-TemporarySaveMenu.ps1
./setup/Unregister-ExcelReadOnlyMenu.ps1
```

登録・解除は`-WhatIf`に対応します。リポジトリや保存先を移動した場合は、メニューを再登録してください。

## 以前の構成からの移行

旧セットアップで一時保存先を`home/`へのJunctionにしていた場合だけ、次の対応が必要です。

1. 監視をトレイの`Exit`で終了します。
2. リンク先のデータをリポジトリ外へコピーし、内容を確認します。
3. プロファイル側のリンクだけを解除し、通常の保存先を作成してデータを戻します。リンク先を再帰削除しないでください。
4. メニューと監視のショートカットを現在のスクリプトへ登録し直します。

## 実行ポリシー

ランチャーのバッチ、起動ショートカット、一時保存の右クリックメニューは、Windows PowerShell を `-NoProfile -Sta -ExecutionPolicy Bypass -File` で起動します。この指定は起動した PowerShell セッション向けで、グループポリシーやウイルス対策の検査は変更しません。一時保存ツールの個別バッチは既存の実行ポリシーに従います。

旧登録を更新して起動キーと右クリックコピーを確認した後、プロジェクト直下に `Start-WinTools.js` が残っていれば削除できます。ブロックが残る場合は、検出名・対象ファイル・発生時刻を控え、管理端末では社内 IT に確認してください。
