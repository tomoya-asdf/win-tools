$setupDirectory = Join-Path $RepositoryRoot 'setup'
$settings = [Windows.Forms.TableLayoutPanel]::new()
$settings.Dock = 'Fill'
$settings.AutoScroll = $true
$settings.ColumnCount = 1
$setupPage.Controls.Add($settings)

function Add-SetupSection {
  param([string]$Title, [string]$Description, [string]$Kind)
  $group = [Windows.Forms.GroupBox]::new()
  $group.Text = $Title
  $group.Dock = 'Top'
  $group.AutoSize = $true
  $group.AutoSizeMode = 'GrowAndShrink'
  $group.Padding = [Windows.Forms.Padding]::new(12, 8, 12, 10)
  $group.Margin = [Windows.Forms.Padding]::new(0, 0, 0, 10)
  $settings.Controls.Add($group, 0, $settings.RowCount++)
  $panel = New-WinToolsFieldPanel
  $group.Controls.Add($panel)

  $intro = [Windows.Forms.Label]::new()
  $intro.AutoSize = $true
  $intro.Text = $Description
  $intro.Margin = [Windows.Forms.Padding]::new(0, 0, 0, 4)
  $panel.Controls.Add($intro, 0, $panel.RowCount++)
  $panel.SetColumnSpan($intro, 3)

  $field = switch ($Kind) {
    'Shortcut' { Add-WinToolsField $panel '起動キー' }
    'Copy' { Add-WinToolsField $panel '保存先' -Folder }
  }
  $sectionStatus = [Windows.Forms.Label]::new()
  $sectionStatus.AutoSize = $true
  $sectionStatus.Margin = [Windows.Forms.Padding]::new(0, 10, 12, 0)
  $actions = [Windows.Forms.FlowLayoutPanel]::new()
  $actions.AutoSize = $true
  $actions.WrapContents = $false
  $register = New-WinToolsButton '登録・更新'
  $remove = New-WinToolsButton '解除'
  $actions.Controls.AddRange(@($register, $remove))
  $row = $panel.RowCount++
  $panel.Controls.Add($sectionStatus, 0, $row)
  $panel.Controls.Add($actions, 1, $row)
  $panel.SetColumnSpan($actions, 2)

  $register.Tag = @{ Kind = $Kind; Field = $field; Title = $Title; Remove = $false }
  $remove.Tag = @{ Kind = $Kind; Title = $Title; Remove = $true }
  $register.add_Click({ param($sender, $eventArgs) Invoke-SetupChange $sender.Tag })
  $remove.add_Click({ param($sender, $eventArgs) Invoke-SetupChange $sender.Tag })
  return @{ Status = $sectionStatus; Field = $field; Remove = $remove; Register = $register }
}

$sections = @{
  Shortcut = Add-SetupSection 'スタートメニューと起動キー' '例  Ctrl+Alt+W、Ctrl+Shift+W、Alt+Shift+W' 'Shortcut'
  Copy = Add-SetupSection '右クリックで一時保存' '選んだファイル・フォルダを指定先へコピーして開きます。' 'Copy'
  Excel = Add-SetupSection '右クリックで Excel を読み取り専用で開く' '対象  .xlsx、.xlsm、.xls、.xlsb、.csv' 'Excel'
}

$setupStatus = [Windows.Forms.Label]::new()
$setupStatus.AutoSize = $true
$setupStatus.Margin = [Windows.Forms.Padding]::new(0, 4, 0, 0)
$settings.Controls.Add($setupStatus, 0, $settings.RowCount++)

