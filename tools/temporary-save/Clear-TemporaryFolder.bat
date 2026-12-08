@echo off
setlocal DisableDelayedExpansion
if not exist "%~dp0..\..\bin\WinTools.Launcher.exe" exit /b 1
start "" /wait "%~dp0..\..\bin\WinTools.Launcher.exe" --temporary-clear %*
exit /b %errorlevel%
