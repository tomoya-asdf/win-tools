[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$RepositoryRoot,
  [ValidateSet('tools','files','grep','setup','settings')][string]$InitialTab = 'tools',
  [string]$InitialToolKind, [string]$InitialToolPath)

$ErrorActionPreference = 'Stop'
$startupWatch = [Diagnostics.Stopwatch]::StartNew()
function Write-WinToolsStartupTime {
  param([string]$Stage)
  if ($env:WINTOOLS_STARTUP_TRACE -eq '1') {
    Write-Host ('[WinTools startup] {0}: {1} ms' -f $Stage, $startupWatch.ElapsedMilliseconds)
  }
}
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
$menuModule = Join-Path $PSScriptRoot 'lib\WinToolsMenu.psm1'
Import-Module (Join-Path $RepositoryRoot 'setup\lib\WinToolsSetup.psm1')
. (Join-Path $PSScriptRoot 'lib\WinToolsForms.ps1')
. (Join-Path $PSScriptRoot 'lib\WinToolsPaletteSettings.ps1')
. (Join-Path $PSScriptRoot 'lib\WinToolsToolRegistry.ps1')
$paletteSettings = Get-WinToolsPaletteSettings -RepositoryRoot $RepositoryRoot

$appRoot = Join-Path $RepositoryRoot 'apps'
$view = @{
  Folder = $null; Items = @(); Worker = $null; Pending = $null; Tool = $null
  InitialScan = $null; InitialPending = $null; DialogDepth = 0
}
$categories = @('すべて', 'Windows ツール', '一時保存', 'アプリ', 'Excel マクロ')

Write-WinToolsStartupTime 'Settings and assemblies'
$form = [Windows.Forms.Form]::new()
$form.SuspendLayout()
$form.Text = 'Win Tools'
$form.FormBorderStyle = 'None'
$form.ShowInTaskbar = $paletteSettings.ShowInTaskbar
$form.Font = [Drawing.Font]::new('Yu Gothic UI', $paletteSettings.FontSize)
$form.AutoScaleMode = 'Font'
$form.StartPosition = 'CenterScreen'
$form.TopMost = $paletteSettings.AlwaysOnTop
$workArea = [Windows.Forms.Screen]::FromPoint([Windows.Forms.Cursor]::Position).WorkingArea
$form.ClientSize = [Drawing.Size]::new(
  [Math]::Min($paletteSettings.WindowWidth, $workArea.Width),
  [Math]::Min($paletteSettings.WindowHeight, $workArea.Height))
$form.MinimumSize = [Drawing.Size]::new([Math]::Min(700,$workArea.Width), [Math]::Min(460,$workArea.Height))
if ($paletteSettings.StartLocation -ne 'Center') {
  $point = [Windows.Forms.Cursor]::Position
  if ($paletteSettings.StartLocation -eq 'Last') {
    $point = [Drawing.Point]::new(($workArea.Left + [int](($workArea.Width - $form.Width)/2)), ($workArea.Top + [int](($workArea.Height - $form.Height)/2)))
    try {
      $saved = Get-Content -LiteralPath (Get-WinToolsWindowStatePath) -Raw -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop
      if ($null -ne $saved.X -and $null -ne $saved.Y) { $point = [Drawing.Point]::new([int]$saved.X, [int]$saved.Y) }
    } catch {}
  }
  $area = [Windows.Forms.Screen]::FromPoint($point).WorkingArea
  $form.StartPosition = 'Manual'
  $form.Location = [Drawing.Point]::new([Math]::Max($area.Left, [Math]::Min($point.X, $area.Right - $form.Width)), [Math]::Max($area.Top, [Math]::Min($point.Y, $area.Bottom - $form.Height)))
}
$form.Padding = [Windows.Forms.Padding]::new(16)
function Get-WinToolsContrastingText {
  param([Drawing.Color]$Color)
  $channels = foreach ($component in @($Color.R, $Color.G, $Color.B)) {
    $v = $component / 255.0
    if ($v -le 0.04045) { $v / 12.92 } else { [Math]::Pow(($v + 0.055) / 1.055, 2.4) }
  }
  $luminance = 0.2126 * $channels[0] + 0.7152 * $channels[1] + 0.0722 * $channels[2]
  if ($luminance -gt 0.179) { [Drawing.Color]::Black } else { [Drawing.Color]::White }
}
$theme = Get-WinToolsTheme $paletteSettings.Theme
$background = [Drawing.ColorTranslator]::FromHtml($theme.Background)
$accent = [Drawing.ColorTranslator]::FromHtml($theme.Accent)
$form.BackColor = $background
$form.ForeColor = [Drawing.ColorTranslator]::FromHtml($theme.Foreground)
$form.Icon = [Drawing.SystemIcons]::Application
$form.Opacity = $paletteSettings.OpacityPercent / 100.0