. (Join-Path $setupDirectory 'lib\WinToolsLaunchCommand.ps1')
function Test-WinToolsCurrentShortcut {
  $path = Join-Path ([Environment]::GetFolderPath('Programs')) 'Win Tools.lnk'
  if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return $false }
  $shell = $null
  $shortcut = $null
  try {
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($path)
    $expected = Get-WinToolsShortcutArguments -LauncherPath (Join-Path $RepositoryRoot 'Start-WinTools.ps1')
    return ($shortcut.TargetPath -eq (Get-WinToolsPowerShellPath) -and
      $shortcut.Arguments -ceq $expected -and $shortcut.WorkingDirectory -eq $RepositoryRoot)
  } finally {
    foreach ($item in @($shortcut, $shell)) {
      if ($item -and [Runtime.InteropServices.Marshal]::IsComObject($item)) {
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($item)
      }
    }
  }
}
function Test-WinToolsCurrentCopyMenu {
  param([string]$FolderPath)
  $copyScript = Join-Path $RepositoryRoot 'tools\temporary-save\Copy-TemporaryItem.ps1'
  $expected = Get-WinToolsCopyCommand -ScriptPath $copyScript -FolderPath $FolderPath
  foreach ($key in Get-WinToolsCopyMenuKey) {
    $entry = Get-Item -LiteralPath ($key + '\command') -ErrorAction SilentlyContinue
    if (-not $entry -or $entry.GetValue('') -cne $expected) { return $false }
  }
  return $true
}
function Read-SetupState {
  param([string]$ChangedKind)
  try {
    $state = Get-WinToolsSetupState -RepositoryRoot $RepositoryRoot
    foreach ($kind in $sections.Keys) {
      $section = $sections[$kind]
      $present = $state.($kind + 'Present')
      $current = switch ($kind) {
        'Shortcut' { if ($present) { Test-WinToolsCurrentShortcut } else { $false } }
        'Copy' { if ($present) { Test-WinToolsCurrentCopyMenu -FolderPath $state.CopyFolder } else { $false } }
        default { $state.($kind + 'Current') }
      }
      $section.Status.Text = if ($current) { '登録済み' } elseif ($present) { '要更新' } else { '未登録' }
      $section.Remove.Enabled = $present
      $section.Register.Enabled = $true
    }
    if (-not $ChangedKind -or $ChangedKind -eq 'Shortcut') { $sections.Shortcut.Field.Text = $state.HotKey }
    if (-not $ChangedKind -or $ChangedKind -eq 'Copy') { $sections.Copy.Field.Text = $state.CopyFolder }
  } catch { $setupStatus.Text = $_.Exception.Message }
}

function Invoke-SetupChange {
  param([hashtable]$Action)
  $view.DialogDepth++
  try {
    if ($Action.Remove) {
      switch ($Action.Kind) {
        'Shortcut' { & (Join-Path $setupDirectory 'Register-WinToolsShortcut.ps1') -Unregister }
        'Copy' { & (Join-Path $setupDirectory 'Unregister-TemporarySaveMenu.ps1') }
        'Excel' { & (Join-Path $setupDirectory 'Unregister-ExcelReadOnlyMenu.ps1') }
      }
      $setupStatus.Text = $Action.Title + ' の登録を解除しました。'
    } else {
      switch ($Action.Kind) {
        'Shortcut' {
          $hotKey = ($Action.Field.Text -replace '\s', '').ToUpperInvariant()
          if ($hotKey -notmatch '^(CTRL\+ALT|CTRL\+SHIFT|ALT\+SHIFT)\+[A-Z0-9]$') {
            throw '起動キーを Ctrl+Alt+W のように入力してください。末尾には英字または数字を指定できます。'
          }
          $null = & (Join-Path $setupDirectory 'Register-WinToolsShortcut.ps1') -HotKey $hotKey
        }
        'Copy' {
          $folder = $Action.Field.Text.Trim().Trim('"')
          if (-not $folder) { throw '一時保存先のフォルダを指定してください。' }
          & (Join-Path $setupDirectory 'Register-TemporarySaveMenu.ps1') -FolderPath $folder
        }
        'Excel' { & (Join-Path $setupDirectory 'Register-WinToolsMenus.ps1') -RegisterExcelReadOnly }
      }
      $setupStatus.Text = $Action.Title + ' を登録しました。'
    }
    Read-SetupState -ChangedKind $Action.Kind
  } catch {
    Read-SetupState -ChangedKind 'Error'
    $setupStatus.Text = $_.Exception.Message
    [void][Windows.Forms.MessageBox]::Show($form, $_.Exception.Message, $Action.Title, 'OK', 'Error')
  } finally { $view.DialogDepth-- }
}

$view.SetupStateRead = $false
$tabs.add_SelectedIndexChanged({
  $form.AcceptButton = if ($tabs.SelectedTab -eq $launchPage) { $open } else { $null }
  if ($tabs.SelectedTab -eq $setupPage -and -not $view.SetupStateRead) {
    $view.SetupStateRead = $true
    Read-SetupState
  }
})
