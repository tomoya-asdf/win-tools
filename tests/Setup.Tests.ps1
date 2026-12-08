$repoRoot = Split-Path -Parent $PSScriptRoot
$registerScript = Join-Path $repoRoot 'setup\Register-WinToolsMenus.ps1'

Describe 'Optional menu registration without home deployment' {
  It 'does not change the environment when no menu is selected' {
    Mock New-Item {}
    Mock Set-Item {}
    Mock Start-Process {}
    & $registerScript
    Assert-MockCalled New-Item -Times 0 -Exactly -Scope It
    Assert-MockCalled Set-Item -Times 0 -Exactly -Scope It
    Assert-MockCalled Start-Process -Times 0 -Exactly -Scope It
  }
  It 'registers the renamed copy tool with an explicit data folder' {
    Mock New-Item {}
    Mock Set-Item {}
    Mock Test-Path { $false } -ParameterFilter { $LiteralPath -like 'HKCU:*' }
    Mock Start-Process { throw 'Elevation is unnecessary.' }
    & $registerScript -RegisterContextMenu -TemporaryFolderPath (Join-Path $TestDrive 'saved')
    Assert-MockCalled Set-Item -Times 2 -Exactly -Scope It -ParameterFilter {
        $LiteralPath -like '*\command' -and $Value -like '*\powershell.exe" -NoProfile -Sta -ExecutionPolicy Bypass -File "*\Copy-TemporaryItem.ps1" -LiteralPath "%1" -FolderPath "*" -Open'
    }
    Assert-MockCalled New-Item -Times 2 -Exactly -Scope It -ParameterFilter { $Path -like 'HKCU:*' }
    Assert-MockCalled Start-Process -Times 0 -Exactly -Scope It
  }
  It 'preserves an existing copy destination when updating without an explicit path' {
    Import-Module (Join-Path $repoRoot 'setup\lib\WinToolsSetup.psm1')
    Mock Get-WinToolsRegisteredCommand { '"wscript.exe" //NoLogo //E:JScript "Start-WinTools.js" "%1" "D:\旧 & 保存先"' } -ModuleName WinToolsSetup
    Mock New-Item {}
    Mock Set-Item {}
    Mock Test-Path { $false } -ParameterFilter { $LiteralPath -like 'HKCU:*' }
    & $registerScript -RegisterContextMenu
    Assert-MockCalled Set-Item -Times 2 -Exactly -Scope It -ParameterFilter {
      $LiteralPath -like '*\command' -and $Value.EndsWith(' -FolderPath "D:\旧 & 保存先" -Open')
    }
  }
  It 'still registers Excel read-only entries without creating data directories' {
    Mock New-Item {}
    Mock Set-Item {}
    Mock New-ItemProperty {}
    Mock Get-ItemProperty { [pscustomobject]@{ '(default)' = 'C:\Test\EXCEL.EXE' } }
    Mock Test-Path { $true } -ParameterFilter { $LiteralPath -eq 'C:\Test\EXCEL.EXE' }
    Mock Test-Path { $false } -ParameterFilter { $LiteralPath -like 'HKCU:*' }
    & $registerScript -RegisterExcelReadOnly
    Assert-MockCalled Set-Item -Times 5 -Exactly -Scope It -ParameterFilter {
      $LiteralPath -like '*\command' -and $Value -eq '"C:\Test\EXCEL.EXE" /r "%1"'
    }
    Assert-MockCalled New-Item -Times 5 -Exactly -Scope It -ParameterFilter { $Path -like 'HKCU:*\command' }
    Assert-MockCalled New-Item -Times 0 -Exactly -Scope It -ParameterFilter { $ItemType -eq 'Directory' }
  }
  It 'does not write either menu during a dry run' {
    Mock New-Item {}
    Mock Set-Item {}
    Mock New-ItemProperty {}
    Mock Get-ItemProperty { [pscustomobject]@{ '(default)' = 'C:\Test\EXCEL.EXE' } }
    Mock Test-Path { $true } -ParameterFilter { $LiteralPath -eq 'C:\Test\EXCEL.EXE' }
    & $registerScript -RegisterContextMenu -RegisterExcelReadOnly -WhatIf
    Assert-MockCalled New-Item -Times 0 -Exactly -Scope It
    Assert-MockCalled Set-Item -Times 0 -Exactly -Scope It
    Assert-MockCalled New-ItemProperty -Times 0 -Exactly -Scope It
  }
  It 'does not create a shortcut during a dry run through the combined setup' {
    Mock New-Object { throw 'A dry run must not instantiate WScript.Shell.' } -ParameterFilter { $ComObject -eq 'WScript.Shell' }
    & $registerScript -RegisterShortcut -WhatIf
    Assert-MockCalled New-Object -Times 0 -Exactly -Scope It -ParameterFilter { $ComObject -eq 'WScript.Shell' }
  }
  It 'removes only existing Excel read-only entries for the supported extensions' {
    Mock Test-Path { $true } -ParameterFilter { $LiteralPath -match '\.(xlsx|csv)\\shell\\OpenReadOnly$' }
    Mock Test-Path {}
    Mock Remove-Item {}
    & (Join-Path $repoRoot 'setup\Unregister-ExcelReadOnlyMenu.ps1') -WhatIf
    Assert-MockCalled Remove-Item -Times 0 -Exactly -Scope It
    & (Join-Path $repoRoot 'setup\Unregister-ExcelReadOnlyMenu.ps1')
    Assert-MockCalled Remove-Item -Times 2 -Exactly -Scope It
    Assert-MockCalled Remove-Item -Times 2 -Exactly -Scope It -ParameterFilter {
      $LiteralPath -match '^HKCU:\\Software\\Classes\\SystemFileAssociations\\\.(xlsx|csv)\\shell\\OpenReadOnly$'
    }
  }
}

Describe 'Temporary save settings shared with the launcher' {
  It 'reuses destinations from both legacy and updated registrations' {
    Import-Module (Join-Path $repoRoot 'setup\lib\WinToolsSetup.psm1')
    Mock Get-WinToolsRegisteredCommand { '"powershell.exe" -File "Copy-TemporaryItem.ps1" -LiteralPath "%1" -FolderPath "D:\旧 保存先" -Open' } -ModuleName WinToolsSetup
    Get-WinToolsCopyFolder | Should Be 'D:\旧 保存先'
    Mock Get-WinToolsRegisteredCommand { '"powershell.exe" -NoProfile -Sta -ExecutionPolicy Bypass -File "Copy-TemporaryItem.ps1" -LiteralPath "%1" -FolderPath "D:\旧 保存先" -Open' } -ModuleName WinToolsSetup
    Get-WinToolsCopyFolder | Should Be 'D:\旧 保存先'
    Mock Get-WinToolsRegisteredCommand { '"wscript.exe" //NoLogo //E:JScript "Start-WinTools.js" "%1" "D:\新 保存先"' } -ModuleName WinToolsSetup
    Get-WinToolsCopyFolder | Should Be 'D:\新 保存先'
  }
}
