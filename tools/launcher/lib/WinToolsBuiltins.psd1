@{ Tools = @(
    @{ Name = 'フォルダ比較'; Kind = 'FolderCompare'; Keywords = 'diff compare 差分'; Path = 'tools\files\Compare-Folders.ps1' },
    @{ Name = '業務イベントログ'; Kind = 'WorkLogs'; Keywords = 'event log イベント'; Path = 'tools\logs\Get-WorkEventLog.ps1' },
    @{ Name = 'フォルダ操作履歴（管理者）'; Kind = 'FolderLogs'; Path = 'tools\logs\Get-RecentFolderActivity.ps1' },
    @{ Name = '一時保存へコピー'; Kind = 'TemporaryCopy'; Path = 'tools\temporary-save\Copy-TemporaryItem.ps1' },
    @{ Name = '一時保存のコピー品を削除'; Kind = 'TemporaryClear'; Path = 'tools\temporary-save\Clear-TemporaryFolder.ps1' },
    @{ Name = '一時保存の自動リネーム監視を起動'; Kind = 'TemporaryWatch'; Path = 'tools\temporary-save\Start-TemporaryFolderWatcher.ps1' },
    @{ Name = 'Win Toolsの実行履歴'; Kind = 'ExecutionHistory'; Keywords = 'history log 履歴'; Path = 'tools\launcher\Get-WinToolsHistory.ps1' },
    @{ Name = 'クリップボード履歴'; Kind = 'ClipboardHistory'; Keywords = 'clipboard copy コピー'; GuiOnly = $true },
    @{ Name = 'ファイル変更監視'; Kind = 'FileMonitor'; Keywords = 'watch monitor 監視'; GuiOnly = $true }
  ) }
