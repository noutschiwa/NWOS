@echo off
setlocal
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0NWOS-USB\Install-NWOS-FromUSB.ps1" %*
exit /b %errorlevel%
