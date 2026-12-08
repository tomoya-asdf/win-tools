@echo off
setlocal DisableDelayedExpansion
if not "%~1"=="" goto legacy
if not exist "%~dp0bin\WinTools.Launcher.exe" goto legacy
start "" "%~dp0bin\WinTools.Launcher.exe"
exit /b %errorlevel%
:legacy
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Sta -ExecutionPolicy Bypass -File "%~dp0Start-WinTools.ps1" %*
set "RESULT=%errorlevel%"
if not "%RESULT%"=="0" pause
exit /b %RESULT%
