param([Parameter(Mandatory=$true)][string]$Bin)
$ErrorActionPreference = 'Stop'
$cli = Join-Path $Bin 'wintools-cli.exe'
$mcp = Join-Path $Bin 'wintools-mcp.exe'
$dir = Join-Path $env:TEMP ('wintools-integration-' + [guid]::NewGuid())
$userDir = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'WinTools'
$settings = Join-Path $userDir 'McpSettings.json'
$backup = if (Test-Path -LiteralPath $settings) { [IO.File]::ReadAllBytes($settings) } else { $null }
$proc = $null
function Invoke-CliJson {
    $raw = & $cli @args
    if ($LASTEXITCODE -ne 0) { throw "CLI failed: $LASTEXITCODE" }
    return ($raw -join "`n" | ConvertFrom-Json)
}
function Receive-Mcp([int]$id) {
    while ($true) {
        $task = $proc.StandardOutput.ReadLineAsync()
        if (!$task.Wait(30000)) { throw "MCP timed out (id=$id)" }
        if ($null -eq $task.Result) { throw "MCP exited early" }
        $msg = $task.Result | ConvertFrom-Json
        if ($msg.id -eq $id) {
            if ($msg.error) { throw ($msg.error | ConvertTo-Json -Compress) }
            return $msg.result
        }
    }
}
function Send-Mcp($value) { $proc.StandardInput.WriteLine(($value | ConvertTo-Json -Depth 12 -Compress)); $proc.StandardInput.Flush() }
try {
    New-Item -ItemType Directory $dir,(Join-Path $dir 'left'),(Join-Path $dir 'right') -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $dir 'left/a.txt') -Value 'a'
    Set-Content -LiteralPath (Join-Path $dir 'left/b.txt') -Value 'bb'
    Set-Content -LiteralPath (Join-Path $dir 'right/a.txt') -Value 'longer'
    if ((& $cli --version) -ne '2.12.0' -or $LASTEXITCODE) { throw 'CLI version' }
    & $cli --help | Out-Null
    if ($LASTEXITCODE) { throw 'CLI help' }
    $page=Invoke-CliJson file list (Join-Path $dir 'left') --limit 1 --json
    if (@($page.rows).Count -ne 1 -or $page.nextOffset -ne 1) { throw 'CLI pagination' }
    $next=Invoke-CliJson file list (Join-Path $dir 'left') --limit 1 --offset 1 --json
    if ($next.rows[0].path -eq $page.rows[0].path -or $null -ne $next.nextOffset) { throw 'CLI second page' }
    $diff=Invoke-CliJson folder compare (Join-Path $dir 'left') (Join-Path $dir 'right') --hash --json
    if (@($diff.rows).Count -lt 2) { throw 'CLI comparison' }
    & $cli file list (Join-Path $dir 'left') --limit 0 2>$null
    if ($LASTEXITCODE -ne 2) { throw 'CLI invalid argument exit code' }
    $out=Join-Path $dir 'result.json'
    & $cli file list (Join-Path $dir 'left') --output $out
    if ($LASTEXITCODE -or !(Test-Path $out)) { throw 'CLI output' }

    New-Item -ItemType Directory $userDir -Force | Out-Null
    '{"Enabled":false}' | Set-Content -LiteralPath $settings -Encoding utf8NoBOM
    & $mcp 2>$null
    if ($LASTEXITCODE -ne 3) { throw 'MCP should be disabled' }
    $cfg=@{Enabled=$true; ReadOnly=$true; Features=@('file list','temporary copy','workspace start'); Roots=@($dir); ApprovedTools=@()}
    $cfg | ConvertTo-Json | Set-Content -LiteralPath $settings -Encoding utf8NoBOM
    $info=[Diagnostics.ProcessStartInfo]::new($mcp)
    $info.UseShellExecute=$false
    $info.RedirectStandardInput=$true
    $info.RedirectStandardOutput=$true
    $info.RedirectStandardError=$true
    $info.CreateNoWindow=$true
    $proc=[Diagnostics.Process]::Start($info)
    $stderr=$proc.StandardError.ReadToEndAsync()
    Send-Mcp @{jsonrpc='2.0';id=1;method='initialize';params=@{protocolVersion='2025-11-25';capabilities=@{};clientInfo=@{name='smoke';version='1'}}}
    $null=Receive-Mcp 1
    Send-Mcp @{jsonrpc='2.0';method='notifications/initialized'}
    Send-Mcp @{jsonrpc='2.0';id=2;method='tools/list';params=@{}}
    $tools=Receive-Mcp 2
    if (@($tools.tools).Count -ne 1 -or $tools.tools[0].name -ne 'file_list') { throw 'MCP feature / readonly filtering' }
    Send-Mcp @{jsonrpc='2.0';id=3;method='tools/call';params=@{name='file_list';arguments=@{path=(Join-Path $dir 'left');limit=1}}}
    $allowed=Receive-Mcp 3
    if ($allowed.isError -or -not (($allowed.content[0].text | ConvertFrom-Json).nextOffset)) { throw 'MCP allowed path or pagination' }
    Send-Mcp @{jsonrpc='2.0';id=4;method='tools/call';params=@{name='file_list';arguments=@{path=$env:WINDIR}}}
    if (-not (Receive-Mcp 4).isError) { throw 'MCP outside path must fail' }
    $cfg.Enabled=$false
    $cfg | ConvertTo-Json | Set-Content -LiteralPath $settings -Encoding utf8NoBOM
    Send-Mcp @{jsonrpc='2.0';id=5;method='tools/call';params=@{name='file_list';arguments=@{path=$dir}}}
    if (-not (Receive-Mcp 5).isError) { throw 'MCP revoked feature must fail' }
    Write-Host 'CLI/MCP smoke test passed.'
}
finally {
    if ($proc) {
        if (!$proc.HasExited) { $proc.StandardInput.Close(); if (!$proc.WaitForExit(5000)) { $proc.Kill(); $proc.WaitForExit() } }
        $proc.Dispose()
    }
    if ($null -ne $backup) { [IO.File]::WriteAllBytes($settings,$backup) }
    else { Remove-Item -LiteralPath $settings -Force -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
}
