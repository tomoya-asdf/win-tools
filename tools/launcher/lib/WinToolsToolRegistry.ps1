function Get-WinToolsCustomToolPath {
  Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'WinTools\Tools.json'
}
function ConvertTo-WinToolsCustomTool {
  param($Entry)
  $name = ([string]$Entry.Name).Trim(); $path = ([string]$Entry.Path).Trim()
  $keywords = ([string]$Entry.Keywords).Trim()
  if (-not $name -or $name.Length -gt 100 -or -not $path -or $path.Length -gt 2048 -or $keywords.Length -gt 500) { throw '名前またはパスが無効です。' }
  $uri = $null
  $isUrl = $path -match '^https?://' -and [Uri]::TryCreate($path, [UriKind]::Absolute, [ref]$uri) -and $uri.Scheme -in @('http','https') -and $uri.Host
  if (-not $isUrl -and $path -notmatch '^(?:[A-Za-z]:[\\/]|\\\\[^\\]+\\[^\\]+)') { throw '絶対パスまたは HTTP/HTTPS URL を指定してください。' }
  $id = [guid]::Empty
  if (-not [guid]::TryParse([string]$Entry.Id, [ref]$id)) { throw 'Invalid tool ID.' }
  [pscustomobject]@{ Id = $id.ToString('N'); Name = $name; Path = $path; Keywords = $keywords; Kind = 'CustomTool' }
}
function Get-WinToolsCustomTools {
  param([string]$Path = (Get-WinToolsCustomToolPath))
  if (-not [IO.File]::Exists($Path)) { return }
  $data = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop
  if ($data.SchemaVersion -ne 1) { throw 'Unsupported custom tool settings version.' }
  $seen = @{}
  foreach ($entry in $data.Tools) {
    $tool = ConvertTo-WinToolsCustomTool $entry
    if ($seen.ContainsKey($tool.Id)) { throw 'Duplicate tool ID.' }
    $seen[$tool.Id] = $true
    $tool
  }
}
function Save-WinToolsCustomTools {
  param([object[]]$Tools, [string]$Path = (Get-WinToolsCustomToolPath))
  # Refuse to overwrite unreadable or future-version files.
  if ([IO.File]::Exists($Path)) { $null = @(Get-WinToolsCustomTools -Path $Path) }
  $validated = @(foreach ($entry in $Tools) { ConvertTo-WinToolsCustomTool $entry })
  if (@($validated | ForEach-Object Id | Select-Object -Unique).Count -ne $validated.Count) { throw 'Duplicate tool ID.' }
  $directory = Split-Path -Parent $Path
  [void][IO.Directory]::CreateDirectory($directory)
  $temp = Join-Path $directory ([IO.Path]::GetRandomFileName())
  try {
    $json = @{ SchemaVersion = 1; Tools = @($validated | Select-Object Id, Name, Path, Keywords) } | ConvertTo-Json -Depth 4
    [IO.File]::WriteAllText($temp, $json, [Text.UTF8Encoding]::new($false))
    if ([IO.File]::Exists($Path)) { [IO.File]::Replace($temp, $Path, [NullString]::Value) }
    else { [IO.File]::Move($temp, $Path) }
  } finally { if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) } }
}
function Test-WinToolsSearchMatch {
  param($Item, [string]$Category, [string]$Query)
  $text = @($Item.Name, $Item.Kind, $Item.Path, $Item.Keywords, $Category) -join ' '
  foreach ($word in ($Query -split '\s+' | Where-Object { $_ })) {
    if ($text.IndexOf($word, [StringComparison]::OrdinalIgnoreCase) -lt 0) { return $false }
  }
  return $true
}
