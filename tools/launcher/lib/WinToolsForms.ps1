function Add-WinToolsField {
  param($Panel, [string]$Label, [string]$Value, [switch]$Folder, [switch]$File)
  $row = $Panel.RowCount++
  $Panel.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize')) | Out-Null
  $caption = [Windows.Forms.Label]::new()
  $caption.Text = $Label
  $caption.AutoSize = $true
  $caption.Margin = [Windows.Forms.Padding]::new(0, 8, 10, 0)
  $text = [Windows.Forms.TextBox]::new()
  $text.Dock = 'Fill'
  $text.Text = $Value
  $Panel.Controls.Add($caption, 0, $row)
  $Panel.Controls.Add($text, 1, $row)
  if ($Folder -or $File) {
    $buttons = [Windows.Forms.FlowLayoutPanel]::new()
    $buttons.AutoSize = $true
    $buttons.WrapContents = $false
    $buttons.Margin = [Windows.Forms.Padding]::new(0)
    $Panel.Controls.Add($buttons, 2, $row)
    if ($File) {
      $button = New-WinToolsButton 'ファイル…'
      $button.Tag = $text
      $button.add_Click({
        param($sender, $eventArgs)
        $dialog = [Windows.Forms.OpenFileDialog]::new()
        try {
          if ($dialog.ShowDialog($sender.FindForm()) -eq 'OK') { $sender.Tag.Text = $dialog.FileName }
        } finally { $dialog.Dispose() }
      })
      $buttons.Controls.Add($button)
    }
    if ($Folder) {
      $button = New-WinToolsButton 'フォルダ…'
      $button.Tag = $text
      $button.add_Click({
        param($sender, $eventArgs)
        $dialog = [Windows.Forms.FolderBrowserDialog]::new()
        try {
          if ([IO.Directory]::Exists($sender.Tag.Text)) { $dialog.SelectedPath = $sender.Tag.Text }
          if ($dialog.ShowDialog($sender.FindForm()) -eq 'OK') { $sender.Tag.Text = $dialog.SelectedPath }
        } finally { $dialog.Dispose() }
      })
      $buttons.Controls.Add($button)
    }
  }
  return $text
}

function New-WinToolsButton {
  param([string]$Text)
  $button = [Windows.Forms.Button]::new()
  $button.AutoSize = $true
  $button.MinimumSize = [Drawing.Size]::new(76, 30)
  $button.Text = $Text
  return $button
}

function New-WinToolsFieldPanel {
  $panel = [Windows.Forms.TableLayoutPanel]::new()
  $panel.Dock = 'Top'
  $panel.AutoSize = $true
  $panel.AutoSizeMode = 'GrowAndShrink'
  $panel.ColumnCount = 3
  $panel.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('AutoSize')) | Out-Null
  $panel.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('Percent', 100)) | Out-Null
  $panel.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('AutoSize')) | Out-Null
  return $panel
}

