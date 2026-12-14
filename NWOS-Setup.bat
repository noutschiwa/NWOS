@echo off
if not exist "%~dp0Setup.exe" (
    echo NWOS Setup.exe was not found. Build it with NWOS-Portability\python\Build-Setup.ps1.
    exit /b 1
)
"%~dp0Setup.exe" %*
exit /b %ERRORLEVEL%
