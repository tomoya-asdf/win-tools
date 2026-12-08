$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$shortcutScript = Join-Path $repoRoot 'setup\Register-WinToolsShortcut.ps1'

Describe 'Keyboard shortcut registration' {
  It 'does not create a shortcut during a dry run' {
    $path = Join-Path $TestDrive 'dry-run.lnk'
    & $shortcutScript -ShortcutPath $path -WhatIf
    Test-Path -LiteralPath $path | Should Be $false
  }
  It 'creates a usable shortcut with the hotkey and removes only that file' {
    $path = Join-Path $TestDrive '起動 [1].lnk'
    $neighbor = Join-Path $TestDrive 'keep.txt'
    [IO.File]::WriteAllText($neighbor, 'keep')
    & $shortcutScript -ShortcutPath $path -HotKey 'CTRL+ALT+W' | Out-Null
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $null
    try {
      $shortcut = $shell.CreateShortcut($path)
      $native = Join-Path $repoRoot 'bin\WinTools.Launcher.exe'
      if (Test-Path -LiteralPath $native -PathType Leaf) {
        $shortcut.TargetPath | Should Be $native
        $shortcut.Arguments | Should Be ''
        $shortcut.WindowStyle | Should Be 1
      } else {
        $shortcut.TargetPath | Should Be (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe')
        $launcher = Join-Path $repoRoot 'Start-WinTools.ps1'
        . (Join-Path $repoRoot 'tools\launcher\lib\WinToolsPaletteSettings.ps1')
        $mode = (Get-WinToolsPaletteSettings -RepositoryRoot $repoRoot).ShortcutConsole
        $shortcut.Arguments | Should Be ('-NoProfile -Sta -ExecutionPolicy Bypass -WindowStyle {0} -File "{1}" -ShowErrorDialog' -f $mode, $launcher)
        $shortcut.WindowStyle | Should Be $(if ($mode -eq 'Normal') { 1 } else { 7 })
      }
      $shortcut.WorkingDirectory | Should Be $repoRoot
      (($shortcut.Hotkey.ToUpperInvariant().Split('+') | Sort-Object) -join '+') | Should Be 'ALT+CTRL+W'
    } finally {
      foreach ($item in @($shortcut, $shell)) {
        if ($item -and [Runtime.InteropServices.Marshal]::IsComObject($item)) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($item) }
      }
    }
    & $shortcutScript -ShortcutPath $path -Unregister -WhatIf
    Test-Path -LiteralPath $path | Should Be $true
    & $shortcutScript -ShortcutPath $path -Unregister
    Test-Path -LiteralPath $path | Should Be $false
    Test-Path -LiteralPath $neighbor | Should Be $true
  }
}