function Get-WinToolsToolOptions {
  param($Item, $Owner)
  if ($Item.Kind -notin 'FolderCompare', 'WorkLogs', 'TemporaryCopy', 'TemporaryClear', 'TemporaryWatch') { return @{} }
  $dialog = [Windows.Forms.Form]::new()
  try {
    $dialog.Text = $Item.Name
    $dialog.Font = $Owner.Font
    $dialog.FormBorderStyle = 'FixedDialog'
    $dialog.MinimizeBox = $false
    $dialog.MaximizeBox = $false
    $dialog.ShowInTaskbar = $false
    $dialog.StartPosition = 'CenterParent'
    $dialog.AutoScaleMode = 'Font'
    $dialog.ClientSize = [Drawing.Size]::new(660, 175)
    $dialog.Padding = [Windows.Forms.Padding]::new(16)
    $fields = New-WinToolsFieldPanel
    $options = @{}
    if ($Item.Kind -eq 'FolderCompare') {
      $options.LeftPath = Add-WinToolsField $fields '比較元' -Folder
      $options.RightPath = Add-WinToolsField $fields '比較先' -Folder
      $hash = [Windows.Forms.CheckBox]::new()
      $hash.Text = 'SHA-256 で内容も比較する'
      $hash.AutoSize = $true
      $fields.Controls.Add($hash, 1, $fields.RowCount++)
      $options.UseHash = $hash
    } elseif ($Item.Kind -eq 'WorkLogs') {
      $caption = [Windows.Forms.Label]::new()
      $caption.Text = 'カテゴリ'
      $caption.AutoSize = $true
      $caption.Margin = [Windows.Forms.Padding]::new(0, 8, 10, 0)
      $category = [Windows.Forms.ComboBox]::new()
      $category.DropDownStyle = 'DropDownList'
      $category.Dock = 'Fill'
      $category.Items.AddRange(@('エラー', '起動・再起動', 'ログオン', 'Windows Update', 'Defender', 'すべて'))
      $category.SelectedIndex = 0
      $fields.Controls.Add($caption, 0, 0)
      $fields.Controls.Add($category, 1, 0)
    } else {
      if ($Item.Kind -eq 'TemporaryCopy') {
        $options.LiteralPath = Add-WinToolsField $fields 'コピー元' -File -Folder
      }
      $options.FolderPath = Add-WinToolsField $fields '一時保存先' (Get-WinToolsCopyFolder) -Folder
    }
    $buttons = [Windows.Forms.FlowLayoutPanel]::new()
    $buttons.Dock = 'Bottom'
    $buttons.AutoSize = $true
    $buttons.FlowDirection = 'RightToLeft'
    $run = New-WinToolsButton '実行'
    $run.DialogResult = 'OK'
    $cancel = New-WinToolsButton 'キャンセル'
    $cancel.DialogResult = 'Cancel'
    $buttons.Controls.AddRange(@($run, $cancel))
    $dialog.Controls.AddRange(@($fields, $buttons))
    $dialog.AcceptButton = $run
    $dialog.CancelButton = $cancel

    if ($Owner.Tag -is [hashtable] -and (Get-Command Set-WinToolsControlTheme -ErrorAction SilentlyContinue)) { Set-WinToolsControlTheme $dialog $Owner.Tag }
    while ($dialog.ShowDialog($Owner) -eq 'OK') {
      $values = @{}
      foreach ($key in $options.Keys) {
        $control = $options[$key]
        $values[$key] = if ($control -is [Windows.Forms.CheckBox]) { $control.Checked } else { $control.Text.Trim().Trim('"') }
      }
      if ($Item.Kind -eq 'WorkLogs') {
        $values.Category = @('Errors', 'Restart', 'Logon', 'WindowsUpdate', 'Defender', 'All')[$category.SelectedIndex]
      }
      if (@($values.Values | Where-Object { $_ -is [string] -and -not $_ }).Count) {
        [void][Windows.Forms.MessageBox]::Show($dialog, 'パスを入力するか、参照ボタンで選択してください。', $dialog.Text, 'OK', 'Information')
        continue
      }
      if ($Item.Kind -eq 'TemporaryClear') {
        $message = "以下のフォルダにある日時付きの一時保存品を削除します。`n`n$($values.FolderPath)"
        if ([Windows.Forms.MessageBox]::Show($dialog, $message, $dialog.Text, 'YesNo', 'Warning', 'Button2') -ne 'Yes') { continue }
      }
      return $values
    }
  } finally { $dialog.Dispose() }
}

function Show-WinToolsResult {
  param($Owner, [string]$Title, [string]$Text)
  $result = [Windows.Forms.Form]::new()
  try {
    $result.Text = $Title
    $result.Font = $Owner.Font
    $result.StartPosition = 'CenterParent'
    $result.ShowInTaskbar = $false
    $result.Size = [Drawing.Size]::new(860, 470)
    $result.MinimumSize = [Drawing.Size]::new(520, 280)
    $result.Padding = [Windows.Forms.Padding]::new(14)
    $content = [Windows.Forms.TextBox]::new()
    $content.Multiline = $true
    $content.WordWrap = $false
    $content.ReadOnly = $true
    $content.ScrollBars = 'Both'
    $content.Dock = 'Fill'
    $content.BackColor = [Drawing.SystemColors]::Window
    $content.Font = [Drawing.Font]::new('MS Gothic', 10)
    $content.Text = $Text
    $close = New-WinToolsButton '閉じる'
    $close.DialogResult = 'OK'
    $close.Dock = 'Bottom'
    $result.Controls.AddRange(@($content, $close))
    $result.CancelButton = $close
    $result.Add_Shown({ $close.Focus() | Out-Null })
    if ($Owner.Tag -is [hashtable] -and (Get-Command Set-WinToolsControlTheme -ErrorAction SilentlyContinue)) { Set-WinToolsControlTheme $result $Owner.Tag }
    [void]$result.ShowDialog($Owner)
  } finally { $result.Dispose() }
}
