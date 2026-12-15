<#
.SYNOPSIS
    Installiert und aktiviert NWOS (NightWing Operating System) fuer den aktuellen Windows-Benutzer.

.DESCRIPTION
    Baut NWOS aus dem Quellcode neben diesem Skript (NWOS.sln), installiert es nach
    %LOCALAPPDATA%\Programs\NWOS, legt eine Konfiguration an, erstellt Verknuepfungen
    (Desktop + Startmenue), richtet optional den Autostart ein und startet NWOS.

    Bewusst NICHT automatisch: die Registrierung als Windows-Shell (ersetzt beim Login
    den normalen Desktop). Das passiert nur auf ausdruecklichen Wunsch (-OfferShellRegistration)
    und mit getippter Bestaetigung. Es sind keine Administratorrechte noetig.

.PARAMETER InstallDir
    Zielordner (Standard: %LOCALAPPDATA%\Programs\NWOS).
.PARAMETER NoAutostart
    Kein Autostart-Eintrag.
.PARAMETER NoLaunch
    NWOS nach der Installation nicht starten.
.PARAMETER Quiet
    Keine Rueckfragen, alle Standardwerte verwenden (alle Module aktiv, Autostart an).
.PARAMETER RunTests
    Vor der Installation 'dotnet test' ausfuehren und bei Fehlern abbrechen.
.PARAMETER OfferShellRegistration
    Am Ende anbieten, NWOS als Windows-Shell zu registrieren (mit getippter Bestaetigung).
#>
[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\NWOS'),
    [switch]$NoAutostart,
    [switch]$NoLaunch,
    [switch]$Quiet,
    [switch]$RunTests,
    [switch]$OfferShellRegistration,
    [string]$VersionCommit
)

$ErrorActionPreference = 'Stop'
$SourceRoot = $PSScriptRoot
$DataDir = Join-Path $env:LOCALAPPDATA 'NWOS'
$AutoUpdateDisabledPath = Join-Path $DataDir 'autoupdate.disabled'
$NwosVersion = 'VPT3 3.5.1.2'
$VersionFilePath = Join-Path $SourceRoot 'version.txt'
if (Test-Path -LiteralPath $VersionFilePath) {
    $candidateVersion = ([System.IO.File]::ReadAllText($VersionFilePath)).Trim()
    if (-not [string]::IsNullOrWhiteSpace($candidateVersion)) {
        $NwosVersion = $candidateVersion
    }
}

function Write-Step([string]$Text) { Write-Host ""; Write-Host "==> $Text" -ForegroundColor Cyan }

function Ask-YesNo([string]$Question, [bool]$Default = $true) {
    if ($Quiet) { return $Default }
    $suffix = if ($Default) { '[J/n]' } else { '[j/N]' }
    $answer = Read-Host "$Question $suffix"
    if ([string]::IsNullOrWhiteSpace($answer)) { return $Default }
    return ($answer.Trim().ToLower() -in @('j', 'ja', 'y', 'yes'))
}

function Test-DotnetSdk {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { return $false }
    $majors = & dotnet --list-sdks 2>$null | ForEach-Object { [int](($_ -split '\.')[0]) }
    return [bool]($majors | Where-Object { $_ -ge 8 })
}

