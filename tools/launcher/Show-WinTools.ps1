[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$RepositoryRoot)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
Import-Module (Join-Path $PSScriptRoot 'lib\WinToolsMenu.psm1')
Import-Module (Join-Path $RepositoryRoot 'setup\lib\WinToolsSetup.psm1')
. (Join-Path $PSScriptRoot 'lib\WinToolsForms.ps1')

$appRoot = Join-Path $RepositoryRoot 'apps'
$startupMessage = $null
try { [void][IO.Directory]::CreateDirectory($appRoot) }
catch { $startupMessage = $_.Exception.Message }
$view = @{ Folder = $null; Items = @(); Worker = $null; Pending = $null; Tool = $null }
$categories = @('すべて', 'Windows ツール', '一時保存', 'アプリ', 'Excel マクロ')

$form = [Windows.Forms.Form]::new()
$form.Text = 'Win Tools'
$form.Font = [Drawing.Font]::new('Yu Gothic UI', 10)
$form.AutoScaleMode = 'Font'
$form.StartPosition = 'CenterScreen'
$form.ClientSize = [Drawing.Size]::new(860, 560)
$form.MinimumSize = [Drawing.Size]::new(700, 460)
$form.Padding = [Windows.Forms.Padding]::new(16)
$form.BackColor = [Drawing.Color]::FromArgb(245, 247, 250)
$form.Icon = [Drawing.SystemIcons]::Application

$tabs = [Windows.Forms.TabControl]::new()
$tabs.Dock = 'Fill'
$launchPage = [Windows.Forms.TabPage]::new('ツールを開く')
$setupPage = [Windows.Forms.TabPage]::new('セットアップ')
$tabs.TabPages.AddRange(@($launchPage, $setupPage))
foreach ($page in $launchPage, $setupPage) {
  $page.BackColor = [Drawing.SystemColors]::Window
  $page.Padding = [Windows.Forms.Padding]::new(16)
}
$windowFooter = [Windows.Forms.FlowLayoutPanel]::new()
$windowFooter.Dock = 'Bottom'
$windowFooter.AutoSize = $true
$windowFooter.FlowDirection = 'RightToLeft'
$windowFooter.Padding = [Windows.Forms.Padding]::new(0, 6, 0, 0)
$close = New-WinToolsButton '閉じる'
$close.add_Click({ $form.Close() })
$windowFooter.Controls.Add($close)
$form.Controls.AddRange(@($tabs, $windowFooter))
$form.CancelButton = $close

$layout = [Windows.Forms.TableLayoutPanel]::new()
$layout.Dock = 'Fill'
$layout.ColumnCount = 1
$layout.RowCount = 4
$layout.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize')) | Out-Null
$layout.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize')) | Out-Null
$layout.RowStyles.Add([Windows.Forms.RowStyle]::new('Percent', 100)) | Out-Null
$layout.RowStyles.Add([Windows.Forms.RowStyle]::new('AutoSize')) | Out-Null
$launchPage.Controls.Add($layout)

$toolbar = New-WinToolsFieldPanel
$search = Add-WinToolsField $toolbar '検索'
$search.AccessibleName = 'ツール名で検索'
$filters = [Windows.Forms.ComboBox]::new()
$filters.DropDownStyle = 'DropDownList'
$filters.Width = 154
$filters.AccessibleName = 'カテゴリ'
$filters.Items.AddRange($categories)
$filters.SelectedIndex = 0
$toolbar.Controls.Add($filters, 2, 0)
$layout.Controls.Add($toolbar, 0, 0)

$locationBar = [Windows.Forms.FlowLayoutPanel]::new()
$locationBar.AutoSize = $true
$locationBar.WrapContents = $false
$locationBar.Visible = $false
$back = New-WinToolsButton '上の階層へ'
$back.Visible = $false
$location = [Windows.Forms.Label]::new()
$location.AutoSize = $true
$location.Margin = [Windows.Forms.Padding]::new(0, 9, 0, 4)
$locationBar.Controls.AddRange(@($back, $location))
$layout.Controls.Add($locationBar, 0, 1)

