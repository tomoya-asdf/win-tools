@echo off
setlocal
if "%~1"=="" (
  "%SystemRoot%\System32\wscript.exe" //NoLogo //E:JScript "%~dp0Start-WinTools.js"
  exit /b
)
powershell.exe -NoProfile -Sta -ExecutionPolicy Bypass -File "%~dp0Start-WinTools.ps1" %*
set "RESULT=%errorlevel%"
if not "%RESULT%"=="0" pause
exit /b %RESULT%
