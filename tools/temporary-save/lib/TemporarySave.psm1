function Get-TemporaryFolderPath {
  param([string]$FolderPath = (Join-Path $env:USERPROFILE '一時保存フォルダ'))
  $path = (Resolve-TemporaryFileSystemPath -Path $FolderPath -Label '保存先').TrimEnd('\')
  if ($path -eq [IO.Path]::GetPathRoot($path).TrimEnd('\')) { throw 'ドライブや共有のルートを保存先には指定できません。' }
  return $path
}

function Resolve-TemporaryFileSystemPath {
  param([string]$Path, [string]$Label)
  $provider = $null
  $drive = $null
  $fullPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path, [ref]$provider, [ref]$drive)
  if ($provider.Name -ne 'FileSystem') { throw "$Label にはファイルシステムのパスを指定してください。" }
  if ($fullPath.StartsWith('\\?\UNC\', [StringComparison]::OrdinalIgnoreCase)) {
    $fullPath = '\\' + $fullPath.Substring(8)
  } elseif ($fullPath.StartsWith('\\?\')) {
    $fullPath = $fullPath.Substring(4)
  }
  return [IO.Path]::GetFullPath($fullPath)
}

function ConvertTo-TemporaryExtendedPath {
  param([string]$Path)
  # Use absolute paths so PowerShell 5.1 can copy descendants beyond MAX_PATH.
  if ($Path.StartsWith('\\')) { return '\\?\UNC\' + $Path.Substring(2) }
  return '\\?\' + $Path
}

function Get-TemporaryItemName {
  param([Parameter(Mandatory=$true)][string]$Name, [string]$FolderPath, [switch]$Directory)
  $prefix = '【一時保存】＜{0}＞' -f (Get-Date -Format yyyyMMdd_HHmmss_fff)
  $extension = if ($Directory) { '' } else { [IO.Path]::GetExtension($Name) }
  $sequence = 0
  while ($true) {
    $leading = if ($sequence) { '{0}({1})' -f $prefix, $sequence } else { $prefix }
    $candidate = $leading + $Name
    if ($candidate.Length -gt 255) {
      $available = 255 - $leading.Length
      # Keep the extension and avoid splitting a UTF-16 surrogate pair.
      if ($extension.Length -ge $available) { $extension = '' }
      $length = $available - $extension.Length
      if ([char]::IsHighSurrogate($Name[$length - 1])) { $length-- }
      $candidate = $leading + $Name.Substring(0, $length) + $extension
    }
    if (-not $FolderPath) { return $candidate }
    $candidatePath = ConvertTo-TemporaryExtendedPath ([IO.Path]::Combine($FolderPath, $candidate))
    if (-not (Test-Path -LiteralPath $candidatePath)) { return $candidate }
    $sequence++
  }
}

function Rename-TemporaryItem {
  param([Parameter(Mandatory=$true)][string]$LiteralPath)
  if (-not (Test-Path -LiteralPath $LiteralPath)) { return }
  $item = Get-Item -LiteralPath $LiteralPath -Force -ErrorAction Stop
  if ($item.Name -match '^(~|\d{3}_|【一時保存】)') { return }
  $newName = Get-TemporaryItemName -Name $item.Name -FolderPath (Split-Path -Parent $item.FullName) -Directory:$item.PSIsContainer
  if (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $item.FullName) $newName) -ErrorAction SilentlyContinue) {
    throw "同名の一時保存項目が既に存在します: $newName"
  }
  Rename-Item -LiteralPath $item.FullName -NewName $newName -ErrorAction Stop
}

Export-ModuleMember -Function Get-TemporaryFolderPath, Get-TemporaryItemName, Rename-TemporaryItem, Resolve-TemporaryFileSystemPath, ConvertTo-TemporaryExtendedPath
