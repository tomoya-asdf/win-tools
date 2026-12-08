$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $repoRoot 'tools\launcher\lib\WinToolsPaletteSettings.ps1')
Describe 'Palette appearance and dragging configuration' {
  It 'defaults to the standard colors with dragging enabled' {
    $result = Get-WinToolsPaletteSettings -RepositoryRoot $TestDrive
    $result.BackgroundColor | Should Be '#F5F7FA'
    $result.AccentColor | Should Be '#1C5397'
    $result.DragToMove | Should Be $true
  }
  It 'accepts RGB colors and a boolean false' {
    $dir = New-Item -ItemType Directory -Path (Join-Path $TestDrive 'valid')
    [IO.File]::WriteAllText((Join-Path $dir.FullName 'WinToolsPalette.psd1'),
      '@{ BackgroundColor = "#20242C"; AccentColor = "#89B4FF"; DragToMove = $false }')
    $result = Get-WinToolsPaletteSettings -RepositoryRoot $dir.FullName
    $result.BackgroundColor | Should Be '#20242C'
    $result.AccentColor | Should Be '#89B4FF'
    $result.DragToMove | Should Be $false
  }
  It 'falls back per value on malformed colors and a non-boolean flag' {
    $dir = New-Item -ItemType Directory -Path (Join-Path $TestDrive 'invalid')
    [IO.File]::WriteAllText((Join-Path $dir.FullName 'WinToolsPalette.psd1'),
      '@{ BackgroundColor = "#123"; AccentColor = "#007ACC"; DragToMove = "false" }')
    $result = Get-WinToolsPaletteSettings -RepositoryRoot $dir.FullName
    $result.BackgroundColor | Should Be '#F5F7FA'
    $result.AccentColor | Should Be '#007ACC'
    $result.DragToMove | Should Be $true
  }
}
