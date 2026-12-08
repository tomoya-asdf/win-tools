param([Parameter(Mandatory=$true)][string]$Engine)
$ErrorActionPreference='Stop'
$root=Join-Path ([IO.Path]::GetTempPath()) ('wt-search-'+[guid]::NewGuid())
$src=Join-Path $root 'src'; $base=Join-Path $root 'index'; New-Item -ItemType Directory $src,$base | Out-Null
try {
  Set-Content -LiteralPath (Join-Path $src 'ECU-a.txt') -Value 'ECU torque 制御' -Encoding utf8
  Set-Content -LiteralPath (Join-Path $src 'ECU-b.txt') -Value 'ECU brake' -Encoding utf8
  @{fileRoots=@($src);grepRoots=@($src);allowContentCache=$true;scanDelayMs=0} | ConvertTo-Json | Set-Content (Join-Path $base 'SearchSettings.json') -Encoding utf8
  & $Engine scan --base $base; if($LASTEXITCODE){throw 'scan failed'}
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
  $r=Query @{mode='files';query='ECU'}; if($r.rows.Count -ne 0){throw 'purge failed'}
} finally { Remove-Item $root -Recurse -Force }
