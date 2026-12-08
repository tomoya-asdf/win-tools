function Get-WinToolsPowerShellPath {
  Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
}
function Get-WinToolsShortcutConsoleMode {
  param([string]$LauncherPath)
  $root = Split-Path -Parent $LauncherPath
  . (Join-Path $root 'tools\launcher\lib\WinToolsPaletteSettings.ps1')
  (Get-WinToolsPaletteSettings -RepositoryRoot $root).ShortcutConsole
}
function Get-WinToolsShortcutArguments {
  param([string]$LauncherPath, [string]$ConsoleMode)
  if (-not $ConsoleMode) { $ConsoleMode = Get-WinToolsShortcutConsoleMode -LauncherPath $LauncherPath }
  if ($ConsoleMode -notin @('Normal', 'Minimized', 'Hidden')) { throw 'Invalid shortcut console mode.' }
  '-NoProfile -Sta -ExecutionPolicy Bypass -WindowStyle {1} -File "{0}" -ShowErrorDialog' -f $LauncherPath, $ConsoleMode
}
function Get-WinToolsCopyCommand {
  param([string]$ScriptPath, [string]$FolderPath)
  # The destination has already been validated as a non-root directory.
  '"{0}" -NoProfile -Sta -ExecutionPolicy Bypass -File "{1}" -LiteralPath "%1" -FolderPath "{2}" -Open' -f (Get-WinToolsPowerShellPath), $ScriptPath, $FolderPath.TrimEnd('\')
}
