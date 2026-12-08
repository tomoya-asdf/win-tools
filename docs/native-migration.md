# Native launcher migration

The distributed GUI uses WinTools.Launcher.exe and WinTools.Search.exe. It no longer launches the PowerShell GUI or built-in PowerShell tools. Start-WinTools.bat requires the compiled distribution, not a source ZIP. The superseded launcher, setup, file/log and temporary-save scripts and their Pester tests have been removed. Excel macro development scripts and build smoke tests remain; the Excel sheet inventory direct-reading mode still uses embedded PowerShell. User-defined .ps1 launch entries are intentionally unsupported in native mode. User-provided EXE/BAT/LNK files may have their own dependencies.

The Settings and Setup tabs use native controls. Palette settings retain the existing scalar PSD1 format, parsed as data, with user settings stored in LocalAppData. SearchSettings.json, Tools.json, WindowState.json and existing history files remain compatible. Palette changes take effect on restart. Re-register old shortcuts and context menus from Setup after upgrading; old registrations may still refer to PowerShell until replaced. Excel read-only context menu requires installed desktop Excel. Folder activity uses the existing read-only USN C# implementation and requires administrator rights; it does not enable auditing. File monitor and clipboard contents are session-only.

Native command examples (from distribution root):

```
bin\WinTools.Launcher.exe --temporary-copy "C:\Work\file.txt" --folder "C:\TempFiles"
bin\WinTools.Launcher.exe --temporary-clear "C:\TempFiles"
bin\WinTools.Launcher.exe --temporary-watch "C:\TempFiles"
```

The temporary-save BAT wrappers now use these positional arguments, not the old PowerShell parameter syntax. The native GUI has no legacy fallback. CLI PowerShell object output, WhatIf and Excel macro template generation are not ported by this GUI change. Deleted legacy CLI scripts can be recovered from Git history if needed. The indexer still stores unencrypted local caches; only index permitted folders.

Build and verify on Windows through Build Win Tools distribution. The native migration requires a successful compile and manual GUI/regression checks before production use.
