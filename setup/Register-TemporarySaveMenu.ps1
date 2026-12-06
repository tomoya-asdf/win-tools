<#
.SYNOPSIS
現在のユーザーの右クリックメニューに一時保存を登録します（管理者不要）。
.DESCRIPTION
移動後は再実行して登録先を更新してください。保存先はFolderPathで固定できます。
#>
[CmdletBinding(SupportsShouldProcess=$true)]
param([string]$FolderPath = (Join-Path $env:USERPROFILE '一時保存フォルダ'))
$repositoryRoot = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $PSScriptRoot 'lib\WinToolsSetup.psm1')
$toolRoot = Join-Path $repositoryRoot 'tools\temporary-save'
Import-Module (Join-Path $toolRoot 'lib\TemporarySave.psm1') -Force
$folder = Get-TemporaryFolderPath -FolderPath $FolderPath
if ([IO.File]::Exists($folder)) { throw "保存先に同名のファイルがあります: $folder" }
$copyScript = Join-Path $toolRoot 'Copy-TemporaryItem.ps1'
if (-not (Test-Path -LiteralPath $copyScript -PathType Leaf)) { throw "コピー用スクリプトがありません: $copyScript" }
$launcher = Join-Path $repositoryRoot 'Start-WinTools.js'
if (-not (Test-Path -LiteralPath $launcher -PathType Leaf)) { throw "起動用スクリプトがありません: $launcher" }
$wscript = Join-Path $env:SystemRoot 'System32\wscript.exe'
$command = '"{0}" //NoLogo //E:JScript "{1}" "%1" "{2}"' -f $wscript, $launcher, $folder
foreach ($key in Get-WinToolsCopyMenuKey) {
  if ($PSCmdlet.ShouldProcess($key, 'Register temporary save context menu')) {
    $commandKey = $key + '\command'
    if (-not (Test-Path -LiteralPath $commandKey)) {
      New-Item -Path $commandKey -Force -ErrorAction Stop | Out-Null
    }
    Set-Item -LiteralPath $key -Value 'コピーして開く（一時保存）' -ErrorAction Stop
    Set-Item -LiteralPath $commandKey -Value $command -ErrorAction Stop
  }
}
