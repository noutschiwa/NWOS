@echo off
if exist "%~dp0NWOS-Setup.exe" (
  "%~dp0NWOS-Setup.exe" %*
  exit /b %ERRORLEVEL%
)
if exist "%~dp0Setup.exe" (
  "%~dp0Setup.exe" %*
  exit /b %ERRORLEVEL%
)
echo NWOS-Setup.exe wurde nicht gefunden. Bitte die Datei aus den GitHub Releases herunterladen
echo oder mit NWOS-Portability\python\Build-Setup.ps1 bauen.
exit /b 1
