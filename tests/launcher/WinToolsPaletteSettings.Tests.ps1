$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $repoRoot 'tools\launcher\lib\WinToolsPaletteSettings.ps1')
Describe 'Palette appearance and dragging configuration' {
  It 'defaults to the standard colors with dragging enabled' {
    $result = Get-WinToolsPaletteSettings -RepositoryRoot $TestDrive -UserPath ''
    $result.BackgroundColor | Should Be '#F5F7FA'
    $result.AccentColor | Should Be '#1C5397'
    $result.DragToMove | Should Be $true
  }
  It 'accepts RGB colors and a boolean false' {
    $dir = New-Item -ItemType Directory -Path (Join-Path $TestDrive 'valid')
    [IO.File]::WriteAllText((Join-Path $dir.FullName 'WinToolsPalette.psd1'),
      '@{ BackgroundColor = "#20242C"; AccentColor = "#89B4FF"; DragToMove = $false }')
    $result = Get-WinToolsPaletteSettings -RepositoryRoot $dir.FullName -UserPath ''
    $result.BackgroundColor | Should Be '#20242C'
    $result.AccentColor | Should Be '#89B4FF'
    $result.DragToMove | Should Be $false
  }
  It 'falls back per value on malformed colors and a non-boolean flag' {
    $dir = New-Item -ItemType Directory -Path (Join-Path $TestDrive 'invalid')
    [IO.File]::WriteAllText((Join-Path $dir.FullName 'WinToolsPalette.psd1'),
      '@{ BackgroundColor = "#123"; AccentColor = "#007ACC"; DragToMove = "false" }')
    $result = Get-WinToolsPaletteSettings -RepositoryRoot $dir.FullName -UserPath ''
    $result.BackgroundColor | Should Be '#F5F7FA'
    $result.AccentColor | Should Be '#007ACC'
    $result.DragToMove | Should Be $true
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
