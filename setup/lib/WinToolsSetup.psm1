function Get-WinToolsExcelMenuKey {
  foreach ($extension in '.xlsx', '.xlsm', '.xls', '.xlsb', '.csv') {
    "HKCU:\Software\Classes\SystemFileAssociations\$extension\shell\OpenReadOnly"
  }
}

function Get-WinToolsCopyMenuKey {
  foreach ($type in '*', 'Directory') { "HKCU:\Software\Classes\$type\shell\CopyToSelfFolder" }
}

function Get-WinToolsCopyFolder {
  foreach ($key in Get-WinToolsCopyMenuKey) {
    $command = Get-WinToolsRegisteredCommand -Key $key
    if ($command -match '(?:-FolderPath\s+"|"%1"\s+")([^"]+)"') { return $Matches[1] }
  }
  Join-Path $env:USERPROFILE '一時保存フォルダ'
}

function Get-WinToolsShortcutPath {
  Join-Path ([Environment]::GetFolderPath('Programs')) 'Win Tools.lnk'
}

function Get-WinToolsRegisteredCommand {
  param([string]$Key)
  $commandKey = Get-Item -LiteralPath ($Key + '\command') -ErrorAction SilentlyContinue
  if ($commandKey) { $commandKey.GetValue('') }
}

function Get-WinToolsSetupState {
  param([string]$RepositoryRoot)
  $launcher = Join-Path $RepositoryRoot 'Start-WinTools.js'
  $copyCommands = @(Get-WinToolsCopyMenuKey | ForEach-Object { Get-WinToolsRegisteredCommand -Key $_ } | Where-Object { $_ })
  $excelCommands = @(Get-WinToolsExcelMenuKey | ForEach-Object { Get-WinToolsRegisteredCommand -Key $_ } | Where-Object { $_ })
  $shortcutPath = Get-WinToolsShortcutPath
  $shortcutPresent = Test-Path -LiteralPath $shortcutPath -PathType Leaf
  $hotKey = 'CTRL+ALT+W'
  $shortcutCurrent = $false
  if ($shortcutPresent) {
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $null
    try {
      $shortcut = $shell.CreateShortcut($shortcutPath)
      if ($shortcut.Hotkey) {
        # Windows may return the same modifier keys in a different order.
        $keys = $shortcut.Hotkey.ToUpperInvariant().Split('+')
        $hotKey = (@('CTRL', 'ALT', 'SHIFT') | Where-Object { $_ -in $keys }) -join '+'
        $hotKey += '+' + $keys[-1]
      }
      $shortcutCurrent = $shortcut.TargetPath -like '*\wscript.exe' -and $shortcut.Arguments.EndsWith('"' + $launcher + '"', [StringComparison]::OrdinalIgnoreCase)
    } finally {
      if ($shortcut) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut) }
      [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)
    }
  }
  [pscustomobject]@{
    ShortcutPresent = $shortcutPresent
    ShortcutCurrent = $shortcutCurrent
    HotKey = $hotKey
    CopyPresent = $copyCommands.Count -gt 0
    CopyCurrent = $copyCommands.Count -eq 2 -and @($copyCommands | Where-Object {
      $_.IndexOf('"' + $launcher + '"', [StringComparison]::OrdinalIgnoreCase) -ge 0
    }).Count -eq 2 -and $copyCommands[0] -eq $copyCommands[1]
    CopyFolder = Get-WinToolsCopyFolder
    ExcelPresent = $excelCommands.Count -gt 0
    ExcelCurrent = $excelCommands.Count -eq 5 -and @($excelCommands | Where-Object { $_ -match '^"[^"]+\\excel\.exe" /r "%1"$' }).Count -eq 5
  }
}

Export-ModuleMember -Function Get-WinToolsExcelMenuKey, Get-WinToolsCopyMenuKey, Get-WinToolsCopyFolder, Get-WinToolsShortcutPath, Get-WinToolsSetupState
