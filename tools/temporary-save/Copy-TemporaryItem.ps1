<#
.SYNOPSIS
ファイルやフォルダを、日時付きの名前で一時保存先にコピーします。
.EXAMPLE
.\tools\temporary-save\Copy-TemporaryItem.ps1 -LiteralPath 'C:\Work\案件.xlsx'
#>
[CmdletBinding(SupportsShouldProcess=$true)]
param(
  [Parameter(Mandatory=$true, Position=0)][string]$LiteralPath,
  [string]$FolderPath = (Join-Path $env:USERPROFILE '一時保存フォルダ'),
  [switch]$Open,
  [switch]$ShowErrorDialog
)
trap {
  if (-not $ShowErrorDialog) { break }
  Add-Type -AssemblyName System.Windows.Forms
  [void][Windows.Forms.MessageBox]::Show($_.Exception.Message, 'Win Tools - 一時保存', 'OK', 'Error')
  exit 1
}
Import-Module (Join-Path $PSScriptRoot 'lib\TemporarySave.psm1') -Force
$folder = Get-TemporaryFolderPath -FolderPath $FolderPath
$sourcePath = Resolve-TemporaryFileSystemPath -Path $LiteralPath -Label 'コピー元'
$source = Get-Item -LiteralPath (ConvertTo-TemporaryExtendedPath $sourcePath) -Force -ErrorAction Stop
$sourcePath = $sourcePath.TrimEnd('\')
if ($source.PSIsContainer -and ($folder -eq $sourcePath -or $folder.StartsWith($sourcePath + '\', [StringComparison]::OrdinalIgnoreCase))) {
  throw 'コピー元自身やその配下を一時保存先には指定できません。'
}
$name = Get-TemporaryItemName -Name $source.Name -FolderPath $folder -Directory:$source.PSIsContainer
$destination = [IO.Path]::Combine($folder, $name)
$destinationPath = ConvertTo-TemporaryExtendedPath $destination
if ($PSCmdlet.ShouldProcess($destination, "Copy from '$sourcePath'")) {
  [void][IO.Directory]::CreateDirectory((ConvertTo-TemporaryExtendedPath $folder))
  if ($source.PSIsContainer) {
    $stagingPath = ConvertTo-TemporaryExtendedPath ([IO.Path]::Combine($folder, '~' + [guid]::NewGuid().ToString('N')))
    try {
      Copy-Item -LiteralPath $source.FullName -Destination $stagingPath -Recurse -ErrorAction Stop
      [IO.Directory]::Move($stagingPath, $destinationPath)
    } finally {
      if ([IO.Directory]::Exists($stagingPath)) {
        try { [IO.Directory]::Delete($stagingPath, $true) }
        catch { Write-Warning ("未完了のコピーを削除できませんでした: " + $_.Exception.Message) -WarningAction Continue }
      }
    }
    $result = [IO.DirectoryInfo]::new($destination)
  } else {
    [IO.File]::Copy($source.FullName, $destinationPath)
    $result = [IO.FileInfo]::new($destination)
  }
  if ($Open) {
    try {
      if ($source.PSIsContainer -and $destination.Length -lt 260) {
        Start-Process -FilePath explorer.exe -ArgumentList ('"{0}"' -f $destination) -ErrorAction Stop
      } else {
        Start-Process -FilePath $destination -ErrorAction Stop
      }
    } catch {
      $message = @('コピーは完了しましたが、自動で開けませんでした。', "保存先: $destination", $_.Exception.Message) -join [Environment]::NewLine
      if ($ShowErrorDialog) {
        Add-Type -AssemblyName System.Windows.Forms
        [void][Windows.Forms.MessageBox]::Show($message, 'Win Tools - 一時保存', 'OK', 'Warning')
      } else {
        Write-Warning $message
      }
    }
  }
  $result
}
