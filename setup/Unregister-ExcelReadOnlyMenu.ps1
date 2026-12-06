<#
.SYNOPSIS
現在のユーザーのExcel読み取り専用メニューを解除します。
#>
[CmdletBinding(SupportsShouldProcess=$true)]
param()

Import-Module (Join-Path $PSScriptRoot 'lib\WinToolsSetup.psm1')
foreach ($key in Get-WinToolsExcelMenuKey) {
  if ((Test-Path -LiteralPath $key) -and $PSCmdlet.ShouldProcess($key, 'Unregister Excel read-only context menu')) {
    Remove-Item -LiteralPath $key -Recurse -Force -ErrorAction Stop
  }
}
