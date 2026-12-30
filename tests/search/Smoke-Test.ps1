param([Parameter(Mandatory=$true)][string]$Engine)
$ErrorActionPreference='Stop'
& $Engine --self-test; if($LASTEXITCODE){throw 'schedule self-test failed'}
$root=Join-Path ([IO.Path]::GetTempPath()) ('wt-search-'+[guid]::NewGuid())
$src=Join-Path $root 'src'; $base=Join-Path $root 'index'; New-Item -ItemType Directory $src,$base | Out-Null
try {
  Set-Content -LiteralPath (Join-Path $src 'ECU-a.txt') -Value 'ECU torque 制御' -Encoding utf8
  Set-Content -LiteralPath (Join-Path $src 'ECU-b.txt') -Value @('ECU brake','second line') -Encoding utf8
  [IO.File]::SetLastWriteTimeUtc((Join-Path $src 'ECU-a.txt'),[DateTime]::UtcNow.AddHours(-2))
  [IO.File]::SetLastWriteTimeUtc((Join-Path $src 'ECU-b.txt'),[DateTime]::UtcNow.AddHours(-1))
  @{fileRoots=@($src);grepRoots=@($src);allowContentCache=$true;scanDelayMs=0} | ConvertTo-Json | Set-Content (Join-Path $base 'SearchSettings.json') -Encoding utf8
  # Old plaintext cache is derived data and must not survive upgrade.
  Set-Content -LiteralPath (Join-Path $base 'index.db') -Value 'legacy plaintext cache'
  & $Engine scan --base $base; if($LASTEXITCODE){throw 'scan failed'}
  $encrypted=Join-Path $base 'files.v2.encrypted.db'
  $grepEncrypted=Join-Path $base 'grep.v2.encrypted.db'
  $key=Join-Path $base 'index.key.dpapi'
  if((Test-Path (Join-Path $base 'index.db')) -or -not (Test-Path $encrypted) -or -not (Test-Path $grepEncrypted) -or -not (Test-Path $key)){throw 'encrypted migration failed'}
  $bytes=[IO.File]::ReadAllBytes($encrypted)
  if([Text.Encoding]::ASCII.GetString($bytes,0,15) -eq 'SQLite format 3'){throw 'plaintext sqlite header'}
  if([Text.Encoding]::UTF8.GetString($bytes).Contains('ECU-a.txt')){throw 'plaintext indexed path'}

  $progressPath=Join-Path $base 'ScanProgress.json'
  $progress=Get-Content -LiteralPath $progressPath -Raw | ConvertFrom-Json
  $entry=$progress.Roots[0]; $grepEntry=$progress.Roots[1]
  if(-not $progress.Finished -or $progress.Roots.Count -ne 2 -or $entry.State -ne 'Ready' -or $entry.Processed -ne 2 -or $entry.Committed -ne 2 -or -not $entry.Files -or $entry.Grep -or $grepEntry.State -ne 'Ready' -or $grepEntry.Eligible -ne 2 -or $grepEntry.GrepReady -ne 2 -or $grepEntry.GrepFailed -ne 0 -or $grepEntry.Files -or -not $grepEntry.Grep){throw 'initial split progress failed'}
  $grepBytes=[IO.File]::ReadAllBytes($grepEncrypted)
  if([Text.Encoding]::ASCII.GetString($grepBytes,0,15) -eq 'SQLite format 3' -or [Text.Encoding]::UTF8.GetString($grepBytes).Contains('ECU torque')){throw 'plaintext grep cache'}
  function Query($q) {
    $q | ConvertTo-Json | Set-Content (Join-Path $root 'request.json') -Encoding utf8
    & $Engine query --base $base --request (Join-Path $root 'request.json') --output (Join-Path $root 'result.json')
    if($LASTEXITCODE){throw (Get-Content (Join-Path $root 'result.json') -Raw)}
    Get-Content (Join-Path $root 'result.json') -Raw | ConvertFrom-Json
  }
  foreach($mode in @('files','grep')) {
    $recent=Query @{mode=$mode;query=''}
    if($recent.rows.Count -ne 2 -or $recent.rows[0].name -ne 'ECU-b.txt' -or $recent.rows[1].name -ne 'ECU-a.txt'){throw "recent order/dedup failed: $mode"}
    $empty=Query @{mode=$mode;query='  ';minBytes=999999}
    if($empty.rows.Count -ne 0){throw "recent filter failed: $mode"}
  }
  $r=Query @{mode='files';query='ECU';extension='txt';sort='name';descending=$true}
  if($r.rows.Count -ne 2 -or $r.rows[0].name -ne 'ECU-b.txt'){throw 'sort/filter failed'}
  $r=Query @{mode='files';query='ECU-a txt'}; if($r.rows.Count -ne 1 -or $r.rows[0].name -ne 'ECU-a.txt'){throw 'multi-term path search failed'}
  $r=Query @{mode='grep';query='ECU torque'}; if($r.rows.Count -ne 1 -or $r.rows[0].name -ne 'ECU-a.txt'){throw 'multi-term grep search failed'}
  $r=Query @{mode='grep';query='torque brake'}; if($r.rows.Count -ne 0){throw 'AND semantics changed'}
  $r=Query @{mode='grep';query='制御'}; if($r.rows.Count -ne 1 -or $r.rows[0].body -notmatch '制御'){throw 'grep failed'}
  $r=Query @{mode='files';query='^ECU-[ab]\.txt$';regex=$true}; if($r.rows.Count -ne 2){throw 'filename regex failed'}
  $r=Query @{mode='grep';query='torque\s+制御';regex=$true}; if($r.rows.Count -ne 1 -or $r.rows[0].body -notmatch '制御'){throw 'grep regex failed'}
  $r=Query @{mode='files';query='^ECU-.*\.txt$';regex=$true;minBytes=999999}; if($r.rows.Count -ne 0){throw 'regex filter failed'}
  $r=Query @{mode='grep';query='torque';minBytes=999999}; if($r.rows.Count -ne 0){throw 'size filter failed'}
  # Reuse the same reader across regex changes, commits, settings edits and a missing key.
  $start = New-Object Diagnostics.ProcessStartInfo
  $start.FileName = (Resolve-Path -LiteralPath $Engine).Path
  $start.Arguments = 'serve --base "' + $base + '"'
  $start.UseShellExecute = $false
  $start.CreateNoWindow = $true
  $start.RedirectStandardInput = $start.RedirectStandardOutput = $true
  $server = [Diagnostics.Process]::Start($start)
  function Invoke-SearchRequest($request) {
    $server.StandardInput.WriteLine(($request | ConvertTo-Json -Compress))
    $reply = $server.StandardOutput.ReadLineAsync()
    if (!$reply.Wait(15000) -or !$reply.Result) { throw 'No query reply' }
    return ($reply.Result | ConvertFrom-Json)
  }
  try {
    foreach ($term in @('torque','brake')) {
      $reply = Invoke-SearchRequest @{mode='grep';query=$term;regex=$true}
      if ($reply.rows.Count -ne 1 -or $reply.rows[0].body -notmatch $term) { throw 'Stale regex' }
    }
    $q = @{mode='files';query='CU'}
    if ((Invoke-SearchRequest $q).rows.Count -ne 2) { throw 'Short search failed' }
    $config = Join-Path $base 'SearchSettings.json'
    $previous = [IO.File]::ReadAllBytes($config)
    try {
      @{fileRoots=@($src);grepRoots=@($src);allowContentCache=$false;maxResults=1} | ConvertTo-Json | Set-Content $config -Encoding utf8
      if ((Invoke-SearchRequest $q).rows.Count -ne 1 -or (Invoke-SearchRequest @{mode='grep';query='brake'}).rows.Count -ne 0) { throw 'Stale settings' }
    } finally { [IO.File]::WriteAllBytes($config,$previous) }
    $savedKey = [IO.File]::ReadAllBytes($key)
    try {
      Remove-Item -LiteralPath $key
      if (!(Invoke-SearchRequest $q).error) { throw 'Missing key accepted' }
    } finally { [IO.File]::WriteAllBytes($key,$savedKey) }
    if ((Invoke-SearchRequest $q).rows.Count -ne 2) { throw 'Reader did not recover' }
    Remove-Item (Join-Path $src 'ECU-a.txt'); & $Engine scan --base $base; if($LASTEXITCODE){throw 'rescan failed'}
    if ((Invoke-SearchRequest $q).rows.Count -ne 1) { throw 'Stale snapshot after scan' }
  } finally {
    $server.StandardInput.Close()
    if (!$server.WaitForExit(5000)) { $server.Kill(); $server.WaitForExit() }
    $server.Dispose()
  }
  $r=Query @{mode='grep';query='torque'}; if($r.rows.Count -ne 0){throw 'delete failed'}
  & $Engine optimize --base $base; if($LASTEXITCODE){throw 'optimize failed'}
  $r=Query @{mode='grep';query='brake'}; if($r.rows.Count -ne 1){throw 'optimize changed results'}
  & $Engine purge --base $base; if($LASTEXITCODE){throw 'purge failed'}
  if(Test-Path -LiteralPath $progressPath){throw 'progress purge failed'}
  $r=Query @{mode='files';query='ECU'}; if($r.rows.Count -ne 0){throw 'purge failed'}
  # Live progress must be readable independently of an in-progress SQLite transaction.
  1..130 | ForEach-Object { Set-Content -LiteralPath (Join-Path $src "item-$_.txt") -Value 'sample' -Encoding utf8 }
  $missing=Join-Path $root 'missing'
  @{fileRoots=@($src,$missing);grepRoots=@($src);allowContentCache=$false;scanDelayMs=30} | ConvertTo-Json | Set-Content (Join-Path $base 'SearchSettings.json') -Encoding utf8
  $worker=Start-Process -FilePath $Engine -ArgumentList @('scan','--base',('"{0}"' -f $base)) -PassThru
  try {
    $seenLive=$false; $deadline=[DateTime]::UtcNow.AddSeconds(30)
    while(-not $worker.HasExited -and [DateTime]::UtcNow -lt $deadline){
      if(Test-Path -LiteralPath $progressPath){
        try { $live=Get-Content -LiteralPath $progressPath -Raw | ConvertFrom-Json -ErrorAction Stop } catch { Start-Sleep -Milliseconds 100; continue }
        if(-not $live.Finished -and $live.Roots[0].State -eq 'Scanning' -and $live.Roots[0].Processed -gt 0 -and $live.Roots[1].State -eq 'Waiting'){$seenLive=$true; break}
      }
      Start-Sleep -Milliseconds 100
    }
    if(-not $seenLive){throw 'live progress was not observed'}
    if(-not $worker.WaitForExit(30000) -or $worker.ExitCode -ne 0){throw 'progress scan failed'}
    $done=Get-Content -LiteralPath $progressPath -Raw | ConvertFrom-Json
    if(-not $done.Finished -or $done.Roots[0].State -ne 'Ready' -or $done.Roots[0].Processed -ne 131 -or $done.Roots[0].Committed -ne 131 -or $done.Roots[0].Grep -or $done.Roots[0].Eligible -ne 0 -or $done.Roots[1].State -ne 'Incomplete' -or -not $done.Roots[1].Error){throw 'final progress failed'}
  } finally { if(-not $worker.HasExited){$worker.Kill();$worker.WaitForExit()};$worker.Dispose() }

  # With live monitoring enabled, rename and deletion update the index without starting a new scan.
  @{fileRoots=@($src);grepRoots=@($src);allowContentCache=$true;scanDelayMs=0;watchChanges=$true;intervalMinutes=60} | ConvertTo-Json | Set-Content (Join-Path $base 'SearchSettings.json') -Encoding utf8
  function Wait-Condition($check) {
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    do {
      if (& $check) { return }
      Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'Timed out waiting for index update'
  }
  $worker=Start-Process -FilePath $Engine -ArgumentList @('loop','--base',('"{0}"' -f $base)) -PassThru
  try {
    Wait-Condition {
      $snapshot = Get-Content -LiteralPath $progressPath -Raw | ConvertFrom-Json
      $snapshot.ProcessId -eq $worker.Id -and $snapshot.Finished
    }
    $generation=(Get-Content -LiteralPath $progressPath -Raw | ConvertFrom-Json).Started
    $added = Join-Path $src 'delta-created'
    New-Item -ItemType Directory $added | Out-Null
    Set-Content -LiteralPath (Join-Path $added 'delta.txt') -Value 'delta first token' -Encoding utf8
    Wait-Condition { (Query @{mode='grep';query='first token'}).rows.Count -eq 1 }
    Set-Content -LiteralPath (Join-Path $added 'delta.txt') -Value 'delta changed token' -Encoding utf8
    Wait-Condition { (Query @{mode='grep';query='changed token'}).rows.Count -eq 1 }
    Rename-Item -LiteralPath $added -NewName 'delta-renamed'
    Wait-Condition {
      $result = Query @{mode='files';query='delta.txt'}
      $result.rows.Count -eq 1 -and $result.rows[0].path -match 'delta-renamed'
    }
    $renamed = Join-Path $src 'delta-renamed'
    Remove-Item -LiteralPath (Join-Path $renamed 'delta.txt')
    Remove-Item -LiteralPath $renamed
    Wait-Condition { (Query @{mode='grep';query='changed token'}).rows.Count -eq 0 }
    if ((Get-Content -LiteralPath $progressPath -Raw | ConvertFrom-Json).Started -ne $generation) { throw 'A full scan ran during delta updates' }
  } finally { if(-not $worker.HasExited){$worker.Kill();$worker.WaitForExit()};$worker.Dispose() }

  $requests = @(
    (@{mode='files';query='item-'} | ConvertTo-Json -Compress),
    (@{mode='grep';query='sample';maxBytes=100} | ConvertTo-Json -Compress)
  )
  $replies = @($requests | & $Engine serve --base $base | ForEach-Object { ConvertFrom-Json $_ })
  if ($LASTEXITCODE -ne 0 -or $replies.Count -ne 2 -or $replies[0].rows.Count -ne 130 -or $replies[1].rows.Count -ne 130) {
    throw 'Persistent query engine failed'
  }
  # Older WinTools updaters copy only the search executable. SDK loading must still succeed.
  $exeOnly=Join-Path $root 'exe-only'
  New-Item -ItemType Directory $exeOnly | Out-Null
  $isolatedEngine=Join-Path $exeOnly 'WinTools.Search.exe'
  Copy-Item -LiteralPath $Engine -Destination $isolatedEngine
  $sdkRequest=@{mode='files';query='WinToolsSdkSmokeNeverIndexed';backend='everything'} | ConvertTo-Json -Compress
  $sdkReply=$sdkRequest | & $isolatedEngine serve --base $base | ConvertFrom-Json
  if ($LASTEXITCODE -ne 0 -or ($sdkReply.error -and $sdkReply.error -notmatch 'Everything.*(見つかりません|起動していません|準備中)')) {
    throw "Embedded Everything SDK loading failed: $($sdkReply.error)"
  }
} finally { Remove-Item $root -Recurse -Force }
