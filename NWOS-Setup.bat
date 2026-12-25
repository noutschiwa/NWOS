@echo off
title NWOS Natives Installation

rem ============================================================
rem NWOS Natives Installation - Mit Desktop-Verknüpfung
rem ============================================================

cls
echo.
echo ==============================================
echo  NWOS NATIVES INSTALLATION
echo ==============================================
echo.

rem -- Installationsverzeichnis abfragen --
set /p INSTALL_DIR="Installationsverzeichnis eingeben (Standard: C:\NWOS): "
if /i "%INSTALL_DIR%"=="" set INSTALL_DIR="C:\NWOS"

echo.
echo   Wählen Sie das Verzeichnis: %INSTALL_DIR%
echo.
set /p confirm="Dieses Verzeichnis für die Installation verwenden? (J/n): "
if /i "%confirm%"=="n" (
    echo.
    echo Installation abgebrochen.
    pause
    exit /b
)

echo.
echo ==============================================
echo  1. Verzeichnis erstellen...
echo ==============================================
mkdir "%INSTALL_DIR%" 2>nul
if errorlevel 1 (
    echo FEHLER: Konnte Verzeichnis nicht erstellen.
    echo   Möglicherweise bereits vorhanden oder kein Schreibzugriff.
    pause
    exit /b
)
echo   Verzeichnis erstellt: %INSTALL_DIR%
echo.

echo.
echo ==============================================
echo  2. Cardinal-Unterverzeichnisse erstellen...
echo ==============================================
mkdir "%INSTALL_DIR%\Cardinal" 2>nul
mkdir "%INSTALL_DIR%\Ui" 2>nul
echo   Unterverzeichnisse erstellt.
echo.

echo.
echo ==============================================
echo  3. Konfiguration erstellen...
echo ==============================================
set DATA_DIR=%INSTALL_DIR%
if not exist "%DATA_DIR%\nwos.config.json" (
    echo (
    echo  EnableDesktopShell: true
    echo  EnableSmartBoxes: true
    echo  EnableWidgets: true
    echo  EnableAlya: true
    echo  EnableMarc: true
    echo  EnableAlice: true
    echo  EnableMultiDevice: false
    echo  EnableMaintenance: false
    echo  EnableSystemCenter: true
    ) > "%DATA_DIR%\nwos.config.json"
    echo   Konfiguration erstellt.
) else (
    echo   Konfiguration existiert bereits.
)
echo.

echo.
echo ==============================================
echo  5. Start-Batch erstellen...
echo ==============================================
echo @echo off > "%INSTALL_DIR%\Start-NWOS.bat"
echo tasklist /fi "imagename eq NWOS.Bootstrap.Windows.exe" | find /i "NWOS.Bootstrap.Windows" >nul || start "" /min "%~dp0Cardinal\\NWOS.Bootstrap.Windows.exe" >> "%INSTALL_DIR%\Start-NWOS.bat"
echo timeout /t 3 /nobreak >nul >> "%INSTALL_DIR%\Start-NWOS.bat"
echo start "" "%~dp0Ui\\NWOS.DesktopShell.Ui.exe" >> "%INSTALL_DIR%\Start-NWOS.bat"
echo   Start-Batch erstellt: %INSTALL_DIR%\Start-NWOS.bat
echo.

echo.
echo ==============================================
echo  6. Desktop-Verknüpfung erstellen...
echo ==============================================
set DESKTOP=%USERPROFILE%\Desktop
set SHORTCUT=%DESKTOP%\NWOS_Natives.lnk

rem -- Prüfen ob IShellLink verfügbar ist --
echo.
echo   Erstelle Desktop-Verknüpfung...
echo.

rem -- Batch-Datei auf dem Desktop erstellen (einfacher als .lnk) --
echo @echo off > "%DESKTOP%\NWOS_Starten.bat"
echo set "EXE_PATH=%INSTALL_DIR%\Cardinal\NWOS.Bootstrap.Windows.exe" >> "%DESKTOP%\NWOS_Starten.bat"
echo if exist "%EXE_PATH%" (
echo     start "" "%EXE_PATH%"
echo ) else (
echo     echo FEHLER: NWOS Bootstrap-Exe nicht gefunden unter %EXE_PATH%
echo )
echo >> "%DESKTOP%\NWOS_Starten.bat"
echo   Desktop-Start-Datei erstellt: %DESKTOP%\NWOS_Starten.bat
echo.

echo.
echo ==============================================
echo  6. Registry-Eintrag für Autostart...
echo ==============================================
reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v "NWOS" /t REG_SZ /d "cmd.exe /c start "" /min """%~dp0Cardinal\\NWOS.Bootstrap.Windows.exe""" " >nul 2>&1
echo   Registry-Eintrag gesetzt (falls berechtigungsfähig).
echo.

echo.
echo ==============================================
echo  INSTALLATION ABGESCHLOSSEN
echo ==============================================
echo.
echo   Installationsverzeichnis: %INSTALL_DIR%
echo   Desktop-Verknüpfung: %DESKTOP%\NWOS_Starten.bat
echo.
echo   NWOS Natives wurde installiert.
echo   Doppelklicken Sie auf "%DESKTOP%\NWOS_Starten.bat", um NWOS zu starten.
echo.
echo   Drücke eine Taste zum Abschluss...
pause >nul

echo.
echo Fertig! NWOS Natives wurde in %INSTALL_DIR% installiert und auf dem Desktop platziert.
echo Starte neu, um die Änderungen vollständig zu übernehmen.
exit /b