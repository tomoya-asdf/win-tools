@echo off
setlocal DisableDelayedExpansion
if not exist "%~dp0bin\WinTools.Launcher.exe" (
  echo WinTools.Launcher.exe not found. Run Build-WinTools.bat or download the distribution ZIP from GitHub Releases.
  pause
  exit /b 1
)
start "" "%~dp0bin\WinTools.Launcher.exe" %*
exit /b %errorlevel%