function Set-WinToolsPaletteRegion {
  $size = $form.ClientSize
  $d = [int][Math]::Min(2 * $paletteSettings.CornerRadius, [Math]::Min($size.Width, $size.Height))
  if ($d -le 0) { return }
  $path = [Drawing.Drawing2D.GraphicsPath]::new()
  try {
    $right = $size.Width - $d
    $bottom = $size.Height - $d
    $path.AddArc(0, 0, $d, $d, 180, 90)
    $path.AddArc($right, 0, $d, $d, 270, 90)
    $path.AddArc($right, $bottom, $d, $d, 0, 90)
    $path.AddArc(0, $bottom, $d, $d, 90, 90)
    $path.CloseFigure()
    $form.Region = [Drawing.Region]::new($path)
  } finally { $path.Dispose() }
}
if ($paletteSettings.CornerRadius -gt 0) {
  $form.add_SizeChanged({ Set-WinToolsPaletteRegion })
  Set-WinToolsPaletteRegion
}

$tabs = [Windows.Forms.TabControl]::new()
$tabs.Dock = 'Fill'
$tabs.SuspendLayout()
$launchPage = [Windows.Forms.TabPage]::new('ツール検索')
$fileSearchPage = [Windows.Forms.TabPage]::new('ファイル検索')
$grepSearchPage = [Windows.Forms.TabPage]::new('Grep検索')
$setupPage = [Windows.Forms.TabPage]::new('セットアップ')
$settingsPage = [Windows.Forms.TabPage]::new('設定')
$tabs.TabPages.AddRange(@($launchPage, $fileSearchPage, $grepSearchPage, $setupPage, $settingsPage))
foreach ($page in $launchPage, $fileSearchPage, $grepSearchPage, $setupPage, $settingsPage) {
  $page.SuspendLayout()
  $page.BackColor = $background
  $page.ForeColor = $form.ForeColor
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
$hint = [Windows.Forms.Label]::new()
$hint.AutoSize = $true
$hint.Margin = [Windows.Forms.Padding]::new(0, 9, 8, 0)
$hint.Text = 'Enter で開く  /  Esc で閉じる'
$windowFooter.Controls.Add($hint)
$form.Controls.AddRange(@($tabs, $windowFooter))
$form.CancelButton = $close
$form.KeyPreview = $true
$form.add_KeyDown({ param($sender,$e)
  if ($e.Control -and $e.KeyCode -eq 'F') {
    if ($tabs.SelectedTab -eq $fileSearchPage) { [void]$searchViews.files.Input.Focus() }
    elseif ($tabs.SelectedTab -eq $grepSearchPage) { [void]$searchViews.grep.Input.Focus() }
    else { $tabs.SelectedTab = $launchPage; [void]$search.Focus() }; $e.SuppressKeyPress = $true
  }
})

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
$search.AccessibleName = '名前・パス・カテゴリ・キーワードで検索'
$search.add_KeyDown({ param($sender,$e)
  if ($e.KeyCode -in @('Down','Up') -and $list.Items.Count) {
    $index = if ($list.SelectedIndices.Count) { $list.SelectedIndices[0] } else { 0 }
    $index = [Math]::Max(0,[Math]::Min($list.Items.Count-1,$index + $(if ($e.KeyCode -eq 'Down') { 1 } else { -1 })))
    $list.Items[$index].Selected = $true; $list.Items[$index].EnsureVisible(); $e.SuppressKeyPress = $true
  }
})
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
$open.UseVisualStyleBackColor = $false
$open.BackColor = $accent
$open.ForeColor = Get-WinToolsContrastingText $accent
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
    'CustomTool' { $categories[3] }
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
      if (-not (Test-WinToolsSearchMatch -Item $tool -Category $category -Query $query)) { continue }
      $name = $tool.Name -replace '^(Excel|アプリ): ', ''
      $row = $list.Items.Add($name)
      $row.SubItems.Add($category) | Out-Null
      $row.Tag = $tool
      if ($tool.Path -eq $selected) { $row.Selected = $true }
    }
    if ($list.Items.Count -and -not $list.SelectedItems.Count) { $list.Items[0].Selected = $true }
  } finally { $list.EndUpdate() }
  $open.Enabled = $list.SelectedItems.Count -eq 1
  if ($view.InitialScan) { return }
  $status.Text = if ($list.Items.Count) { "$($list.Items.Count) 件" } else { '表示できる項目がありません。' }
}

