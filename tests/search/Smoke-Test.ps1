param([Parameter(Mandatory=$true)][string]$Engine)
$ErrorActionPreference='Stop'
$root=Join-Path ([IO.Path]::GetTempPath()) ('wt-search-'+[guid]::NewGuid())
$src=Join-Path $root 'src'; $base=Join-Path $root 'index'; New-Item -ItemType Directory $src,$base | Out-Null
try {
  Set-Content -LiteralPath (Join-Path $src 'ECU-a.txt') -Value 'ECU torque 制御' -Encoding utf8
  Set-Content -LiteralPath (Join-Path $src 'ECU-b.txt') -Value 'ECU brake' -Encoding utf8
  @{fileRoots=@($src);grepRoots=@($src);allowContentCache=$true;scanDelayMs=0} | ConvertTo-Json | Set-Content (Join-Path $base 'SearchSettings.json') -Encoding utf8
  & $Engine scan --base $base; if($LASTEXITCODE){throw 'scan failed'}
  $progressPath=Join-Path $base 'ScanProgress.json'
  $progress=Get-Content -LiteralPath $progressPath -Raw | ConvertFrom-Json
  $entry=$progress.Roots[0]
  if(-not $progress.Finished -or $entry.State -ne 'Ready' -or $entry.Processed -ne 2 -or $entry.Committed -ne 2 -or $entry.Eligible -ne 2 -or $entry.GrepReady -ne 2 -or $entry.GrepFailed -ne 0 -or -not $entry.Files -or -not $entry.Grep){throw 'initial progress failed'}
  function Query($q) {
    $q | ConvertTo-Json | Set-Content (Join-Path $root 'request.json') -Encoding utf8
    & $Engine query --base $base --request (Join-Path $root 'request.json') --output (Join-Path $root 'result.json')
    if($LASTEXITCODE){throw (Get-Content (Join-Path $root 'result.json') -Raw)}
    Get-Content (Join-Path $root 'result.json') -Raw | ConvertFrom-Json
  }
  $r=Query @{mode='files';query='ECU';extension='txt';sort='name';descending=$true}
  if($r.rows.Count -ne 2 -or $r.rows[0].name -ne 'ECU-b.txt'){throw 'sort/filter failed'}
  $r=Query @{mode='grep';query='制御'}; if($r.rows.Count -ne 1 -or $r.rows[0].body -notmatch '制御'){throw 'grep failed'}
  $r=Query @{mode='grep';query='torque';minBytes=999999}; if($r.rows.Count -ne 0){throw 'size filter failed'}
  Remove-Item (Join-Path $src 'ECU-a.txt'); & $Engine scan --base $base; if($LASTEXITCODE){throw 'rescan failed'}
  $r=Query @{mode='grep';query='torque'}; if($r.rows.Count -ne 0){throw 'delete failed'}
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
} finally { Remove-Item $root -Recurse -Force }