$list = [Windows.Forms.ListView]::new()
$list.Dock = 'Fill'
$list.View = 'Details'
$list.HeaderStyle = 'Nonclickable'
$list.FullRowSelect = $true
$list.MultiSelect = $false
$list.HideSelection = $false
$list.AccessibleName = 'ツール一覧'
$list.Columns.Add('名前', 530) | Out-Null
$list.Columns.Add('カテゴリ', 135) | Out-Null
$layout.Controls.Add($list, 0, 2)

$footer = New-WinToolsFieldPanel
$footer.Dock = 'Fill'
$refresh = New-WinToolsButton '更新'
$status = [Windows.Forms.Label]::new()
$status.AutoEllipsis = $true
$status.Dock = 'Fill'
$status.TextAlign = 'MiddleLeft'
$open = New-WinToolsButton '開く'
$open.Enabled = $false
$open.BackColor = [Drawing.Color]::FromArgb(28, 83, 151)
$open.ForeColor = [Drawing.Color]::White
$open.FlatStyle = 'Flat'
$footer.Controls.Add($refresh, 0, 0)
$footer.Controls.Add($status, 1, 0)
$footer.Controls.Add($open, 2, 0)
$layout.Controls.Add($footer, 0, 3)
$form.AcceptButton = $open

function Get-ToolCategory {
  param([string]$Kind)
  switch -Wildcard ($Kind) {
    'AppFolder' { $categories[3] }
    'UserApp' { $categories[3] }
    'ExcelMacro' { $categories[4] }
    'Temporary*' { $categories[2] }
    default { $categories[1] }
  }
}

function Update-ToolList {
  $query = $search.Text.Trim()
  $selected = if ($list.SelectedItems.Count) { $list.SelectedItems[0].Tag.Path }
  $list.BeginUpdate()
  try {
    $list.Items.Clear()
    foreach ($tool in $view.Items) {
      $category = Get-ToolCategory $tool.Kind
      if (-not $view.Folder -and $filters.SelectedIndex -gt 0 -and $category -ne $filters.SelectedItem) { continue }
      if ($query -and $tool.Name.IndexOf($query, [StringComparison]::OrdinalIgnoreCase) -lt 0) { continue }
      $name = $tool.Name -replace '^(Excel|アプリ): ', ''
      $row = $list.Items.Add($name)
      $row.SubItems.Add($category) | Out-Null
      $row.Tag = $tool
      if ($tool.Path -eq $selected) { $row.Selected = $true }
    }
    if ($list.Items.Count -and -not $list.SelectedItems.Count) { $list.Items[0].Selected = $true }
  } finally { $list.EndUpdate() }
  $open.Enabled = $list.SelectedItems.Count -eq 1
  $status.Text = if ($list.Items.Count) { "$($list.Items.Count) 件" } else { '表示できる項目がありません。' }
}