function Read-ToolList {
  if ($view.InitialScan) { return }
  try { Import-Module -Name $menuModule -ErrorAction Stop }
  catch { $status.Text = $_.Exception.Message; return }
  $warnings = @()
  try {
    if ($view.Folder) {
      $view.Items = @(Get-WinToolsAppMenuItem -Directory $view.Folder -Root $appRoot)
    } else {
      $view.Items = @(Get-WinToolsMenuItem -RepositoryRoot $RepositoryRoot -IncludeGuiTools -IncludeUserTools -WarningVariable warnings -WarningAction SilentlyContinue)
    }
  } catch {
    $view.Folder = $null
    $view.Items = @(Get-WinToolsMenuItem -RepositoryRoot $RepositoryRoot -IncludeGuiTools -IncludeUserTools -WarningAction SilentlyContinue)
    $warnings += $_.Exception.Message
  }
  $back.Visible = [bool]$view.Folder
  $locationBar.Visible = [bool]$view.Folder
  $filters.Enabled = -not $view.Folder
  $location.Text = if ($view.Folder) { 'アプリ  /  ' + $view.Folder.Substring($appRoot.Length + 1).Replace('\', '  /  ') } else { '' }
  Update-ToolList
  if ($warnings.Count) { $status.Text = $warnings -join ' / ' }
}

# Enumerate the initial list off the UI thread after the window is shown.
$scanTimer = [Windows.Forms.Timer]::new()
$scanTimer.Interval = 60
$scanTimer.add_Tick({
  if (-not $view.InitialPending.IsCompleted) { return }
  $scanTimer.Stop()
  $notes = @()
  try {
    $view.Items = @($view.InitialScan.EndInvoke($view.InitialPending))
    $notes = @($view.InitialScan.Streams.Warning | ForEach-Object Message)
  } catch { $notes = @('読み込みに失敗しました: ' + $_.Exception.GetBaseException().Message) }
  finally {
    $view.InitialScan.Dispose()
    $view.InitialScan = $null
    $view.InitialPending = $null
    $refresh.Enabled = $true
  }
  Update-ToolList
  if ($InitialToolKind) {
    $target = $view.Items | Where-Object { $_.Kind -eq $InitialToolKind -and $_.Path -eq $InitialToolPath } | Select-Object -First 1
    if (-not $target -and $InitialToolKind -eq 'UserApp') {
      try { $view.Folder = Split-Path -Parent $InitialToolPath; Read-ToolList } catch {}
    }
    foreach ($row in $list.Items) {
      if ($row.Tag.Kind -eq $InitialToolKind -and $row.Tag.Path -eq $InitialToolPath) {
        $row.Selected = $true; $row.EnsureVisible(); Open-SelectedTool; break
      }
    }
  }
  Write-WinToolsStartupTime 'Tool list ready'
  if ($notes.Count) { $status.Text = $notes -join ' / ' }
})

function Start-InitialToolScan {
  $refresh.Enabled = $false
  try {
    $view.InitialScan = [PowerShell]::Create()
    $null = $view.InitialScan.AddScript({
      param($ModulePath, $Root, $Apps)
      $ErrorActionPreference = 'Stop'
      Set-Location -LiteralPath $Root
      try { [void][IO.Directory]::CreateDirectory($Apps) }
      catch { Write-Warning $_.Exception.Message }
      Import-Module -Name $ModulePath
      Get-WinToolsMenuItem -RepositoryRoot $Root -IncludeGuiTools -IncludeUserTools
    }).AddArgument($menuModule).AddArgument($RepositoryRoot).AddArgument($appRoot)
    $view.InitialPending = $view.InitialScan.BeginInvoke()
    $scanTimer.Start()
  } catch {
    if ($view.InitialScan) { $view.InitialScan.Dispose(); $view.InitialScan = $null }
    $view.InitialPending = $null
    $refresh.Enabled = $true
    $status.Text = '読み込みに失敗しました: ' + $_.Exception.GetBaseException().Message
  }
}

function Show-PaletteResult {
  param([string]$Title, [string]$Text)
  $view.DialogDepth++
  try { Show-WinToolsResult $form $Title $Text }
  finally { $view.DialogDepth-- }
}

function Open-SelectedTool {
  if (-not $list.SelectedItems.Count -or $view.Worker) { return }
  $tool = $list.SelectedItems[0].Tag
  if ($tool.Kind -in @('ClipboardHistory','FileMonitor','ExecutionHistory')) {
    $view.DialogDepth++
    $started = [DateTimeOffset]::Now; $watch = [Diagnostics.Stopwatch]::StartNew(); $failure = $null
    try { Show-WinToolsExtraTool -Kind $tool.Kind -Owner $form -Theme $theme }
    catch { $failure = $_.Exception.Message; [void][Windows.Forms.MessageBox]::Show($form, $failure, $tool.Name, 'OK', 'Error') }
    finally {
      $view.DialogDepth--; $watch.Stop()
      if ($tool.Kind -ne 'ExecutionHistory') {
        try {
          Import-Module (Join-Path $PSScriptRoot 'lib\WinToolsHistory.psm1')
          Write-WinToolsHistory -Record ([pscustomobject]@{ SchemaVersion=1; Id=[guid]::NewGuid().ToString('N'); StartTime=$started.ToString('o'); EndTime=[DateTimeOffset]::Now.ToString('o'); Name=$tool.Name; Kind=$tool.Kind; ToolPath=$tool.Path; Status=$(if ($failure) { 'Failed' } else { 'Succeeded' }); DurationMs=$watch.ElapsedMilliseconds; Error=$failure })
        } catch { $status.Text = '実行履歴を保存できません: ' + $_.Exception.Message }
      }
    }
    return
  }
  if ($tool.Kind -eq 'AppFolder') {
    $view.Folder = $tool.Path
    $search.Clear()
    Read-ToolList
    return
  }
  $view.DialogDepth++
  try {
    $options = Get-WinToolsToolOptions -Item $tool -Owner $form
    if ($null -eq $options) { return }
    $view.Worker = [PowerShell]::Create()
    $null = $view.Worker.AddScript({
      param($ModulePath, $Tool, $Options, $WorkingDirectory)
      $ErrorActionPreference = 'Stop'
      Set-Location -LiteralPath $WorkingDirectory
      Import-Module $ModulePath
      Invoke-WinToolsMenuItem -Item $Tool -Options $Options
    }).AddArgument($menuModule).AddArgument($tool).AddArgument($options).AddArgument((Get-Location).Path)
    $view.Tool = $tool
    $view.Pending = $view.Worker.BeginInvoke()
    $tabs.Enabled = $false
    $close.Enabled = $false
    $status.Text = "$($tool.Name) を実行中…"
    $timer.Start()
  } catch {
    if ($view.Worker) { $view.Worker.Dispose(); $view.Worker = $null }
    [void][Windows.Forms.MessageBox]::Show($form, $_.Exception.Message, $tool.Name, 'OK', 'Error')
  } finally { $view.DialogDepth-- }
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
    Show-PaletteResult $status.Text ($errors -join [Environment]::NewLine)
    return
  }
  $status.Text = "$($tool.Name) が完了しました。"
  if ($tool.Kind -in 'ExcelMacro', 'UserApp', 'CustomTool', 'TemporaryWatch') { $status.Text = "$($tool.Name) を起動しました。" }
  $details = ($warnings + $result) -join [Environment]::NewLine
  if ($details.Trim()) { Show-PaletteResult $tool.Name $details.TrimEnd() }
  elseif (-not $form.ContainsFocus) { $dismissTimer.Start() }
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
$dismissTimer = [Windows.Forms.Timer]::new()
$dismissTimer.Interval = 80
$dismissTimer.add_Tick({
  $dismissTimer.Stop()
  if ($paletteSettings.CloseOnDeactivate -and $tabs.SelectedTab -notin @($settingsPage, $fileSearchPage, $grepSearchPage) -and
      $form.Visible -and -not $form.ContainsFocus -and
      [Windows.Forms.Form]::ActiveForm -ne $form -and
      -not $filters.DroppedDown -and -not $view.DialogDepth -and -not $view.Worker) {
    $form.Close()
  }
})
$form.add_Deactivate({
  if (-not $view.DialogDepth -and -not $view.Worker) { $dismissTimer.Start() }
})
$form.add_Activated({ $dismissTimer.Stop() })
$filters.add_DropDownClosed({
  if (-not $form.ContainsFocus) { $dismissTimer.Start() }
})
$form.add_FormClosing({
  param($sender, $eventArgs)
  if ($view.Worker) { $eventArgs.Cancel = $true; return }
  try {
    $path = Get-WinToolsWindowStatePath
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $path))
    [IO.File]::WriteAllText($path, (@{ X = $form.Left; Y = $form.Top } | ConvertTo-Json -Compress))
  } catch {}
})

