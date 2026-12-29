@echo off
setlocal
cd /d "%~dp0"

call :try_build "dotnet"
if not errorlevel 1 exit /b 0

call :try_build "%ProgramFiles(x86)%\dotnet\dotnet.exe"
if not errorlevel 1 exit /b 0

call :try_build "%ProgramFiles%\dotnet\dotnet.exe"
if not errorlevel 1 exit /b 0

echo .NET SDK wurde nicht gefunden. Bitte .NET 8 SDK installieren.
exit /b 1

:try_build
"%~1" --list-sdks 2>nul | findstr /r "." >nul
if errorlevel 1 exit /b 1
"%~1" build NWOS.sln --configuration Debug -p:PublishAot=false -p:PublishReadyToRun=false -p:PublishTrimmed=false
exit /b %ERRORLEVEL%
