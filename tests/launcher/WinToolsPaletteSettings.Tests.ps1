$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $repoRoot 'tools\launcher\lib\WinToolsPaletteSettings.ps1')
Describe 'Palette themes and migration' {
  It 'defaults to Windows theme and centered window' {
    $result = Get-WinToolsPaletteSettings -RepositoryRoot $TestDrive -UserPath ''
    $result.Theme | Should Be 'System'
    $result.StartLocation | Should Be 'Center'
    $result.DragToMove | Should Be $true
    $result.AlwaysOnTop | Should Be $false
  }
  It 'resolves explicit light and dark themes without registry access' {
    (Get-WinToolsTheme 'Light').Background | Should Be '#F5F7FA'
    (Get-WinToolsTheme 'Dark').Background | Should Be '#20242C'
  }
  It 'preserves supported legacy values and ignores obsolete colors' {
    $legacy = Join-Path $TestDrive 'legacy.psd1'
    [IO.File]::WriteAllText($legacy, '@{ BackgroundColor = "#20242C"; DragToMove = $false; WindowWidth = 920 }')
    $result = Import-WinToolsPaletteSettings -Path $legacy -RepositoryRoot $TestDrive
    $result.Theme | Should Be 'System'
    $result.DragToMove | Should Be $false
    $result.WindowWidth | Should Be 920
    $result.ContainsKey('BackgroundColor') | Should Be $false
    Save-WinToolsPaletteSettings -Settings $result -UserPath $legacy
    (Import-PowerShellDataFile -LiteralPath $legacy).SchemaVersion | Should Be 2
    (Test-Path -LiteralPath ($legacy + '.v1.bak')) | Should Be $true
  }
  It 'rejects invalid import values and unknown future schema versions' {
    $path = Join-Path $TestDrive 'invalid.psd1'
    [IO.File]::WriteAllText($path, '@{ Theme = "Purple" }')
    { Import-WinToolsPaletteSettings -Path $path -RepositoryRoot $TestDrive } | Should Throw
    [IO.File]::WriteAllText($path, '@{ SchemaVersion = 99; Theme = "Dark" }')
    { Import-WinToolsPaletteSettings -Path $path -RepositoryRoot $TestDrive } | Should Throw
    $values = Get-WinToolsPaletteSettings -RepositoryRoot $TestDrive -UserPath ''
    { Save-WinToolsPaletteSettings -Settings $values -UserPath $path } | Should Throw
  }
}

Describe 'Per-user palette persistence' {
  It 'round trips validated values without modifying repository defaults' {
    $root = (New-Item -ItemType Directory -Path (Join-Path $TestDrive 'repo')).FullName
    $userPath = Join-Path $TestDrive 'user\WinToolsPalette.psd1'
    $defaults = Join-Path $root 'WinToolsPalette.psd1'
    [IO.File]::WriteAllText($defaults, '@{ WindowWidth = 900 }')
    $values = Get-WinToolsPaletteSettings -RepositoryRoot $root -UserPath $userPath
    $values.WindowWidth | Should Be 900
    $values.WindowWidth = 1000
    $values.CloseOnDeactivate = $false
    Save-WinToolsPaletteSettings -Settings $values -UserPath $userPath
    $result = Get-WinToolsPaletteSettings -RepositoryRoot $root -UserPath $userPath
    $result.WindowWidth | Should Be 1000
    $result.CloseOnDeactivate | Should Be $false
    [IO.File]::ReadAllText($defaults) | Should Be '@{ WindowWidth = 900 }'
    $values.WindowWidth = 1100
    Save-WinToolsPaletteSettings -Settings $values -UserPath $userPath
    (Get-WinToolsPaletteSettings -RepositoryRoot $root -UserPath $userPath).WindowWidth | Should Be 1100
    $values.WindowWidth = 1
    { Save-WinToolsPaletteSettings -Settings $values -UserPath $userPath } | Should Throw
    (Get-WinToolsPaletteSettings -RepositoryRoot $root -UserPath $userPath).WindowWidth | Should Be 1100
  }
  It 'falls back to repository values for invalid user values' {
    $root = (New-Item -ItemType Directory -Path (Join-Path $TestDrive 'fallback')).FullName
    $userPath = Join-Path $TestDrive 'invalid-user.psd1'
    [IO.File]::WriteAllText((Join-Path $root 'WinToolsPalette.psd1'), '@{ WindowWidth = 950 }')
    [IO.File]::WriteAllText($userPath, '@{ WindowWidth = 1; FontSize = 12 }')
    $result = Get-WinToolsPaletteSettings -RepositoryRoot $root -UserPath $userPath
    $result.WindowWidth | Should Be 950
    $result.FontSize | Should Be 12
  }
}
