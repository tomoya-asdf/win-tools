$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$readerScript = Join-Path $repoRoot 'tools\excel-macros\lib\Read-SheetPackages.ps1'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

function New-SheetPackageFixture {
  param([string]$Path, [switch]$Strict, [switch]$BrokenRelationship, [switch]$Dtd)
  $archive = [IO.Compression.ZipFile]::Open($Path, [IO.Compression.ZipArchiveMode]::Create)
  try {
    $main = if ($Strict) { 'http://purl.oclc.org/ooxml/spreadsheetml/main' } else { 'http://schemas.openxmlformats.org/spreadsheetml/2006/main' }
    $rel = if ($Strict) { 'http://purl.oclc.org/ooxml/officeDocument/relationships' } else { 'http://schemas.openxmlformats.org/officeDocument/2006/relationships' }
    $sheetId = if ($BrokenRelationship) { 'missing' } else { 'a' }
    $prefix = if ($Dtd) { '<!DOCTYPE workbook [<!ENTITY secret SYSTEM "file:///must-not-read">]>' } else { '' }
    $parts = @{
      '_rels/.rels' = '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="book" Type="' + $rel + '/officeDocument" Target="custom/book.xml"/></Relationships>'
      'custom/book.xml' = $prefix + '<workbook xmlns="' + $main + '" xmlns:r="' + $rel + '"><sheets><sheet name="日本語 &amp; &quot;名前&quot;" sheetId="99" r:id="' + $sheetId + '"/><sheet name="非表示" state="hidden" sheetId="2" r:id="b"/><sheet name="グラフ" state="veryHidden" sheetId="3" r:id="c"/><sheet name="_x005F_x0041_" sheetId="4" r:id="a"/><sheet name="=1+1" sheetId="5" r:id="a"/></sheets></workbook>'
      'custom/_rels/book.xml.rels' = '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="a" Type="' + $rel + '/worksheet" Target="sheets/a.xml"/><Relationship Id="b" Type="' + $rel + '/dialogsheet" Target="sheets/b.xml"/><Relationship Id="c" Type="' + $rel + '/chartsheet" Target="sheets/c.xml"/></Relationships>'
      # Deliberately invalid cell XML: inventory must never parse sheet contents.
      'custom/sheets/a.xml' = 'cell data is not read'
    }
    foreach ($part in $parts.Keys) {
      $writer = New-Object IO.StreamWriter($archive.CreateEntry($part).Open())
      try { $writer.Write($parts[$part]) } finally { $writer.Dispose() }
    }
  } finally { $archive.Dispose() }
}

function Invoke-SheetPackageFixture {
  param([string[]]$Paths)
  $manifest = Join-Path $TestDrive 'manifest.txt'
  $output = Join-Path $TestDrive 'result.xml'
  $progress = Join-Path $TestDrive 'progress.txt'
  [IO.File]::WriteAllLines($manifest, $Paths, [Text.Encoding]::Unicode)
  & $readerScript -Manifest $manifest -OutputPath $output -ProgressPath $progress
  return ,([xml][IO.File]::ReadAllText($output))
}

Describe 'Direct Open XML sheet metadata reader' {
  It 'reads order, Japanese names, chart/dialog types and visibility without cell XML' {
    $path = Join-Path $TestDrive '日本語 [1].xlsx'
    New-SheetPackageFixture $path
    $before = (Get-FileHash -LiteralPath $path).Hash
    $result = Invoke-SheetPackageFixture @($path)
    $book = $result.books.book
    $book.HasAttribute('error') | Should Be $false
    @($book.sheet).Count | Should Be 5
    $book.sheet[0].name | Should Be '日本語 & "名前"'
    $book.sheet[0].index | Should Be '1'
    $book.sheet[0].visible | Should Be '表示'
    $book.sheet[1].kind | Should Be 'ダイアログ'
    $book.sheet[1].visible | Should Be '非表示'
    $book.sheet[2].kind | Should Be 'グラフ'
    $book.sheet[2].visible | Should Be 'VeryHidden'
    $book.sheet[3].name | Should Be '_x0041_'
    $book.sheet[4].name | Should Be '=1+1'
    (Get-FileHash -LiteralPath $path).Hash | Should Be $before
    [IO.File]::ReadAllText((Join-Path $TestDrive 'progress.txt')) | Should Be '1'
  }
  It 'supports Strict Open XML and all XML package extensions' {
    $paths = foreach ($extension in @('xlsx', 'xlsm', 'xltx', 'xltm', 'xlam')) {
      $path = Join-Path $TestDrive ('strict.' + $extension)
      New-SheetPackageFixture $path -Strict
      $path
    }
    $result = Invoke-SheetPackageFixture $paths
    @($result.books.book).Count | Should Be 5
    foreach ($book in $result.books.book) {
      $book.HasAttribute('error') | Should Be $false
      @($book.sheet).Count | Should Be 5
    }
  }
  It 'records corrupt, missing, invalid relationship and DTD inputs and continues' {
    $broken = Join-Path $TestDrive 'broken.xlsx'
    [IO.File]::WriteAllText($broken, 'not a zip')
    $relationship = Join-Path $TestDrive 'relationship.xlsx'
    New-SheetPackageFixture $relationship -BrokenRelationship
    $dtd = Join-Path $TestDrive 'dtd.xlsx'
    New-SheetPackageFixture $dtd -Dtd
    $good = Join-Path $TestDrive 'good.xlsx'
    New-SheetPackageFixture $good
    $result = Invoke-SheetPackageFixture @($broken, (Join-Path $TestDrive 'missing.xlsx'), $relationship, $dtd, $good)
    @($result.books.book).Count | Should Be 5
    for ($i = 0; $i -lt 4; $i++) {
      $result.books.book[$i].HasAttribute('error') | Should Be $true
      @($result.books.book[$i].SelectNodes('sheet')).Count | Should Be 0
    }
    @($result.books.book[4].sheet).Count | Should Be 5
    [IO.File]::ReadAllText((Join-Path $TestDrive 'progress.txt')) | Should Be '5'
  }
  It 'reads saved metadata even when another process has the file open for writing' {
    $path = Join-Path $TestDrive 'open.xlsx'
    New-SheetPackageFixture $path
    $stream = [IO.File]::Open($path, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::ReadWrite)
    try {
      $result = Invoke-SheetPackageFixture @($path)
      $result.books.book.HasAttribute('error') | Should Be $false
    } finally { $stream.Dispose() }
  }
}