Write-WinToolsStartupTime 'Tool tab constructed'
. (Join-Path $PSScriptRoot 'lib\WinToolsSetupView.ps1')
. (Join-Path $PSScriptRoot 'lib\WinToolsSettingsView.ps1')
. (Join-Path $PSScriptRoot 'lib\WinToolsExtraViews.ps1')
. (Join-Path $RepositoryRoot 'tools\search\SearchView.ps1')
Write-WinToolsStartupTime 'Other views loaded'
$form.Tag = $theme
Set-WinToolsControlTheme -Control $form -Theme $theme
$open.BackColor = $accent
$open.ForeColor = Get-WinToolsContrastingText $accent
if ($paletteSettings.DragToMove) {
  $drag = @{ Control = $null; Mouse = $null; Window = $null }
  # Bind only passive surfaces. Leave text boxes, buttons, tabs and the list alone.
  foreach ($surface in @($form, $launchPage, $fileSearchPage, $grepSearchPage, $setupPage, $settingsPage, $layout, $toolbar, $locationBar, $location, $footer, $status, $windowFooter, $hint)) {
    $surface.add_MouseDown({
      param($sender, $eventArgs)
      if ($eventArgs.Button -ne [Windows.Forms.MouseButtons]::Left) { return }
      $drag.Mouse = [Windows.Forms.Cursor]::Position
      $drag.Window = $form.Location
      $drag.Control = $sender
      $sender.Capture = $true
    })
    $surface.add_MouseMove({
      param($sender, $eventArgs)
      if ($drag.Control -ne $sender -or -not $sender.Capture -or
          $eventArgs.Button -ne [Windows.Forms.MouseButtons]::Left) { return }
      $point = [Windows.Forms.Cursor]::Position
      $form.Location = [Drawing.Point]::new(
        ($drag.Window.X + $point.X - $drag.Mouse.X),
        ($drag.Window.Y + $point.Y - $drag.Mouse.Y))
    })
    $surface.add_MouseUp({
      param($sender, $eventArgs)
      if ($drag.Control -eq $sender -and $eventArgs.Button -eq [Windows.Forms.MouseButtons]::Left) {
        $drag.Control = $null
        $sender.Capture = $false
      }
    })
    $surface.add_MouseCaptureChanged({
      param($sender, $eventArgs)
      if ($drag.Control -eq $sender -and -not $sender.Capture) { $drag.Control = $null }
    })
  }
}
foreach ($page in $tabs.TabPages) { $page.ResumeLayout($false) }
$tabs.ResumeLayout($false)
$form.ResumeLayout($true)
Write-WinToolsStartupTime 'Layout completed'
try {
  $status.Text = 'ツール一覧を読み込み中…'
  $form.add_Shown({
    switch ($InitialTab) {
      'files' { $tabs.SelectedTab = $fileSearchPage }
      'grep' { $tabs.SelectedTab = $grepSearchPage }
      'setup' { $tabs.SelectedTab = $setupPage }
      'settings' { $tabs.SelectedTab = $settingsPage }
      default { $search.Focus() | Out-Null }
    }
    Write-WinToolsStartupTime 'Window shown'
    Start-InitialToolScan
  })
  [void]$form.ShowDialog()
} finally {
  $dismissTimer.Dispose()
  $scanTimer.Dispose()
  $timer.Dispose()
  $form.Dispose()
  if ($view.InitialScan) { $view.InitialScan.Dispose() }
  if ($view.Worker) { $view.Worker.Dispose() }
}
