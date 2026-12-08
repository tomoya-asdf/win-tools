# GUI utilities are intentionally session-scoped; no clipboard or watcher data is written to disk.
function Set-WinToolsControlTheme {
  param($Control, [hashtable]$Theme)
  $bg = [Drawing.ColorTranslator]::FromHtml($Theme.Background)
  $fg = [Drawing.ColorTranslator]::FromHtml($Theme.Foreground)
  $surface = [Drawing.ColorTranslator]::FromHtml($Theme.Surface)
  if ($Control -is [Windows.Forms.Button]) {
    $Control.UseVisualStyleBackColor = $false; $Control.FlatStyle = 'Flat'
    $Control.BackColor = $surface; $Control.ForeColor = $fg
  } elseif ($Control -is [Windows.Forms.TextBoxBase] -or $Control -is [Windows.Forms.ListView] -or
            $Control -is [Windows.Forms.ListBox] -or $Control -is [Windows.Forms.ComboBox] -or
            $Control -is [Windows.Forms.NumericUpDown]) {
    $Control.BackColor = $surface; $Control.ForeColor = $fg
  } else { $Control.BackColor = $bg; $Control.ForeColor = $fg }
  if ($Control -is [Windows.Forms.TabControl]) {
    $Control.Tag = $Theme
    $Control.DrawMode = 'OwnerDrawFixed'
    $Control.add_DrawItem({
      param($sender,$e)
      $t = $sender.Tag
      $selected = $e.Index -eq $sender.SelectedIndex
      $fill = [Drawing.ColorTranslator]::FromHtml($(if ($selected) { $t.Surface } else { $t.Background }))
      $brush = [Drawing.SolidBrush]::new($fill)
      try {
        $e.Graphics.FillRectangle($brush,$e.Bounds)
        [Windows.Forms.TextRenderer]::DrawText($e.Graphics,$sender.TabPages[$e.Index].Text,$sender.Font,$e.Bounds,[Drawing.ColorTranslator]::FromHtml($t.Foreground),[Windows.Forms.TextFormatFlags]::HorizontalCenter -bor [Windows.Forms.TextFormatFlags]::VerticalCenter)
      } finally { $brush.Dispose() }
    })
  }
  foreach ($child in $Control.Controls) { Set-WinToolsControlTheme -Control $child -Theme $Theme }
}
function New-WinToolsExtraDialog {
  param($Owner,[string]$Title)
  $dialog = [Windows.Forms.Form]::new()
  $dialog.Tag = $Owner.Tag
  $dialog.Text = $Title; $dialog.Font = $Owner.Font; $dialog.StartPosition = 'CenterParent'
  $dialog.ShowInTaskbar = $false; $dialog.Size = [Drawing.Size]::new(820,500)
  $dialog.MinimumSize = [Drawing.Size]::new(620,360); $dialog.Padding = [Windows.Forms.Padding]::new(10)
  return $dialog
}
function New-WinToolsExtraList {
  param([string[]]$Headers)
  $list = [Windows.Forms.ListView]::new(); $list.Dock = 'Fill'; $list.View = 'Details'
  $list.FullRowSelect = $true; $list.MultiSelect = $false; $list.HideSelection = $false
  foreach ($header in $Headers) { [void]$list.Columns.Add($header,150) }
  return $list
}
function New-WinToolsExtraBar {
  $bar = [Windows.Forms.FlowLayoutPanel]::new(); $bar.Dock = 'Top'; $bar.AutoSize = $true
  return $bar
}
function Add-WinToolsExtraRecord {
  param($List,[string[]]$Values,$Data)
  $row = $List.Items.Add($Values[0]); $row.Tag = $Data
  foreach ($value in ($Values | Select-Object -Skip 1)) { [void]$row.SubItems.Add($value) }
}
function Show-WinToolsCustomToolEditor {
  param($Owner,$Theme)
  $dialog = New-WinToolsExtraDialog $Owner '独自ツールの管理'
  $state = @{ Tools = @(Get-WinToolsCustomTools) }
  $items = New-WinToolsExtraList @('名前','パス / URL','キーワード')
  $items.Columns[1].Width = 400
  $fields = New-WinToolsFieldPanel
  $nameBox = Add-WinToolsField $fields '名前'
  $pathBox = Add-WinToolsField $fields 'パス / URL' -File -Folder
  $keywordsBox = Add-WinToolsField $fields '検索キーワード'
  $bar = New-WinToolsExtraBar
  $add = New-WinToolsButton '新規追加'; $update = New-WinToolsButton '選択項目を更新'; $delete = New-WinToolsButton '削除'; $done = New-WinToolsButton '閉じる'
  $bar.Controls.AddRange(@($add,$update,$delete,$done))
  $dialog.Controls.Add($items); $dialog.Controls.Add($bar); $dialog.Controls.Add($fields)
  function Refresh-CustomToolRows {
    $items.Items.Clear()
    foreach ($tool in $state.Tools) { Add-WinToolsExtraRecord $items @($tool.Name,$tool.Path,$tool.Keywords) $tool }
  }
  function Save-CustomToolEdit {
    param([bool]$Update)
    try {
      if ($Update -and -not $items.SelectedItems.Count) { throw '更新する項目を選択してください。' }
      $id = if ($Update) { $items.SelectedItems[0].Tag.Id } else { [guid]::NewGuid().ToString('N') }
      $tool = ConvertTo-WinToolsCustomTool ([pscustomobject]@{ Id=$id; Name=$nameBox.Text; Path=$pathBox.Text; Keywords=$keywordsBox.Text })
      $next = @($state.Tools | Where-Object Id -ne $id) + @($tool)
      Save-WinToolsCustomTools -Tools $next
      $state.Tools = $next; Refresh-CustomToolRows
      $nameBox.Clear(); $pathBox.Clear(); $keywordsBox.Clear()
    } catch { [void][Windows.Forms.MessageBox]::Show($dialog,$_.Exception.Message,'独自ツール','OK','Error') }
  }
  $items.add_SelectedIndexChanged({
    if ($items.SelectedItems.Count) { $tool = $items.SelectedItems[0].Tag; $nameBox.Text = $tool.Name; $pathBox.Text = $tool.Path; $keywordsBox.Text = $tool.Keywords }
  })
  $add.add_Click({ Save-CustomToolEdit $false }); $update.add_Click({ Save-CustomToolEdit $true })
  $delete.add_Click({
    if (-not $items.SelectedItems.Count) { return }
    if ([Windows.Forms.MessageBox]::Show($dialog,'登録を削除しますか？ 実ファイルは削除しません。','確認','YesNo','Question','Button2') -ne 'Yes') { return }
    try {
      $id = $items.SelectedItems[0].Tag.Id; $next = @($state.Tools | Where-Object Id -ne $id)
      Save-WinToolsCustomTools -Tools $next; $state.Tools = $next; Refresh-CustomToolRows
      $nameBox.Clear(); $pathBox.Clear(); $keywordsBox.Clear()
    } catch { [void][Windows.Forms.MessageBox]::Show($dialog,$_.Exception.Message,'独自ツール','OK','Error') }
  })
  $done.add_Click({ $dialog.Close() }); $dialog.CancelButton = $done
  try { Refresh-CustomToolRows; Set-WinToolsControlTheme $dialog $Theme; [void]$dialog.ShowDialog($Owner) }
  finally { $dialog.Dispose() }
}
function Show-WinToolsHistoryView {
  param($Owner,$Theme)
  Import-Module (Join-Path $PSScriptRoot 'WinToolsHistory.psm1')
  $dialog = New-WinToolsExtraDialog $Owner '実行履歴'
  $rows = New-WinToolsExtraList @('実行日時','ツール名','結果','所要時間 (ms)','エラー')
  $rows.Columns[0].Width = 180; $rows.Columns[1].Width = 230; $rows.Columns[4].Width = 260
  $bar = New-WinToolsExtraBar
  $queryBox = [Windows.Forms.TextBox]::new(); $queryBox.Width = 180; $queryBox.AccessibleName = '履歴検索'
  $resultFilter = [Windows.Forms.ComboBox]::new(); $resultFilter.DropDownStyle = 'DropDownList'
  $resultFilter.Items.AddRange(@('すべて','Succeeded','Launched','Failed','Cancelled')); $resultFilter.SelectedIndex = 0
  $refreshButton = New-WinToolsButton '更新'; $export = New-WinToolsButton 'CSV保存'; $done = New-WinToolsButton '閉じる'
  $bar.Controls.AddRange(@($queryBox,$resultFilter,$refreshButton,$export,$done))
  $dialog.Controls.Add($rows); $dialog.Controls.Add($bar)
  $state = @{ Records = @(); Filtered = @() }
  function Refresh-HistoryRows {
    $state.Filtered = @($state.Records | Where-Object {
      ($resultFilter.SelectedIndex -eq 0 -or $_.Status -eq $resultFilter.SelectedItem) -and
      ((@($_.Name,$_.Kind,$_.ToolPath,$_.Error) -join ' ').IndexOf($queryBox.Text,[StringComparison]::OrdinalIgnoreCase) -ge 0)
    })
    $rows.Items.Clear()
    foreach ($record in $state.Filtered) {
      Add-WinToolsExtraRecord $rows @(([DateTimeOffset]::Parse($record.StartTime).LocalDateTime.ToString('yyyy-MM-dd HH:mm:ss')),$record.Name,$record.Status,[string]$record.DurationMs,[string]$record.Error) $record
    }
  }
  $queryBox.add_TextChanged({ Refresh-HistoryRows }); $resultFilter.add_SelectedIndexChanged({ Refresh-HistoryRows })
  $refreshButton.add_Click({ try { $state.Records = @(Get-WinToolsHistory -Last 1000); Refresh-HistoryRows } catch { [void][Windows.Forms.MessageBox]::Show($dialog,$_.Exception.Message) } })
  $rows.add_ItemActivate({ if ($rows.SelectedItems.Count) { Show-WinToolsResult $dialog '実行詳細' ($rows.SelectedItems[0].Tag | Format-List * | Out-String) } })
  $export.add_Click({
    $file = [Windows.Forms.SaveFileDialog]::new(); $file.Filter = 'CSV (*.csv)|*.csv'; $file.FileName = 'WinToolsHistory.csv'
    try {
      if ($file.ShowDialog($dialog) -eq 'OK') {
        # Quote spreadsheet formula-like values as text.
        $state.Filtered | ForEach-Object {
          $record = $_; $safe = [ordered]@{}
          foreach ($key in @('StartTime','EndTime','Name','Kind','ToolPath','Status','DurationMs','Error')) {
            $value = [string]$record.$key; $safe[$key] = if ($value -match '^\s*[=+@-]') { "'" + $value } else { $value }
          }; [pscustomobject]$safe
        } | Export-Csv -LiteralPath $file.FileName -NoTypeInformation -Encoding UTF8
      }
    } catch { [void][Windows.Forms.MessageBox]::Show($dialog,$_.Exception.Message) } finally { $file.Dispose() }
  })
  $done.add_Click({ $dialog.Close() }); $dialog.CancelButton = $done
  try { $state.Records = @(Get-WinToolsHistory -Last 1000); Refresh-HistoryRows; Set-WinToolsControlTheme $dialog $Theme; [void]$dialog.ShowDialog($Owner) }
  finally { $dialog.Dispose() }
}
function Show-WinToolsClipboardView {
  param($Owner,$Theme)
  $dialog = New-WinToolsExtraDialog $Owner 'クリップボード履歴（セッション内）'
  $rows = New-WinToolsExtraList @('取得日時','テキスト（先頭）'); $rows.Columns[1].Width = 560
  $bar = New-WinToolsExtraBar
  $capture = New-WinToolsButton '現在のテキストを取得'; $copy = New-WinToolsButton '選択内容をコピー'
  $clear = New-WinToolsButton '履歴を消去'; $done = New-WinToolsButton '閉じる'
  $auto = [Windows.Forms.CheckBox]::new(); $auto.Text = '自動取得（画面を開いている間のみ）'; $auto.AutoSize = $true
  $bar.Controls.AddRange(@($capture,$copy,$clear,$done,$auto))
  $preview = [Windows.Forms.TextBox]::new(); $preview.Dock = 'Bottom'; $preview.Multiline = $true; $preview.ReadOnly = $true; $preview.Height = 110; $preview.ScrollBars = 'Vertical'
  $dialog.Controls.Add($rows); $dialog.Controls.Add($preview); $dialog.Controls.Add($bar)
  $captureTimer = [Windows.Forms.Timer]::new(); $captureTimer.Interval = 750
  $clipState = @{ Last = $null }
  function Read-ClipboardEntry {
    param([switch]$Silent)
    try {
      if (-not [Windows.Forms.Clipboard]::ContainsText()) { return }
      $text = [Windows.Forms.Clipboard]::GetText()
      if ($text.Length -gt 65536) { throw '64K文字を超えるテキストは取得できません。' }
      if (-not $text -or $clipState.Last -ceq $text) { return }
      $clipState.Last = $text
      $summary = ($text -replace '[\r\n\t]',' '); if ($summary.Length -gt 120) { $summary = $summary.Substring(0,120) + '…' }
      $row = [Windows.Forms.ListViewItem]::new((Get-Date -Format 'HH:mm:ss')); [void]$row.SubItems.Add($summary); $row.Tag = $text
      $rows.Items.Insert(0,$row) | Out-Null
      if ($rows.Items.Count -gt 100) { $rows.Items.RemoveAt($rows.Items.Count - 1) }
    } catch { if (-not $Silent) { [void][Windows.Forms.MessageBox]::Show($dialog,$_.Exception.Message) } }
  }
  $capture.add_Click({ Read-ClipboardEntry })
  $captureTimer.add_Tick({ Read-ClipboardEntry -Silent })
  $auto.add_CheckedChanged({
    if ($auto.Checked) {
      if ([Windows.Forms.MessageBox]::Show($dialog,'有効中は他のアプリでコピーしたテキストも取得します。パスワードや機密情報をコピーしないでください。履歴は画面を閉じると消去します。','自動取得','YesNo','Warning','Button2') -ne 'Yes') { $auto.Checked = $false; return }
      $captureTimer.Start()
    } else { $captureTimer.Stop() }
  })
  $rows.add_SelectedIndexChanged({ $preview.Text = if ($rows.SelectedItems.Count) { [string]$rows.SelectedItems[0].Tag } else { '' } })
  $copy.add_Click({ if ($rows.SelectedItems.Count) { try { [Windows.Forms.Clipboard]::SetText([string]$rows.SelectedItems[0].Tag) } catch { [void][Windows.Forms.MessageBox]::Show($dialog,$_.Exception.Message) } } })
  $clear.add_Click({ $auto.Checked = $false; $rows.Items.Clear(); $preview.Clear(); $clipState.Last = $null }); $done.add_Click({ $dialog.Close() }); $dialog.CancelButton = $done
  try { Set-WinToolsControlTheme $dialog $Theme; [void]$dialog.ShowDialog($Owner) }
  finally { $captureTimer.Stop(); $captureTimer.Dispose(); $rows.Items.Clear(); $preview.Clear(); $clipState.Last = $null; $dialog.Dispose() }
}
function Show-WinToolsFileMonitorView {
  param($Owner,$Theme)
  $dialog = New-WinToolsExtraDialog $Owner 'ファイル変更監視（セッション内）'
  $fields = New-WinToolsFieldPanel; $folder = Add-WinToolsField $fields '監視フォルダ' -Folder
  $rows = New-WinToolsExtraList @('時刻','操作','パス'); $rows.Columns[2].Width = 500
  $bar = New-WinToolsExtraBar
  $subdirs = [Windows.Forms.CheckBox]::new(); $subdirs.Text = 'サブフォルダを含む'; $subdirs.AutoSize = $true
  $start = New-WinToolsButton '監視開始'; $stop = New-WinToolsButton '停止'; $clear = New-WinToolsButton '表示を消去'; $done = New-WinToolsButton '閉じる'
  $stop.Enabled = $false; $bar.Controls.AddRange(@($subdirs,$start,$stop,$clear,$done))
  $dialog.Controls.Add($rows); $dialog.Controls.Add($bar); $dialog.Controls.Add($fields)
  $state = @{ Watcher = $null; Prefix = 'WinToolsMonitor-' + [guid]::NewGuid().ToString('N'); Sources = @() }
  $poll = [Windows.Forms.Timer]::new(); $poll.Interval = 250
  function Stop-FileMonitor {
    $poll.Stop()
    if ($state.Watcher) { $state.Watcher.EnableRaisingEvents = $false; $state.Watcher.Dispose(); $state.Watcher = $null }
    foreach ($source in $state.Sources) {
      Unregister-Event -SourceIdentifier $source -ErrorAction SilentlyContinue
      Remove-Event -SourceIdentifier $source -ErrorAction SilentlyContinue
    }
    $state.Sources = @(); $start.Enabled = $true; $stop.Enabled = $false; $folder.Enabled = $true; $subdirs.Enabled = $true
  }
  $start.add_Click({
    try {
      $target = Get-Item -LiteralPath $folder.Text.Trim() -ErrorAction Stop
      if (-not $target.PSIsContainer -or $target.PSProvider.Name -ne 'FileSystem') { throw 'フォルダを指定してください。' }
      $state.Watcher = [IO.FileSystemWatcher]::new($target.FullName)
      $state.Watcher.IncludeSubdirectories = $subdirs.Checked
      foreach ($eventName in @('Created','Changed','Deleted','Renamed','Error')) {
        $source = $state.Prefix + '-' + $eventName
        Register-ObjectEvent -InputObject $state.Watcher -EventName $eventName -SourceIdentifier $source | Out-Null
        $state.Sources += $source
      }
      $state.Watcher.EnableRaisingEvents = $true; $poll.Start()
      $start.Enabled = $false; $stop.Enabled = $true; $folder.Enabled = $false; $subdirs.Enabled = $false
    } catch { Stop-FileMonitor; [void][Windows.Forms.MessageBox]::Show($dialog,$_.Exception.Message) }
  })
  $poll.add_Tick({
    $events = @(foreach ($source in $state.Sources) { Get-Event -SourceIdentifier $source -ErrorAction SilentlyContinue })
    foreach ($event in ($events | Sort-Object EventIdentifier | Select-Object -First 300)) {
      try {
        $eventData = $event.SourceEventArgs
        $kind = $event.SourceIdentifier.Substring($state.Prefix.Length + 1)
        $path = if ($kind -eq 'Error') { '監視エラー・イベント欠落の可能性: ' + $eventData.GetException().Message } elseif ($kind -eq 'Renamed') { $eventData.OldFullPath + ' → ' + $eventData.FullPath } else { $eventData.FullPath }
        Add-WinToolsExtraRecord $rows @($event.TimeGenerated.ToString('HH:mm:ss.fff'),$kind,$path) $null
        if ($rows.Items.Count -gt 1000) { $rows.Items.RemoveAt(0) }
      } finally { Remove-Event -EventIdentifier $event.EventIdentifier -ErrorAction SilentlyContinue }
    }
    # Drop old queued events after a burst instead of unbounded UI backlog.
    if ($events.Count -gt 300) {
      foreach ($event in ($events | Sort-Object EventIdentifier | Select-Object -Skip 300)) { Remove-Event -EventIdentifier $event.EventIdentifier -ErrorAction SilentlyContinue }
      Add-WinToolsExtraRecord $rows @((Get-Date -Format 'HH:mm:ss'),'Overflow','イベント多数のため一部省略') $null
      if ($rows.Items.Count -gt 1000) { $rows.Items.RemoveAt(0) }
    }
  })
  $stop.add_Click({ Stop-FileMonitor }); $clear.add_Click({ $rows.Items.Clear() }); $done.add_Click({ $dialog.Close() }); $dialog.CancelButton = $done
  try { Set-WinToolsControlTheme $dialog $Theme; [void]$dialog.ShowDialog($Owner) }
  finally { Stop-FileMonitor; $poll.Dispose(); $dialog.Dispose() }
}
function Show-WinToolsExtraTool {
  param([string]$Kind,$Owner,$Theme)
  switch ($Kind) {
    'ExecutionHistory' { Show-WinToolsHistoryView $Owner $Theme }
    'ClipboardHistory' { Show-WinToolsClipboardView $Owner $Theme }
    'FileMonitor' { Show-WinToolsFileMonitorView $Owner $Theme }
  }
}
$customToolButton = New-WinToolsButton '独自ツールの管理…'
Add-PaletteRow 'ツール管理' $customToolButton
$customToolButton.add_Click({
  $view.DialogDepth++
  try { Show-WinToolsCustomToolEditor $form $theme; Read-ToolList }
  catch { [void][Windows.Forms.MessageBox]::Show($form,$_.Exception.Message,'独自ツール','OK','Error') }
  finally { $view.DialogDepth-- }
})
