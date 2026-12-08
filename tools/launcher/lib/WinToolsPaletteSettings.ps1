function Get-WinToolsPaletteSettings {
  param([Parameter(Mandatory=$true)][string]$RepositoryRoot)
  $settings = @{
    CornerRadius = 12; OpacityPercent = 96; ShortcutConsole = 'Minimized'
    BackgroundColor = '#F5F7FA'; AccentColor = '#1C5397'; DragToMove = $true
  }
  $path = Join-Path $RepositoryRoot 'WinToolsPalette.psd1'
  if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return $settings }
  try { $data = Import-PowerShellDataFile -LiteralPath $path -ErrorAction Stop }
  catch { Write-Verbose ('Ignoring invalid WinToolsPalette.psd1: ' + $_.Exception.Message); return $settings }
  if ($data -isnot [hashtable]) { return $settings }
  foreach ($key in @('BackgroundColor', 'AccentColor')) {
    if ($data[$key] -is [string] -and $data[$key] -match '\A#[0-9A-Fa-f]{6}\z') {
      $settings[$key] = $data[$key]
    }
  }
  if ($data['DragToMove'] -is [bool]) { $settings.DragToMove = $data['DragToMove'] }
  if ($data['CornerRadius'] -is [int] -and $data['CornerRadius'] -ge 0 -and $data['CornerRadius'] -le 32) {
    $settings.CornerRadius = $data['CornerRadius']
  }
  if ($data['OpacityPercent'] -is [int] -and $data['OpacityPercent'] -ge 50 -and $data['OpacityPercent'] -le 100) {
    $settings.OpacityPercent = $data['OpacityPercent']
  }
  if ($data['ShortcutConsole'] -is [string] -and $data['ShortcutConsole'] -in @('Normal', 'Minimized', 'Hidden')) {
    $settings.ShortcutConsole = $data['ShortcutConsole']
  }
  $settings
}
