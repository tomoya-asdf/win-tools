@echo off
call "%~dp0..\..\Start-WinTools.bat" --file-monitor
exit /b %errorlevel%
