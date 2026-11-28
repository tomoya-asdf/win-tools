<#
.SYNOPSIS
Excelを起動せず、Open XMLブックのシート情報だけをまとめて読み取ります。
.DESCRIPTION
UTF-16のパス一覧を入力し、結果XMLと処理済み件数を出力します。
テンプレート生成時にVBAへ埋め込むため、実行時の外部ファイル配置は不要です。
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory=$true)][string]$Manifest,
  [Parameter(Mandatory=$true)][string]$OutputPath,
  [Parameter(Mandatory=$true)][string]$ProgressPath
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression

function Read-PackageXml {
  param($Archive, [string]$Part)
  $entry = $Archive.GetEntry($Part)
  if (-not $entry) { throw "ブックの構成ファイルがありません: $Part" }
  $settings = New-Object Xml.XmlReaderSettings
  $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
  $settings.XmlResolver = $null
  $stream = $entry.Open()
  $reader = $null
  try {
    $reader = [Xml.XmlReader]::Create($stream, $settings)
    $xml = New-Object Xml.XmlDocument
    $xml.XmlResolver = $null
    $xml.Load($reader)
    return ,$xml
  } finally {
    if ($reader) { $reader.Dispose() }
    $stream.Dispose()
  }
}

function Resolve-PackagePart {
  param([string]$Source, [string]$Target)
  $base = [Uri]('http://package/' + $Source)
  $uri = New-Object Uri($base, $Target)
  if ($uri.Host -ne 'package' -or $uri.Scheme -ne 'http' -or $uri.Query -or $uri.Fragment) {
    throw 'ブックの内部参照が不正です。'
  }
  return [Uri]::UnescapeDataString($uri.AbsolutePath.TrimStart('/'))
}

function Read-SheetPackage {
  param([string]$Path, [Xml.XmlDocument]$Result, [Xml.XmlElement]$Book)
  $stream = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read,
    ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
  $archive = $null
  try {
    $archive = New-Object IO.Compression.ZipArchive($stream, [IO.Compression.ZipArchiveMode]::Read, $true)
    $root = Read-PackageXml $archive '_rels/.rels'
    $office = @($root.DocumentElement.ChildNodes | Where-Object {
      $_.LocalName -eq 'Relationship' -and $_.GetAttribute('Type') -match '/officeDocument$'
    })
    if ($office.Count -ne 1 -or $office[0].GetAttribute('TargetMode') -eq 'External') {
      throw 'ブックへの内部参照が見つかりません。'
    }
    $part = Resolve-PackagePart '' $office[0].GetAttribute('Target')
    $workbook = Read-PackageXml $archive $part
    if ($workbook.DocumentElement.LocalName -ne 'workbook' -or $workbook.DocumentElement.NamespaceURI -notin @(
      'http://schemas.openxmlformats.org/spreadsheetml/2006/main', 'http://purl.oclc.org/ooxml/spreadsheetml/main')) {
      throw '対応するOpen XMLブックではありません。'
    }
    $slash = $part.LastIndexOf('/')
    $relsPart = $part.Substring(0, $slash + 1) + '_rels/' + $part.Substring($slash + 1) + '.rels'
    $rels = Read-PackageXml $archive $relsPart
    $relationships = @{}
    foreach ($rel in $rels.DocumentElement.ChildNodes) {
      if ($rel.LocalName -eq 'Relationship') { $relationships[$rel.GetAttribute('Id')] = $rel }
    }
    $ns = New-Object Xml.XmlNamespaceManager($workbook.NameTable)
    $ns.AddNamespace('s', $workbook.DocumentElement.NamespaceURI)
    $index = 0
    foreach ($sheet in $workbook.SelectNodes('/s:workbook/s:sheets/s:sheet', $ns)) {
      $index++
      $id = $sheet.GetAttribute('id', 'http://schemas.openxmlformats.org/officeDocument/2006/relationships')
      if (-not $id) { $id = $sheet.GetAttribute('id', 'http://purl.oclc.org/ooxml/officeDocument/relationships') }
      $rel = $relationships[$id]
      if (-not $rel -or $rel.GetAttribute('TargetMode') -eq 'External') { throw 'シートの内部参照が不正です。' }
      $kind = switch -Regex ($rel.GetAttribute('Type')) {
        '/worksheet$' { 'ワークシート'; break }
        '/chartsheet$' { 'グラフ'; break }
        '/dialogsheet$' { 'ダイアログ'; break }
        '/xl(Intl)?Macrosheet$' { 'ワークシート'; break }
        default { throw '対応していないシート種別です。' }
      }
      $visible = switch ($sheet.GetAttribute('state')) {
        '' { '表示' }
        'visible' { '表示' }
        'hidden' { '非表示' }
        'veryHidden' { 'VeryHidden' }
        default { throw 'シートの表示状態が不正です。' }
      }
      $node = $Result.CreateElement('sheet')
      $node.SetAttribute('index', [string]$index)
      # Decode SpreadsheetML escapes once, preserving escaped literal _xNNNN_ names.
      $name = [regex]::Replace($sheet.GetAttribute('name'), '_x([0-9a-fA-F]{4})_', {
        param($match) [string][char][Convert]::ToInt32($match.Groups[1].Value, 16)
      })
      $node.SetAttribute('name', $name)
      $node.SetAttribute('kind', $kind)
      $node.SetAttribute('visible', $visible)
      [void]$Book.AppendChild($node)
    }
  } finally {
    if ($archive) { $archive.Dispose() }
    $stream.Dispose()
  }
}

$result = New-Object Xml.XmlDocument
$root = $result.CreateElement('books')
[void]$result.AppendChild($root)
$count = 0
foreach ($path in [IO.File]::ReadAllLines($Manifest)) {
  $book = $result.CreateElement('book')
  $book.SetAttribute('path', $path)
  try { Read-SheetPackage $path $result $book }
  catch {
    $book.RemoveAll()
    $book.SetAttribute('path', $path)
    $book.SetAttribute('error', $_.Exception.Message)
  }
  [void]$root.AppendChild($book)
  $count++
  # Excel may briefly hold the progress file open; the next update can catch up.
  try { [IO.File]::WriteAllText($ProgressPath, [string]$count) }
  catch [IO.IOException] { }
}
$result.Save($OutputPath)
