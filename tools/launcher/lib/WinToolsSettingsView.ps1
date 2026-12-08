# Loaded in the launcher script scope; settings are applied on the next launch.
$paletteSchema = Get-WinToolsPaletteSchema
$paletteFields = @{}
$palettePanel = [Windows.Forms.TableLayoutPanel]::new()
$palettePanel.Dock = 'Fill'
$palettePanel.AutoScroll = $true
$palettePanel.ColumnCount = 2
[void]$palettePanel.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('Percent', 42))
[void]$palettePanel.ColumnStyles.Add([Windows.Forms.ColumnStyle]::new('Percent', 58))
$settingsPage.Controls.Add($palettePanel)
function Add-PaletteRow {
  param($Label, $Control)
  $row = $palettePanel.RowCount++
  [void]$palettePanel.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize'))
  $labelControl = [Windows.Forms.Label]::new()
  $labelControl.Text = $Label
  $labelControl.AutoSize = $true
  $labelControl.Margin = [Windows.Forms.Padding]::new(3, 8, 3, 4)
  $palettePanel.Controls.Add($labelControl, 0, $row)
  $palettePanel.Controls.Add($Control, 1, $row)
}
foreach ($key in $paletteSchema.Keys) {
  $rule = $paletteSchema[$key]
  if ($rule.ContainsKey('Min')) {
    $field = [Windows.Forms.NumericUpDown]::new()
    $field.Minimum = $rule.Min
    $field.Maximum = $rule.Max
  } elseif ($rule.ContainsKey('Choices')) {
    $field = [Windows.Forms.ComboBox]::new()
    $field.DropDownStyle = 'DropDownList'
    $field.Items.AddRange([object[]]$rule.Choices)
  } elseif ($rule.ContainsKey('Color')) {
    $field = [Windows.Forms.TextBox]::new()
    $field.MaxLength = 7
  } else {
    $field = [Windows.Forms.CheckBox]::new()
    $field.AutoSize = $true
    $field.Text = '有効'
  }
  $field.AccessibleName = $rule.Label
  $paletteFields[$key] = $field
  if ($rule.ContainsKey('Color')) {
    $colorPanel = [Windows.Forms.FlowLayoutPanel]::new()
    $colorPanel.AutoSize = $true
    $colorPanel.WrapContents = $false
    $pick = New-WinToolsButton '色を選択'
    $pick.Tag = $field
    $pick.add_Click({
      param($sender, $eventArgs)
      $dialog = [Windows.Forms.ColorDialog]::new()
      $view.DialogDepth++
      try {
        if ($sender.Tag.Text -match '\A#[0-9A-Fa-f]{6}\z') {
          $dialog.Color = [Drawing.ColorTranslator]::FromHtml($sender.Tag.Text)
        }
        if ($dialog.ShowDialog($form) -eq 'OK') {
          $sender.Tag.Text = '#{0:X2}{1:X2}{2:X2}' -f $dialog.Color.R, $dialog.Color.G, $dialog.Color.B
        }
      } finally { $dialog.Dispose(); $view.DialogDepth-- }
    })
    $colorPanel.Controls.AddRange(@($field, $pick))
    Add-PaletteRow $rule.Label $colorPanel
  } else { Add-PaletteRow $rule.Label $field }
}
function Set-PaletteFields {
  param([hashtable]$Values)
  foreach ($key in $paletteSchema.Keys) {
    $field = $paletteFields[$key]
    $rule = $paletteSchema[$key]
    if ($rule.ContainsKey('Min')) { $field.Value = $Values[$key] }
    elseif ($rule.ContainsKey('Choices')) { $field.SelectedItem = $Values[$key] }
    elseif ($rule.ContainsKey('Color')) { $field.Text = $Values[$key] }
    else { $field.Checked = $Values[$key] }
  }
}
$paletteActions = [Windows.Forms.FlowLayoutPanel]::new()
$paletteActions.AutoSize = $true
$paletteActions.WrapContents = $true
$paletteSave = New-WinToolsButton '保存'
$paletteReset = New-WinToolsButton '既定値に戻す'
$paletteReload = New-WinToolsButton '再読み込み'
$paletteActions.Controls.AddRange(@($paletteSave, $paletteReset, $paletteReload))
Add-PaletteRow '操作' $paletteActions
$paletteMessage = [Windows.Forms.Label]::new()
$paletteMessage.AutoSize = $true
$paletteMessage.MaximumSize = [Drawing.Size]::new(420, 0)
Add-PaletteRow '反映方法' $paletteMessage
$paletteMessage.Text = '保存後、次回起動時に反映します。コンソール設定は起動キーの再登録が必要です。'
$palettePathLabel = [Windows.Forms.Label]::new()
$palettePathLabel.AutoSize = $true
$palettePathLabel.MaximumSize = [Drawing.Size]::new(420, 0)
$palettePathLabel.Text = Get-WinToolsUserPalettePath
Add-PaletteRow '保存先' $palettePathLabel
Set-PaletteFields $paletteSettings
$paletteReset.add_Click({
  Set-PaletteFields (Get-WinToolsPaletteSettings -RepositoryRoot $RepositoryRoot -UserPath '')
  $paletteMessage.Text = '既定値を表示しました。保存すると確定します。'
})
$paletteReload.add_Click({
  Set-PaletteFields (Get-WinToolsPaletteSettings -RepositoryRoot $RepositoryRoot)
  $paletteMessage.Text = '保存済みの設定を読み込みました。'
})
$paletteSave.add_Click({
  try {
    $values = @{}
    foreach ($key in $paletteSchema.Keys) {
      $field = $paletteFields[$key]
      $rule = $paletteSchema[$key]
      $values[$key] = if ($rule.ContainsKey('Min')) { [int]$field.Value }
        elseif ($rule.ContainsKey('Choices')) { [string]$field.SelectedItem }
        elseif ($rule.ContainsKey('Color')) { $field.Text.Trim() }
        else { $field.Checked }
      if (-not (Test-WinToolsPaletteValue $values[$key] $rule)) { throw ($rule.Label + ': 設定値が無効です。') }
    }
    Save-WinToolsPaletteSettings -Settings $values
    $view.SetupStateRead = $false
    $paletteMessage.Text = '保存しました。次回起動時に反映します。コンソール設定の変更後は起動キーを再登録してください。'
  } catch { $paletteMessage.Text = '保存できませんでした: ' + $_.Exception.Message }
})