function Stop-InstalledNwosProcesses {
    $processesToStop = @(
        @{ Name = 'NWOS.AutoUpdate'; Directory = (Join-Path $InstallDir 'AutoUpdate') },
        @{ Name = 'NWOS.Bootstrap.Windows'; Directory = $InstallDir },
        @{ Name = 'NWOS.DesktopShell.Ui'; Directory = $InstallDir }
    )

    foreach ($entry in $processesToStop) {
        $expectedDirectory = [IO.Path]::GetFullPath($entry.Directory).TrimEnd('\') + '\'
        Get-Process -Name $entry.Name -ErrorAction SilentlyContinue | ForEach-Object {
            $process = $_
            $processPath = $null
            try { $processPath = $process.Path } catch { }

            if (-not [string]::IsNullOrWhiteSpace($processPath) -and
                [IO.Path]::GetFullPath($processPath).StartsWith(
                    $expectedDirectory,
                    [StringComparison]::OrdinalIgnoreCase)) {
                Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
                try { $process.WaitForExit(5000) } catch { }
            }
        }
    }
}

function Remove-PublishOutput([string]$OutputDir) {
    $fullOutputDir = [IO.Path]::GetFullPath($OutputDir)
    $installRoot = [IO.Path]::GetFullPath($InstallDir).TrimEnd('\') + '\'
    if (-not $fullOutputDir.StartsWith($installRoot, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Ausgabepfad liegt ausserhalb des Installationsordners und wird nicht geloescht: $fullOutputDir"
    }

    for ($attempt = 1; $attempt -le 5; $attempt++) {
        try {
            if (Test-Path -LiteralPath $fullOutputDir) {
                Remove-Item -LiteralPath $fullOutputDir -Recurse -Force -ErrorAction Stop
            }
            return
        } catch {
            if ($attempt -eq 5) {
                throw "Installationsdateien in '$fullOutputDir' sind weiterhin gesperrt. Bitte NWOS schliessen und den Installer erneut starten. Letzter Fehler: $($_.Exception.Message)"
            }

            Stop-InstalledNwosProcesses
            Start-Sleep -Milliseconds 700
        }
    }
}

function Publish-Project([string]$Project, [string]$OutputDir) {
    Write-Host "  Baue $Project ..."
    Remove-PublishOutput $OutputDir
    $buildId = [guid]::NewGuid().ToString('N')
    $intermediateRoot = Join-Path $env:TEMP "NWOS\Build\$buildId"
    try {
        & dotnet publish (Join-Path $SourceRoot $Project) -c Release -o $OutputDir --nologo -v quiet "-p:NWOS_IntermediateRoot=$intermediateRoot"
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish ist fuer '$Project' fehlgeschlagen (Exit-Code $LASTEXITCODE)." }
    } finally {
        if (Test-Path $intermediateRoot) {
            try {
                Remove-Item -Recurse -Force $intermediateRoot
            } catch {
                Write-Warning "Zwischenordner konnte nicht entfernt werden: $intermediateRoot ($($_.Exception.Message))"
            }
        }
    }
}

function Find-InstalledOllama {
    $command = Get-Command ollama -ErrorAction SilentlyContinue
    if ($command -and -not [string]::IsNullOrWhiteSpace($command.Source) -and (Test-Path -LiteralPath $command.Source)) {
        return $command.Source
    }

    $roots = New-Object System.Collections.Generic.List[string]
    if (-not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
        $roots.Add((Join-Path $env:LOCALAPPDATA 'Programs\Ollama'))
    }
    if (-not [string]::IsNullOrWhiteSpace($env:ProgramFiles)) {
        $roots.Add((Join-Path $env:ProgramFiles 'Ollama'))
    }
    $programFilesX86 = [Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    if (-not [string]::IsNullOrWhiteSpace($programFilesX86)) {
        $roots.Add((Join-Path $programFilesX86 'Ollama'))
    }

    foreach ($root in $roots) {
        $candidate = Join-Path $root 'ollama.exe'
        if (Test-Path -LiteralPath $candidate) {
            return $candidate
        }
    }
    return $null
}

function Test-OllamaApi {
    try {
        $request = [System.Net.HttpWebRequest]::Create('http://127.0.0.1:11434/api/version')
        $request.Proxy = New-Object System.Net.WebProxy
        $request.Timeout = 3000
        $request.ReadWriteTimeout = 3000
        $response = $request.GetResponse()
        try { return ([int]$response.StatusCode -eq 200) } finally { $response.Close() }
    } catch {
        return $false
    }
}

function Start-InstalledOllama([string]$OllamaPath) {
    if (Test-OllamaApi) { return }

    Write-Host '  Starte die vorhandene Ollama-Installation ...'
    $null = Start-Process -FilePath $OllamaPath -ArgumentList 'serve' -WindowStyle Hidden
    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline) {
        if (Test-OllamaApi) { return }
        Start-Sleep -Seconds 2
    }
    Write-Warning 'Ollama wurde erkannt, der Dienst antwortet aber noch nicht unter http://127.0.0.1:11434. Die NWOS-Instanz ist trotzdem auf lokale KI eingestellt.'
}

function Enable-ExistingOllamaForInstance {
    $ollama = Find-InstalledOllama
    if (-not $ollama) {
        Write-Host '  Ollama ist nicht installiert. Es wird kein Ollama-Download gestartet.'
        return $false
    }

    Write-Host "  Ollama ist bereits installiert: $ollama"
    Write-Host '  Der Ollama-Download wird uebersprungen. Ollama wird fuer diese NWOS-Instanz aktiviert.'
    try {
        [Environment]::SetEnvironmentVariable('NWOS_AI_PROVIDER', 'local', 'User')
        [Environment]::SetEnvironmentVariable('NWOS_LOCAL_AI_MODEL', 'llama3.2', 'User')
    } catch {
        Write-Warning "Die Benutzerumgebung konnte nicht gesetzt werden: $($_.Exception.Message). Start-NWOS.bat aktiviert Ollama trotzdem fuer diese Instanz."
    }
    $env:NWOS_AI_PROVIDER = 'local'
    $env:NWOS_LOCAL_AI_MODEL = 'llama3.2'
    try { Start-InstalledOllama $ollama } catch {
        Write-Warning "Ollama konnte nicht gestartet werden: $($_.Exception.Message)"
    }
    return $true
}

function New-Shortcut([string]$Path, [string]$Target, [string]$WorkDir, [string]$Description) {
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($Path)
    $shortcut.TargetPath = $Target
    $shortcut.WorkingDirectory = $WorkDir
    $shortcut.Description = $Description
    $shortcut.WindowStyle = 7   # minimiert (das Konsolenfenster des Kerns soll nicht stoeren)
    $shortcut.Save()
}

Write-Host "NWOS Installer" -ForegroundColor Green
Write-Host "Quelle : $SourceRoot"
Write-Host "Ziel   : $InstallDir"
Write-Host "Daten  : $DataDir"

# --- 1. Voraussetzungen ----------------------------------------------------------
Write-Step 'Pruefe Voraussetzungen'
if ($env:OS -ne 'Windows_NT') { throw 'NWOS ist ein Windows-Programm - dieser Installer laeuft nur unter Windows.' }
if (-not (Test-Path (Join-Path $SourceRoot 'NWOS.sln'))) {
    throw "NWOS.sln wurde neben dem Installer nicht gefunden. Bitte das komplette entpackte Projekt verwenden (Ordner: $SourceRoot)."
}

if (-not (Test-DotnetSdk)) {
    Write-Host '.NET SDK 8 (oder neuer) wurde nicht gefunden.' -ForegroundColor Yellow
    if (Get-Command winget -ErrorAction SilentlyContinue) {
        if (Ask-YesNo 'Jetzt per winget installieren (Microsoft.DotNet.SDK.8)?') {
            & winget install --id Microsoft.DotNet.SDK.8 -e --accept-source-agreements --accept-package-agreements
            # PATH der laufenden Sitzung auffrischen
            $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
        }
    }
    if (-not (Test-DotnetSdk)) {
        throw 'Ohne .NET SDK 8 kann NWOS nicht gebaut werden. Bitte von https://dotnet.microsoft.com/download/dotnet/8.0 installieren und den Installer erneut starten.'
    }
}
Write-Host '  .NET SDK gefunden.'

# --- 2. Optional: Tests ------------------------------------------------------------
if ($RunTests) {
    Write-Step 'Fuehre Tests aus'
    & dotnet test (Join-Path $SourceRoot 'NWOS.sln') --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'Tests sind fehlgeschlagen - Installation abgebrochen.' }
}

# --- 3. Laufende Instanz beenden (Update) -------------------------------------------
Write-Step 'Beende ggf. laufende NWOS-Prozesse'
Stop-InstalledNwosProcesses
Start-Sleep -Milliseconds 700

# --- 4. Bauen und installieren -------------------------------------------------------
Write-Step 'Baue und installiere NWOS (kann einige Minuten dauern)'
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
Publish-Project 'src\NWOS.Bootstrap.Windows\NWOS.Bootstrap.Windows.csproj' (Join-Path $InstallDir 'Cardinal')
Publish-Project 'src\NWOS.DesktopShell.Ui\NWOS.DesktopShell.Ui.csproj' (Join-Path $InstallDir 'Ui')
Publish-Project 'AutoUpdate\NWOS.AutoUpdate.csproj' (Join-Path $InstallDir 'AutoUpdate')

New-Item -ItemType Directory -Force -Path $DataDir | Out-Null
$versionEncoding = New-Object System.Text.UTF8Encoding($false)
foreach ($versionTarget in @(
    (Join-Path $InstallDir 'version.txt'),
    (Join-Path $InstallDir 'Ui\version.txt'),
    (Join-Path $DataDir 'version.txt')
)) {
    [System.IO.File]::WriteAllText($versionTarget, $NwosVersion + "`r`n", $versionEncoding)
}
[System.IO.File]::WriteAllText((Join-Path $DataDir 'update-source-repo.txt'), $SourceRoot, $versionEncoding)
Write-Host "  Lokale Version gespeichert: $NwosVersion"

# --- 5. Konfiguration ------------------------------------------------------------------
Write-Step 'Konfiguration'
$configPath = Join-Path $DataDir 'nwos.config.json'
if (Test-Path $configPath) {
    Write-Host "  Bestehende Konfiguration bleibt erhalten: $configPath"
} else {
    $cfg = [ordered]@{
        EnableDesktopShell     = $true
        EnableSmartBoxes       = $true
        EnableWidgets          = $true
        EnableAlya             = $true
        EnableMarc             = $true
        EnableAlice            = $true
        EnableMultiDevice      = $false   # noch nicht implementiert
        EnableMaintenance      = $false   # noch nicht implementiert
        EnableSystemCenter     = $true
        MaintenanceWindowStart = $null
        MaintenanceWindowEnd   = $null
    }

    if (-not (Ask-YesNo 'Alle Module aktivieren (Desktop-Shell, Widgets, Alice, Marc, Alya, System Center)?')) {
        $cfg.EnableWidgets      = Ask-YesNo '  Widgets aktivieren?'
        $cfg.EnableAlice        = Ask-YesNo '  Alice (Sicherheit) aktivieren? (empfohlen)'
        $cfg.EnableMarc         = Ask-YesNo '  Marc (Arbeits-KI) aktivieren?'
        $cfg.EnableAlya         = Ask-YesNo '  Alya (Benutzer-KI) aktivieren?'
        $cfg.EnableSystemCenter = Ask-YesNo '  System Center aktivieren?'
    }

    New-Item -ItemType Directory -Force -Path $DataDir | Out-Null
    $json = $cfg | ConvertTo-Json
    [System.IO.File]::WriteAllText($configPath, $json, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "  Konfiguration geschrieben: $configPath"
}

if ([string]::IsNullOrWhiteSpace($VersionCommit) -and (Get-Command git -ErrorAction SilentlyContinue)) {
    $VersionCommit = (& git -C $SourceRoot rev-parse HEAD 2>$null).Trim()
}
$sourceBranch = $null
if (Get-Command git -ErrorAction SilentlyContinue) {
    $branchOutput = & git -C $SourceRoot branch --show-current 2>$null
    if ($LASTEXITCODE -eq 0) {
        $sourceBranch = [string]::Join('', $branchOutput).Trim()
    }
}
if (-not [string]::IsNullOrWhiteSpace($sourceBranch) -and $sourceBranch -ne 'main') {
    [System.IO.File]::WriteAllText($AutoUpdateDisabledPath, $sourceBranch, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "  Auto-Updates fuer lokalen Branch '$sourceBranch' deaktiviert."
} elseif (Test-Path -LiteralPath $AutoUpdateDisabledPath) {
    Remove-Item -LiteralPath $AutoUpdateDisabledPath -Force
}
if (-not [string]::IsNullOrWhiteSpace($VersionCommit)) {
    [System.IO.File]::WriteAllText((Join-Path $DataDir 'autoupdate.commit'), $VersionCommit.Trim(), (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "  Update-Version gespeichert: $($VersionCommit.Substring(0, [Math]::Min(12, $VersionCommit.Length)))"
}

# --- 6. Vorhandenes Ollama pruefen --------------------------------------------------------
Write-Step 'Pruefe, ob Ollama bereits installiert ist'
$activateExistingOllama = Enable-ExistingOllamaForInstance

# --- 7. Starter und Verknuepfungen -------------------------------------------------------
Write-Step 'Erstelle Starter und Verknuepfungen'
$launcher = Join-Path $InstallDir 'Start-NWOS.bat'
$launcherLines = @(
    '@echo off',
    'rem Prueft zuerst auf Updates und startet danach Cardinal und die Oberflaeche.'
)
if ($activateExistingOllama) {
    $launcherLines += 'set "NWOS_AI_PROVIDER=local"'
    $launcherLines += 'set "NWOS_LOCAL_AI_MODEL=llama3.2"'
}
$launcherLines += @(
    'if exist "%~dp0AutoUpdate\NWOS.AutoUpdate.exe" "%~dp0AutoUpdate\NWOS.AutoUpdate.exe"',
    'tasklist /fi "imagename eq NWOS.Bootstrap.Windows.exe" | find /i "NWOS.Bootstrap.Windows" >nul || start "" /min "%~dp0Cardinal\NWOS.Bootstrap.Windows.exe"',
    'timeout /t 3 /nobreak >nul',
    'start "" "%~dp0Ui\NWOS.DesktopShell.Ui.exe"'
)
$launcherLines | Set-Content -Path $launcher -Encoding ASCII

$desktopLink = Join-Path ([Environment]::GetFolderPath('Desktop')) 'NWOS.lnk'
$startMenuDir = Join-Path ([Environment]::GetFolderPath('Programs')) 'NWOS'
New-Item -ItemType Directory -Force -Path $startMenuDir | Out-Null
New-Shortcut $desktopLink $launcher $InstallDir 'NWOS starten'
New-Shortcut (Join-Path $startMenuDir 'NWOS.lnk') $launcher $InstallDir 'NWOS starten'
Write-Host '  Verknuepfungen: Desktop und Startmenue.'

# --- 8. Autostart ------------------------------------------------------------------------
if (-not $NoAutostart -and (Ask-YesNo 'NWOS-Kern (Cardinal, inkl. Alice-Schutz) bei der Anmeldung automatisch starten?')) {
    $runValue = 'cmd.exe /c start "" /min "' + $launcher + '"'
    Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'NWOS' -Value $runValue
    Write-Host '  Autostart eingerichtet (nur fuer diesen Benutzer).'
}

# --- 9. Deinstallations-Eintrag ------------------------------------------------------------
Write-Step 'Registriere Deinstallation (Windows-Einstellungen > Apps)'
Copy-Item (Join-Path $SourceRoot 'Uninstall-NWOS.ps1') (Join-Path $InstallDir 'Uninstall-NWOS.ps1') -Force
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\NWOS'
New-Item -Path $uninstallKey -Force | Out-Null
Set-ItemProperty -Path $uninstallKey -Name 'DisplayName' -Value 'NWOS - NightWing Operating System'
Set-ItemProperty -Path $uninstallKey -Name 'DisplayVersion' -Value $NwosVersion
Set-ItemProperty -Path $uninstallKey -Name 'Publisher' -Value 'NWOS'
Set-ItemProperty -Path $uninstallKey -Name 'InstallLocation' -Value $InstallDir
Set-ItemProperty -Path $uninstallKey -Name 'UninstallString' -Value ('powershell.exe -NoProfile -ExecutionPolicy Bypass -File "' + (Join-Path $InstallDir 'Uninstall-NWOS.ps1') + '"')
New-ItemProperty -Path $uninstallKey -Name 'NoModify' -Value 1 -PropertyType DWord -Force | Out-Null

# --- 10. Optional: Shell-Registrierung --------------------------------------------------------
if ($OfferShellRegistration) {
    Write-Step 'Optional: NWOS als Windows-Shell registrieren'
    Write-Host 'ACHTUNG: Ersetzt nach dem naechsten Login den normalen Windows-Desktop. Vorher in einer VM testen!' -ForegroundColor Yellow
    & (Join-Path $InstallDir 'Cardinal\NWOS.Bootstrap.Windows.exe') register-shell
}

# --- 11. Start ------------------------------------------------------------------------------------
Write-Step 'Fertig'
Write-Host "NWOS ist installiert in: $InstallDir" -ForegroundColor Green
Write-Host 'Start: Desktop-Verknuepfung "NWOS" oder Startmenue.'
Write-Host 'Deinstallieren: Windows-Einstellungen > Apps, oder NWOS-Uninstall.bat.'
Write-Host 'Als Windows-Shell registrieren (optional, nur nach Test in einer VM):'
Write-Host "  `"$InstallDir\Cardinal\NWOS.Bootstrap.Windows.exe`" register-shell"
Write-Host 'Zurueck zu explorer.exe (Notausgang):'
Write-Host "  `"$InstallDir\Cardinal\NWOS.Bootstrap.Windows.exe`" restore-shell"

if (-not $NoLaunch) {
    Write-Step 'Starte NWOS'
    Start-Process -FilePath $launcher -WorkingDirectory $InstallDir -WindowStyle Minimized
}