function Read-ToolList {
  $warnings = @()
  try {
    if ($view.Folder) {
      $view.Items = @(Get-WinToolsAppMenuItem -Directory $view.Folder -Root $appRoot)
    } else {
      $view.Items = @(Get-WinToolsMenuItem -RepositoryRoot $RepositoryRoot -WarningVariable warnings -WarningAction SilentlyContinue)
    }
  } catch {
    $view.Folder = $null
    $view.Items = @(Get-WinToolsMenuItem -RepositoryRoot $RepositoryRoot -WarningAction SilentlyContinue)
    $warnings += $_.Exception.Message
  }
  $back.Visible = [bool]$view.Folder
  $locationBar.Visible = [bool]$view.Folder
  $filters.Enabled = -not $view.Folder
  $location.Text = if ($view.Folder) { 'アプリ  /  ' + $view.Folder.Substring($appRoot.Length + 1).Replace('\', '  /  ') } else { '' }
  Update-ToolList
  if ($warnings.Count) { $status.Text = $warnings -join ' / ' }
}

function Open-SelectedTool {
  if (-not $list.SelectedItems.Count -or $view.Worker) { return }
  $tool = $list.SelectedItems[0].Tag
  if ($tool.Kind -eq 'AppFolder') {
    $view.Folder = $tool.Path
    $search.Clear()
    Read-ToolList
    return
  }
  try {
    $options = Get-WinToolsToolOptions -Item $tool -Owner $form
    if ($null -eq $options) { return }
    $view.Worker = [PowerShell]::Create()
    $module = Join-Path $PSScriptRoot 'lib\WinToolsMenu.psm1'
    $null = $view.Worker.AddScript({
      param($ModulePath, $Tool, $Options, $WorkingDirectory)
      $ErrorActionPreference = 'Stop'
      Set-Location -LiteralPath $WorkingDirectory
      Import-Module $ModulePath
      Invoke-WinToolsMenuItem -Item $Tool -Options $Options
    }).AddArgument($module).AddArgument($tool).AddArgument($options).AddArgument((Get-Location).Path)
    $view.Tool = $tool
    $view.Pending = $view.Worker.BeginInvoke()
    $tabs.Enabled = $false
    $close.Enabled = $false
    $status.Text = "$($tool.Name) を実行中…"
    $timer.Start()
  } catch {
    if ($view.Worker) { $view.Worker.Dispose(); $view.Worker = $null }
    [void][Windows.Forms.MessageBox]::Show($form, $_.Exception.Message, $tool.Name, 'OK', 'Error')
  }
}

$timer = [Windows.Forms.Timer]::new()
$timer.Interval = 150
$timer.add_Tick({
  if (-not $view.Pending.IsCompleted) { return }
  $timer.Stop()
  $tool = $view.Tool
  $result = @()
  $failure = $null
  try { $result = @($view.Worker.EndInvoke($view.Pending)) }
  catch { $failure = $_.Exception.GetBaseException().Message }
  finally {
    $warnings = @($view.Worker.Streams.Warning | ForEach-Object Message)
    $failures = @($view.Worker.Streams.Error | ForEach-Object { $_.Exception.Message })
    $view.Worker.Dispose()
    $view.Worker = $null
    $tabs.Enabled = $true
    $close.Enabled = $true
    $list.Focus() | Out-Null
  }
  if ($failure -or $failures.Count) {
    $status.Text = "$($tool.Name) の実行に失敗しました。"
    $errors = @($failure) + $failures + $warnings | Where-Object { $_ } | Select-Object -Unique
    Show-WinToolsResult $form $status.Text ($errors -join [Environment]::NewLine)
    return
  }
  $status.Text = "$($tool.Name) が完了しました。"
  if ($tool.Kind -in 'ExcelMacro', 'UserApp', 'TemporaryWatch') { $status.Text = "$($tool.Name) を起動しました。" }
  $details = ($warnings + $result) -join [Environment]::NewLine
  if ($details.Trim()) { Show-WinToolsResult $form $tool.Name $details.TrimEnd() }
})

$search.add_TextChanged({ Update-ToolList })
$filters.add_SelectedIndexChanged({ Update-ToolList })
$refresh.add_Click({ Read-ToolList })
$list.add_SelectedIndexChanged({ $open.Enabled = $list.SelectedItems.Count -eq 1 })
$list.add_ItemActivate({ Open-SelectedTool })
$list.add_SizeChanged({ $list.Columns[0].Width = [Math]::Max(120, $list.ClientSize.Width - $list.Columns[1].Width - 20) })
$open.add_Click({ Open-SelectedTool })
$back.add_Click({
  $parent = Split-Path -Parent $view.Folder
  $view.Folder = if ($parent -ne $appRoot) { $parent }
  $search.Clear()
  Read-ToolList
  $list.Focus() | Out-Null
})
$form.add_FormClosing({
  param($sender, $eventArgs)
  if ($view.Worker) { $eventArgs.Cancel = $true }
})

. (Join-Path $PSScriptRoot 'lib\WinToolsSetupView.ps1')
try {
  Read-ToolList
  if ($startupMessage) { $status.Text = $startupMessage }
  $form.add_Shown({ $search.Focus() | Out-Null })
  [void]$form.ShowDialog()
} finally {
  if ($view.Worker) { $view.Worker.Dispose() }
  $timer.Dispose()
  $form.Dispose()
}
