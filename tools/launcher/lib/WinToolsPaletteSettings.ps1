function Get-WinToolsPaletteSchema {
  [ordered]@{
    CornerRadius = @{ Default = 12; Min = 0; Max = 32; Label = '角丸 (px)' }
    OpacityPercent = @{ Default = 96; Min = 50; Max = 100; Label = '不透明度 (%)' }
    Theme = @{ Default = 'System'; Choices = @('System', 'Light', 'Dark'); Display = @('システムに従う', 'ライト', 'ダーク'); Label = 'テーマ' }
    StartLocation = @{ Default = 'Center'; Choices = @('Center', 'Cursor', 'Last'); Display = @('画面中央', 'マウス位置', '前回位置'); Label = '起動位置' }
    AlwaysOnTop = @{ Default = $false; Label = '常に最前面に表示' }
    DragToMove = @{ Default = $true; Label = 'ドラッグで移動' }
    ShortcutConsole = @{ Default = 'Minimized'; Choices = @('Normal', 'Minimized', 'Hidden'); Label = '起動キーのコンソール' }
    WindowWidth = @{ Default = 860; Min = 700; Max = 2400; Label = 'ウィンドウ幅 (px)' }
    WindowHeight = @{ Default = 560; Min = 460; Max = 1600; Label = 'ウィンドウ高さ (px)' }
    FontSize = @{ Default = 10; Min = 9; Max = 18; Label = '文字サイズ (pt)' }
    CloseOnDeactivate = @{ Default = $true; Label = 'フォーカスを外すと閉じる' }
    ShowInTaskbar = @{ Default = $false; Label = 'タスクバーに表示' }
  }
}
function Get-WinToolsUserPalettePath {
  $root = [Environment]::GetFolderPath('LocalApplicationData')
  if (-not $root) { throw 'LocalApplicationData is unavailable.' }
  Join-Path $root 'WinTools\WinToolsPalette.psd1'
}
function Test-WinToolsPaletteValue {
  param($Value, $Rule)
  if ($Rule.ContainsKey('Min')) { return ($Value -is [int] -and $Value -ge $Rule.Min -and $Value -le $Rule.Max) }
  if ($Rule.ContainsKey('Choices')) { return ($Value -is [string] -and $Value -cin $Rule.Choices) }
  return ($Value -is [bool])
}
function Get-WinToolsPaletteSettings {
  param([Parameter(Mandatory=$true)][string]$RepositoryRoot, [string]$UserPath)
  if (-not $PSBoundParameters.ContainsKey('UserPath')) { $UserPath = Get-WinToolsUserPalettePath }
  $schema = Get-WinToolsPaletteSchema
  $settings = @{}
  foreach ($key in $schema.Keys) { $settings[$key] = $schema[$key].Default }
  foreach ($path in @((Join-Path $RepositoryRoot 'WinToolsPalette.psd1'), $UserPath)) {
    if (-not $path -or -not (Test-Path -LiteralPath $path -PathType Leaf)) { continue }
    try { $data = Import-PowerShellDataFile -LiteralPath $path -ErrorAction Stop }
    catch { Write-Verbose ('Ignoring invalid palette file: ' + $_.Exception.Message); continue }
    if ($data -isnot [hashtable]) { continue }
    if ($data.ContainsKey('SchemaVersion') -and ($data.SchemaVersion -isnot [int] -or $data.SchemaVersion -lt 1 -or $data.SchemaVersion -gt 2)) { Write-Verbose 'Ignoring unsupported settings version.'; continue }
    foreach ($key in $schema.Keys) {
      if (Test-WinToolsPaletteValue $data[$key] $schema[$key]) { $settings[$key] = $data[$key] }
    }
  }
  return $settings
}
function Get-WinToolsTheme {
  param([ValidateSet('System','Light','Dark')][string]$Theme = 'System')
  if ($Theme -eq 'System') {
    try { $dark = (Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize' -Name AppsUseLightTheme -ErrorAction Stop).AppsUseLightTheme -eq 0 }
    catch { $dark = $false }
  } else { $dark = $Theme -eq 'Dark' }
  if ($dark) { return @{ Dark = $true; Background = '#20242C'; Surface = '#2C323D'; Foreground = '#F1F3F5'; Accent = '#89B4FF' } }
  return @{ Dark = $false; Background = '#F5F7FA'; Surface = '#FFFFFF'; Foreground = '#20242C'; Accent = '#1C5397' }
}
function Get-WinToolsWindowStatePath { Join-Path (Split-Path -Parent (Get-WinToolsUserPalettePath)) 'WindowState.json' }
function Import-WinToolsPaletteSettings {
  param([string]$Path, [string]$RepositoryRoot)
  $data = Import-PowerShellDataFile -LiteralPath $Path -ErrorAction Stop
  if ($data -isnot [hashtable]) { throw 'Invalid settings file.' }
  $schema = Get-WinToolsPaletteSchema
  if ($data.ContainsKey('SchemaVersion') -and ($data.SchemaVersion -isnot [int] -or $data.SchemaVersion -gt 2 -or $data.SchemaVersion -lt 1)) { throw 'Unsupported settings version.' }
  $values = Get-WinToolsPaletteSettings -RepositoryRoot $RepositoryRoot -UserPath ''
  $count = 0
  foreach ($key in $schema.Keys) {
    if (-not $data.ContainsKey($key)) { continue }
    if (-not (Test-WinToolsPaletteValue $data[$key] $schema[$key])) { throw "Invalid setting: $key" }
    $values[$key] = $data[$key]; $count++
  }
  if (-not $count) { throw 'No supported settings in file.' }
  return $values
}
function Save-WinToolsPaletteSettings {
  param([Parameter(Mandatory=$true)][hashtable]$Settings, [string]$UserPath = (Get-WinToolsUserPalettePath))
  $backup = $null
  if (Test-Path -LiteralPath $UserPath -PathType Leaf) {
    $existing = $null
    try { $existing = Import-PowerShellDataFile -LiteralPath $UserPath -ErrorAction Stop } catch {}
    if ($existing -and $existing.SchemaVersion -is [int] -and $existing.SchemaVersion -gt 2) { throw 'Settings were created by a newer version.' }
    if ($existing -and (-not $existing.ContainsKey('SchemaVersion') -or $existing.SchemaVersion -eq 1) -and -not [IO.File]::Exists($UserPath + '.v1.bak')) { $backup = $UserPath + '.v1.bak' }
  }
  $schema = Get-WinToolsPaletteSchema
  $lines = @('@{', '  SchemaVersion = 2')
  foreach ($key in $schema.Keys) {
    $value = $Settings[$key]
    if (-not (Test-WinToolsPaletteValue $value $schema[$key])) { throw "Invalid setting: $key" }
    $literal = if ($value -is [bool]) { if ($value) { '$true' } else { '$false' } }
      elseif ($value -is [string]) { "'$value'" } else { [string]$value }
    $lines += "  $key = $literal"
  }
  $lines += '}'
  $directory = Split-Path -Parent $UserPath
  [void][IO.Directory]::CreateDirectory($directory)
  $temp = Join-Path $directory ([IO.Path]::GetRandomFileName())
  try {
    [IO.File]::WriteAllText($temp, (($lines -join "`r`n") + "`r`n"), [Text.UTF8Encoding]::new($true))
    if ([IO.File]::Exists($UserPath)) {
      if ($backup) { [IO.File]::Replace($temp, $UserPath, $backup) }
      else { [IO.File]::Replace($temp, $UserPath, [NullString]::Value) }
    }
    else { [IO.File]::Move($temp, $UserPath) }
  } finally { if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) } }
}
