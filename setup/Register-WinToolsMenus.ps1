<#
.SYNOPSIS
現在のユーザーへWin Toolsのショートカットと右クリックメニューを登録します。
.EXAMPLE
.\setup\Register-WinToolsMenus.ps1 -RegisterContextMenu -RegisterExcelReadOnly -WhatIf
#>
[CmdletBinding(SupportsShouldProcess=$true)]
param(
  [switch]$RegisterContextMenu,
  [switch]$RegisterExcelReadOnly,
  [switch]$RegisterShortcut,
  [ValidatePattern('^(CTRL\+ALT|CTRL\+SHIFT|ALT\+SHIFT)\+[A-Z0-9]$')]
  [string]$HotKey = 'CTRL+ALT+W',
  [string]$TemporaryFolderPath
)

if (-not $RegisterContextMenu -and -not $RegisterExcelReadOnly -and -not $RegisterShortcut) {
  Write-Host '登録する項目を -RegisterContextMenu / -RegisterExcelReadOnly / -RegisterShortcut で指定してください。'
  return
}
$common = @{}
foreach ($parameter in 'WhatIf', 'Confirm') {
  if ($PSBoundParameters.ContainsKey($parameter)) { $common[$parameter] = $PSBoundParameters[$parameter] }
}
if ($RegisterShortcut) {
  & (Join-Path $PSScriptRoot 'Register-WinToolsShortcut.ps1') -HotKey $HotKey @common
}
if ($RegisterContextMenu) {
  $copyOptions = @{}
  if ($PSBoundParameters.ContainsKey('TemporaryFolderPath')) { $copyOptions.FolderPath = $TemporaryFolderPath }
  & (Join-Path $PSScriptRoot 'Register-TemporarySaveMenu.ps1') @copyOptions @common
}
if (-not $RegisterExcelReadOnly) { return }

Import-Module (Join-Path $PSScriptRoot 'lib\WinToolsSetup.psm1')

function Get-ExcelExecutablePath {
  $keys = @(
    'HKCU:\Software\Microsoft\Windows\CurrentVersion\App Paths\excel.exe'
    'HKLM:\Software\Microsoft\Windows\CurrentVersion\App Paths\excel.exe'
    'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\excel.exe'
  )
  foreach ($key in $keys) {
    $entry = Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue
    if (-not $entry) { continue }
    $path = ([string]$entry.'(default)').Trim('"')
    if (-not $path -and $entry.Path) { $path = Join-Path $entry.Path 'EXCEL.EXE' }
    if ($path -and (Test-Path -LiteralPath $path -PathType Leaf)) { return $path }
  }
  $excel = Get-Command excel.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
  if ($excel) { return $excel.Source }
  throw 'デスクトップ版 Excel が見つかりません。Excel をインストールしてから登録してください。'
}

$excelPath = $null
foreach ($key in Get-WinToolsExcelMenuKey) {
  if (-not $PSCmdlet.ShouldProcess($key, 'Register Excel read-only context menu')) { continue }
  if (-not $excelPath) { $excelPath = Get-ExcelExecutablePath }
  $commandKey = $key + '\command'
  if (-not (Test-Path -LiteralPath $commandKey)) {
    New-Item -Path $commandKey -Force -ErrorAction Stop | Out-Null
  }
  Set-Item -LiteralPath $key -Value 'Excel(読み取り専用)で開く' -ErrorAction Stop
  New-ItemProperty -LiteralPath $key -Name 'Icon' -Value "$excelPath,0" -PropertyType String -Force -ErrorAction Stop | Out-Null
  Set-Item -LiteralPath $commandKey -Value ('"{0}" /r "%1"' -f $excelPath) -ErrorAction Stop
}
