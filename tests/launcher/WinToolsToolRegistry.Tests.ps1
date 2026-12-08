$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $repoRoot 'tools\launcher\lib\WinToolsToolRegistry.ps1')
Describe 'User tool definitions and search' {
  It 'round trips custom tools and removes registrations without touching targets' {
    $path = Join-Path $TestDrive 'Tools.json'
    $target = Join-Path $TestDrive 'file with spaces.txt'
    [IO.File]::WriteAllText($target,'fixture')
    $entry = [pscustomobject]@{ Id=[guid]::NewGuid().ToString('N'); Name='資料'; Path=$target; Keywords='spec ECU' }
    Save-WinToolsCustomTools -Tools @($entry) -Path $path
    $tool = @(Get-WinToolsCustomTools -Path $path)[0]
    $tool.Name | Should Be '資料'
    $tool.Path | Should Be $target
    (Test-WinToolsSearchMatch -Item $tool -Category 'アプリ' -Query 'ECU spec') | Should Be $true
    (Test-WinToolsSearchMatch -Item $tool -Category 'アプリ' -Query 'ECU other') | Should Be $false
    Save-WinToolsCustomTools -Tools @() -Path $path
    @(Get-WinToolsCustomTools -Path $path).Count | Should Be 0
    (Test-Path -LiteralPath $target) | Should Be $true
  }
  It 'accepts HTTPS URLs but rejects relative paths and unsupported URI schemes' {
    $entry = [pscustomobject]@{ Id=[guid]::NewGuid().ToString('N'); Name='URL'; Path='https://example.com'; Keywords='' }
    (ConvertTo-WinToolsCustomTool $entry).Kind | Should Be 'CustomTool'
    $entry.Path = 'relative.exe'
    { ConvertTo-WinToolsCustomTool $entry } | Should Throw
    $entry.Path = 'javascript:example'
    { ConvertTo-WinToolsCustomTool $entry } | Should Throw
  }
  It 'does not overwrite an unreadable or future-version registry' {
    $path = Join-Path $TestDrive 'future.json'
    [IO.File]::WriteAllText($path,'{"SchemaVersion":99,"Tools":[]}')
    { Save-WinToolsCustomTools -Tools @() -Path $path } | Should Throw
    [IO.File]::ReadAllText($path) | Should Be '{"SchemaVersion":99,"Tools":[]}'
  }
}
