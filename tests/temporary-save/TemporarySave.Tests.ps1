$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$toolRoot = Join-Path $repoRoot 'tools\temporary-save'
$copyScript = Join-Path $toolRoot 'Copy-TemporaryItem.ps1'
$clearScript = Join-Path $toolRoot 'Clear-TemporaryFolder.ps1'
$watchScript = Join-Path $toolRoot 'Start-TemporaryFolderWatcher.ps1'
$registerScript = Join-Path $repoRoot 'setup\Register-TemporarySaveMenu.ps1'
$unregisterScript = Join-Path $repoRoot 'setup\Unregister-TemporarySaveMenu.ps1'
Import-Module (Join-Path $toolRoot 'lib\TemporarySave.psm1') -Force

Describe 'Temporary save with an independent data directory' {
  It 'copies literal Japanese paths containing brackets into the requested folder' {
    $source = Join-Path $TestDrive '案件 [1] & sample.txt'
    [IO.File]::WriteAllText($source, 'sample')
    $folder = Join-Path $TestDrive 'saved files'
    $result = & $copyScript -LiteralPath $source -FolderPath $folder
    $result.DirectoryName | Should Be $folder
    $result.Name | Should Match '^【一時保存】＜\d{14}＞案件 \[1\] & sample\.txt$'
    [IO.File]::ReadAllText($result.FullName) | Should Be 'sample'
    Test-Path -LiteralPath $source | Should Be $true
  }
  It 'copies empty and nested directories' {
    $source = New-Item -ItemType Directory -Path (Join-Path $TestDrive 'source')
    New-Item -ItemType Directory -Path (Join-Path $source.FullName 'empty') | Out-Null
    [IO.File]::WriteAllText((Join-Path $source.FullName 'file.txt'), 'content')
    $result = & $copyScript -LiteralPath $source.FullName -FolderPath (Join-Path $TestDrive 'copies')
    Test-Path -LiteralPath (Join-Path $result.FullName 'empty') -PathType Container | Should Be $true
    [IO.File]::ReadAllText((Join-Path $result.FullName 'file.txt')) | Should Be 'content'
  }
  It 'copies a file to a long destination even when the default application cannot open it' {
    $fixture = Join-Path $TestDrive 'long-destination'
    $folder = [IO.Path]::Combine($fixture, ('a' * 115), ('b' * 115))
    $source = Join-Path $TestDrive 'long-destination.txt'
    [IO.File]::WriteAllText($source, 'content')
    Mock Start-Process { throw 'Application cannot open the path.' }
    try {
      $warnings = @()
      $result = & $copyScript -LiteralPath $source -FolderPath $folder -Open -WarningVariable warnings -WarningAction SilentlyContinue
      ($result.FullName.Length -ge 260) | Should Be $true
      [IO.File]::ReadAllText(('\\?\' + $result.FullName)) | Should Be 'content'
      ($warnings -join ' ') | Should Match 'コピーは完了しました'
      & $clearScript -FolderPath $folder -Confirm:$false
      [IO.File]::Exists(('\\?\' + $result.FullName)) | Should Be $false
    } finally {
      if ([IO.Directory]::Exists($fixture)) { [IO.Directory]::Delete(('\\?\' + $fixture), $true) }
    }
  }
  It 'copies and clears a folder tree containing long descendant paths' {
    $fixture = Join-Path $TestDrive 'deep-tree'
    $source = Join-Path $fixture 'source'
    $folder = Join-Path $fixture 'copies'
    $child = [IO.Path]::Combine(('a' * 115), ('b' * 115), '資料.txt')
    $sourceFile = [IO.Path]::Combine($source, $child)
    [void][IO.Directory]::CreateDirectory(('\\?\' + [IO.Path]::GetDirectoryName($sourceFile)))
    [IO.File]::WriteAllText(('\\?\' + $sourceFile), 'nested')
    try {
      $result = & $copyScript -LiteralPath $source -FolderPath $folder
      $copiedFile = [IO.Path]::Combine($result.FullName, $child)
      [IO.File]::ReadAllText(('\\?\' + $copiedFile)) | Should Be 'nested'
      & $clearScript -FolderPath $folder -Confirm:$false
      [IO.Directory]::Exists($result.FullName) | Should Be $false
      [IO.File]::ReadAllText(('\\?\' + $sourceFile)) | Should Be 'nested'
    } finally {
      [IO.Directory]::Delete(('\\?\' + $fixture), $true)
    }
  }
  It 'shortens the original name when the timestamp would exceed the name limit' {
    $fixture = Join-Path $TestDrive 'long-name'
    [void][IO.Directory]::CreateDirectory($fixture)
    $source = [IO.Path]::Combine($fixture, ('a' * 246) + '.txt')
    [IO.File]::WriteAllText(('\\?\' + $source), 'long name')
    try {
      $first = & $copyScript -LiteralPath $source -FolderPath $fixture
      $second = & $copyScript -LiteralPath $source -FolderPath $fixture
      $first.Name.Length | Should Be 255
      $second.Name.Length | Should Be 255
      $first.Extension | Should Be '.txt'
      $second.FullName | Should Not Be $first.FullName
      [IO.File]::ReadAllText(('\\?\' + $second.FullName)) | Should Be 'long name'
    } finally {
      [IO.Directory]::Delete(('\\?\' + $fixture), $true)
    }
  }
  It 'keeps both copies when saving repeatedly on the same date' {
    $source = Join-Path $TestDrive 'collision.txt'
    [IO.File]::WriteAllText($source, 'original')
    $folder = Join-Path $TestDrive 'collision-target'
    $first = & $copyScript -LiteralPath $source -FolderPath $folder
    [IO.File]::WriteAllText($source, 'updated')
    $second = & $copyScript -LiteralPath $source -FolderPath $folder
    $second.FullName | Should Not Be $first.FullName
    [IO.File]::ReadAllText($second.FullName) | Should Be 'updated'
    [IO.File]::ReadAllText($first.FullName) | Should Be 'original'
  }
  It 'adds a sequence when timestamps coincide for files and directories' {
    Mock Get-Date { '20261129123456' } -ModuleName TemporarySave
    $folder = New-Item -ItemType Directory -Path (Join-Path $TestDrive 'timestamp-collision')
    foreach ($name in @('file.txt', 'directory')) {
      $first = Get-TemporaryItemName -Name $name -FolderPath $folder.FullName
      New-Item -ItemType Directory -Path (Join-Path $folder.FullName $first) | Out-Null
      $second = Get-TemporaryItemName -Name $name -FolderPath $folder.FullName
      $second | Should Be ('【一時保存】＜20261129123456＞(1)' + $name)
      New-Item -ItemType Directory -Path (Join-Path $folder.FullName $second) | Out-Null
      Get-TemporaryItemName -Name $name -FolderPath $folder.FullName | Should Be ('【一時保存】＜20261129123456＞(2)' + $name)
    }
  }
  It 'rejects a recursive copy into the source directory' {
    $source = New-Item -ItemType Directory -Path (Join-Path $TestDrive 'recursive')
    { & $copyScript -LiteralPath $source.FullName -FolderPath (Join-Path $source.FullName 'saved') } | Should Throw
    Test-Path -LiteralPath (Join-Path $source.FullName 'saved') | Should Be $false
  }
  It 'does not create the data directory or open Explorer during WhatIf' {
    Mock Start-Process { throw 'Explorer should not start.' }
    $source = Join-Path $TestDrive 'dry-run.txt'
    [IO.File]::WriteAllText($source, 'sample')
    $folder = Join-Path $TestDrive 'dry-run-target'
    & $copyScript -LiteralPath $source -FolderPath $folder -Open -WhatIf
    Test-Path -LiteralPath $folder | Should Be $false
    Assert-MockCalled Start-Process -Times 0 -Exactly -Scope It
  }
  It 'rejects a drive root as a data directory' {
    { Get-TemporaryFolderPath -FolderPath ([IO.Path]::GetPathRoot($TestDrive)) } | Should Throw
  }
  It 'opens the saved file with its default application after copying' {
    Mock Start-Process {}
    $source = Join-Path $TestDrive 'open file [1].txt'
    [IO.File]::WriteAllText($source, 'open saved copy')
    $folder = Join-Path $TestDrive 'open-file-target'
    $copy = & $copyScript -LiteralPath $source -FolderPath $folder -Open
    Assert-MockCalled Start-Process -Times 1 -Exactly -Scope It -ParameterFilter {
      $FilePath -eq $copy.FullName -and -not $ArgumentList
    }
    [IO.File]::ReadAllText($copy.FullName) | Should Be 'open saved copy'
  }
  It 'opens the saved folder itself rather than selecting it in its parent' {
    Mock Start-Process {}
    $source = New-Item -ItemType Directory -Path (Join-Path $TestDrive 'open folder [1]')
    $folder = Join-Path $TestDrive 'open-folder-target'
    $copy = & $copyScript -LiteralPath $source.FullName -FolderPath $folder -Open
    Assert-MockCalled Start-Process -Times 1 -Exactly -Scope It -ParameterFilter {
      $FilePath -eq 'explorer.exe' -and $ArgumentList -eq ('"' + $copy.FullName + '"')
    }
  }
  It 'clears only marked direct children and leaves ordinary items untouched' {
    $folder = New-Item -ItemType Directory -Path (Join-Path $TestDrive 'clear')
    $marked = Join-Path $folder.FullName '【一時保存】＜20261104＞copy [1].txt'
    [IO.File]::WriteAllText($marked, 'remove')
    $oldTimestamped = Join-Path $folder.FullName '【一時保存】＜20261129_123456_789＞legacy.txt'
    [IO.File]::WriteAllText($oldTimestamped, 'remove')
    $timestamped = Join-Path $folder.FullName '【一時保存】＜20261129123456＞(1)copy.txt'
    [IO.File]::WriteAllText($timestamped, 'remove')
    $ordinary = New-Item -ItemType Directory -Path (Join-Path $folder.FullName 'ordinary')
    $nested = Join-Path $ordinary.FullName '【一時保存】＜20261104＞keep.txt'
    [IO.File]::WriteAllText($nested, 'keep')
    $malformed = Join-Path $folder.FullName '【一時保存】＜not-a-date＞keep.txt'
    [IO.File]::WriteAllText($malformed, 'keep')
    & $clearScript -FolderPath $folder.FullName -Confirm:$false
    Test-Path -LiteralPath $marked | Should Be $false
    Test-Path -LiteralPath $timestamped | Should Be $false
    Test-Path -LiteralPath $oldTimestamped | Should Be $false
    Test-Path -LiteralPath $nested | Should Be $true
    Test-Path -LiteralPath $malformed | Should Be $true
  }
  It 'preserves copies during a cleanup dry run' {
    $folder = New-Item -ItemType Directory -Path (Join-Path $TestDrive 'clear-dry-run')
    $marked = Join-Path $folder.FullName '【一時保存】＜20261104＞keep.txt'
    [IO.File]::WriteAllText($marked, 'keep')
    & $clearScript -FolderPath $folder.FullName -WhatIf
    Test-Path -LiteralPath $marked | Should Be $true
  }
  It 'refuses to delete a folder containing a junction and preserves its target' {
    $folder = New-Item -ItemType Directory -Path (Join-Path $TestDrive 'clear-links')
    $marked = New-Item -ItemType Directory -Path (Join-Path $folder.FullName '【一時保存】＜20261104＞linked')
    $outside = New-Item -ItemType Directory -Path (Join-Path $TestDrive 'link-target')
    $kept = Join-Path $outside.FullName 'keep.txt'
    [IO.File]::WriteAllText($kept, 'keep')
    $link = Join-Path $marked.FullName 'junction'
    New-Item -ItemType Junction -Path $link -Target $outside.FullName | Out-Null
    try {
      { & $clearScript -FolderPath $folder.FullName -Confirm:$false } | Should Throw
      Test-Path -LiteralPath $kept | Should Be $true
      Test-Path -LiteralPath $marked.FullName | Should Be $true
    } finally {
      # Remove the junction itself without traversing the target before Pester cleanup.
      [IO.Directory]::Delete($link)
    }
  }
  It 'renames files and directories independently of the script location' {
    $folder = New-Item -ItemType Directory -Path (Join-Path $TestDrive 'rename')
    $file = Join-Path $folder.FullName '資料 [1].txt'
    [IO.File]::WriteAllText($file, 'sample')
    $directory = New-Item -ItemType Directory -Path (Join-Path $folder.FullName '新規フォルダ')
    Rename-TemporaryItem -LiteralPath $file
    Rename-TemporaryItem -LiteralPath $directory.FullName
    @(Get-ChildItem -LiteralPath $folder.FullName | Where-Object { $_.Name -match '^【一時保存】＜\d{14}＞' }).Count | Should Be 2
  }
  It 'skips temporary, numbered and already prefixed names' {
    $folder = New-Item -ItemType Directory -Path (Join-Path $TestDrive 'skipped')
    foreach ($name in @('~lock.txt', '123_keep.txt', '【一時保存】＜20261104＞keep.txt')) {
      $path = Join-Path $folder.FullName $name
      [IO.File]::WriteAllText($path, 'keep')
      Rename-TemporaryItem -LiteralPath $path
      Test-Path -LiteralPath $path | Should Be $true
    }
  }
  It 'detects actual creations, excludes descendants and releases event subscriptions' {
    $folder = New-Item -ItemType Directory -Path (Join-Path $TestDrive 'live-watch')
    $existing = Join-Path $folder.FullName 'existing.txt'
    [IO.File]::WriteAllText($existing, 'existing')
    $child = New-Item -ItemType Directory -Path (Join-Path $folder.FullName 'existing-directory')
    $before = @(Get-EventSubscriber -ErrorAction SilentlyContinue).Count
    $writer = Start-Job -ArgumentList $folder.FullName, $child.FullName -ScriptBlock {
      param($folder, $child)
      Start-Sleep -Seconds 1
      [IO.File]::WriteAllText((Join-Path $folder 'new [1].txt'), 'new')
      [IO.Directory]::CreateDirectory((Join-Path $folder 'new-directory')) | Out-Null
      [IO.File]::WriteAllText((Join-Path $child 'nested.txt'), 'nested')
    }
    try {
      & $watchScript -FolderPath $folder.FullName -NoTray -DurationSeconds 6
      $writer | Wait-Job -Timeout 10 | Out-Null
      $writer.State | Should Be 'Completed'
      $writer | Receive-Job -ErrorAction Stop
      @(Get-ChildItem -LiteralPath $folder.FullName | Where-Object { $_.Name -match '^【一時保存】＜\d{14}＞new \[1\]\.txt$' }).Count | Should Be 1
      @(Get-ChildItem -LiteralPath $folder.FullName -Directory | Where-Object { $_.Name -match '^【一時保存】＜\d{14}＞new-directory$' }).Count | Should Be 1
      Test-Path -LiteralPath $existing | Should Be $true
      Test-Path -LiteralPath (Join-Path $child.FullName 'nested.txt') | Should Be $true
      @(Get-EventSubscriber -ErrorAction SilentlyContinue).Count | Should Be $before
    } finally {
      $writer | Remove-Job -Force
    }
  }
}

Describe 'Temporary save menu registration' {
  It 'registers the relocated tool with a quoted explicit destination for files and folders' {
    Mock New-Item {}
    Mock Set-Item {}
    $folder = Join-Path $TestDrive '保存先 & with spaces'
    & $registerScript -FolderPath $folder
    Assert-MockCalled Set-Item -Times 2 -Exactly -Scope It -ParameterFilter {
      $LiteralPath -like '*\command' -and
        $Value.Contains('\powershell.exe" -NoProfile -Sta -ExecutionPolicy Bypass -File "') -and
        $Value.EndsWith('\Copy-TemporaryItem.ps1" -LiteralPath "%1" -FolderPath "' + $folder + '" -Open')
    }
  }
  It 'does not write registry entries during WhatIf' {
    Mock New-Item {}
    Mock Set-Item {}
    & $registerScript -WhatIf
    Assert-MockCalled New-Item -Times 0 -Exactly -Scope It
    Assert-MockCalled Set-Item -Times 0 -Exactly -Scope It
  }
  It 'removes only the two current-user temporary-save menu keys' {
    Mock Test-Path { $true }
    Mock Remove-Item {}
    & $unregisterScript
    Assert-MockCalled Remove-Item -Times 2 -Exactly -Scope It -ParameterFilter {
      $LiteralPath -eq 'HKCU:\Software\Classes\*\shell\CopyToSelfFolder' -or
      $LiteralPath -eq 'HKCU:\Software\Classes\Directory\shell\CopyToSelfFolder'
    }
  }
}
