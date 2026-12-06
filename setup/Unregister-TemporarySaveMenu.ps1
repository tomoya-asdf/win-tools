<#
.SYNOPSIS
現在のユーザーの一時保存用右クリックメニューを解除します（管理者不要）。
#>
[CmdletBinding(SupportsShouldProcess=$true)]
param()
Import-Module (Join-Path $PSScriptRoot 'lib\WinToolsSetup.psm1')
foreach ($key in Get-WinToolsCopyMenuKey) {
  if ((Test-Path -LiteralPath $key) -and $PSCmdlet.ShouldProcess($key, 'Unregister temporary save context menu')) {
    Remove-Item -LiteralPath $key -Recurse -Force -ErrorAction Stop
  }
}
