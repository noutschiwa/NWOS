#Requires -Version 5.1
[CmdletBinding()]
param(
    [switch]$Unattended,
    [switch]$NoReboot,
    [string]$ConfigPath
)

$ErrorActionPreference = "Stop"
$scriptDirectory = Split-Path -Parent $MyInvocation.MyCommand.Path
if ([string]::IsNullOrWhiteSpace($ConfigPath)) {
    $ConfigPath = Join-Path $scriptDirectory "NWOS-USB.json"
}

$logDirectory = Join-Path $env:LOCALAPPDATA "NWOS"
New-Item -ItemType Directory -Force -Path $logDirectory | Out-Null
$logPath = Join-Path $logDirectory "usb-install.log"

function Write-Log {
    param([string]$Message)
    $line = "[{0}] {1}" -f (Get-Date -Format "yyyy-MM-dd HH:mm:ss"), $Message
    Write-Host $line
    try {
        Add-Content -LiteralPath $logPath -Value $line -Encoding UTF8
    }
    catch {
    }
}

function Get-JsonValue {
    param(
        [Parameter(Mandatory = $true)]$Object,
        [Parameter(Mandatory = $true)][string]$Name,
        $DefaultValue
    )
    $property = $Object.PSObject.Properties[$Name]
    if ($null -eq $property -or $null -eq $property.Value) {
        return $DefaultValue
    }

    return $property.Value
}

function Find-InstallerExecutable {
    param([Parameter(Mandatory = $true)][string]$StartDirectory)
    $candidates = @(
        (Join-Path $StartDirectory "Setup.exe"),
        (Join-Path $StartDirectory "NWOS-Setup.exe"),
        (Join-Path (Split-Path -Parent $StartDirectory) "Setup.exe"),
        (Join-Path (Split-Path -Parent $StartDirectory) "NWOS-Setup.exe")
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }

    return $null
}

function Show-Confirmation {
    param([string]$Message)
    try {
        Add-Type -AssemblyName System.Windows.Forms
        Add-Type -AssemblyName System.Drawing
        $result = [System.Windows.Forms.MessageBox]::Show(
            $Message,
            "NWOS Auto-Installer",
            [System.Windows.Forms.MessageBoxButtons]::YesNo,
            [System.Windows.Forms.MessageBoxIcon]::Warning,
            [System.Windows.Forms.MessageBoxDefaultButton]::Button2)
        return $result -eq [System.Windows.Forms.DialogResult]::Yes
    }
    catch {
        $answer = Read-Host "$Message [j/N]"
        return $answer -match "^(j|ja|y|yes)$"
    }
}

try {
    if (-not (Test-Path -LiteralPath $ConfigPath -PathType Leaf)) {
        throw "Konfigurationsdatei nicht gefunden: $ConfigPath"
    }

    $config = Get-Content -LiteralPath $ConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $loginMode = [string](Get-JsonValue -Object $config -Name "LoginMode" -DefaultValue "auto")
    $loginMode = $loginMode.Trim().ToLowerInvariant()
    if ($loginMode -notin @("auto", "password", "prompt")) {
        throw "Ungueltiger LoginMode '$loginMode'. Erlaubt: auto, password, prompt."
    }

    $email = [string](Get-JsonValue -Object $config -Name "NwosEmail" -DefaultValue "nwos@local.invalid")
    $nwosPassword = [string](Get-JsonValue -Object $config -Name "NwosPassword" -DefaultValue "")
    $enableBoot = [bool](Get-JsonValue -Object $config -Name "EnableBootWithNwos" -DefaultValue $true)
    $requireConfirmation = [bool](Get-JsonValue -Object $config -Name "RequireConfirmation" -DefaultValue $true)
    $rebootAfterInstall = [bool](Get-JsonValue -Object $config -Name "RebootAfterInstall" -DefaultValue $true)
    $installDirectory = [string](Get-JsonValue -Object $config -Name "InstallDir" -DefaultValue "")

    if ($loginMode -eq "password" -and $nwosPassword.Length -lt 8) {
        throw "LoginMode 'password' benoetigt ein NwosPassword mit mindestens 8 Zeichen."
    }

    if ($requireConfirmation -and -not $Unattended) {
        $bootHint = if ($enableBoot -and $loginMode -ne "prompt") {
            "Danach startet der PC automatisch in NWOS (Windows-Anmeldung bleibt als Notfallweg erhalten)."
        }
        else {
            "Boot with NWOS wird nicht automatisch aktiviert."
        }
        $message = "NWOS jetzt installieren?`n`n- Installation in das Benutzerprofil`n- Login-Modus: $loginMode`n- $bootHint`n`nMit 'Nein' wird nichts veraendert."
        if (-not (Show-Confirmation -Message $message)) {
            Write-Log "Installation vom Benutzer abgebrochen."
            exit 2
        }
    }

    Write-Log "Starte NWOS-Auto-Installation (LoginMode=$loginMode, EnableBootWithNwos=$enableBoot)."
    $setupExecutable = Find-InstallerExecutable -StartDirectory $scriptDirectory
    if (-not $setupExecutable) {
        throw "Setup.exe bzw. NWOS-Setup.exe wurde im USB-Ordner nicht gefunden."
    }

    if (-not [string]::IsNullOrWhiteSpace($installDirectory)) {
        $installDirectory = [Environment]::ExpandEnvironmentVariables($installDirectory)
    }

    $setupArguments = @("--no-launch", "--without-local-ai")
    if (-not [string]::IsNullOrWhiteSpace($installDirectory)) {
        $setupArguments = @("--install-dir", $installDirectory) + $setupArguments
    }

    Write-Log "Fuehre Setup aus: $setupExecutable $($setupArguments -join ' ')"
    & $setupExecutable @setupArguments
    $setupExitCode = $LASTEXITCODE
    if ($setupExitCode -ne 0) {
        throw "Setup.exe ist mit Exitcode $setupExitCode fehlgeschlagen."
    }

    if ([string]::IsNullOrWhiteSpace($installDirectory)) {
        $installDirectory = Join-Path $env:LOCALAPPDATA "Programs\NWOS"
    }

    $installDirectory = [System.IO.Path]::GetFullPath($installDirectory)
    $bootstrapExecutable = Join-Path $installDirectory "Application\NWOS.Bootstrap.Windows.exe"
    if (-not (Test-Path -LiteralPath $bootstrapExecutable -PathType Leaf)) {
        throw "NWOS.Bootstrap.Windows.exe wurde nach der Installation nicht gefunden: $bootstrapExecutable"
    }

    $bootstrapArguments = @("auto-configure", "--mode", $loginMode, "--email", $email, "--bootstrap-exe", $bootstrapExecutable)
    if (-not $enableBoot -or $loginMode -eq "prompt") {
        $bootstrapArguments += "--no-boot"
    }

    $previousSetupPassword = $env:NWOS_SETUP_PASSWORD
    try {
        if ($loginMode -eq "password") {
            $env:NWOS_SETUP_PASSWORD = $nwosPassword
        }
        else {
            Remove-Item Env:NWOS_SETUP_PASSWORD -ErrorAction SilentlyContinue
        }

        Write-Log "Konfiguriere NWOS-Login und Boot-Verhalten."
        & $bootstrapExecutable @bootstrapArguments
        $bootstrapExitCode = $LASTEXITCODE
        if ($bootstrapExitCode -ne 0) {
            throw "NWOS.Bootstrap.Windows.exe ist mit Exitcode $bootstrapExitCode fehlgeschlagen."
        }
    }
    finally {
        if ($null -ne $previousSetupPassword) {
            $env:NWOS_SETUP_PASSWORD = $previousSetupPassword
        }
        else {
            Remove-Item Env:NWOS_SETUP_PASSWORD -ErrorAction SilentlyContinue
        }
    }

    $bootWillStart = $enableBoot -and $loginMode -ne "prompt"
    if ($bootWillStart -and $rebootAfterInstall -and -not $NoReboot) {
        Write-Log "Installation abgeschlossen. Neustart in NWOS in 10 Sekunden."
        & shutdown.exe /r /t 10 /c "NWOS wurde installiert - Neustart in NWOS"
        exit 0
    }

    if ($bootWillStart) {
        Write-Log "Installation abgeschlossen. Neustart wurde uebersprungen; Boot with NWOS ist aktiv."
    }
    else {
        Write-Log "Installation abgeschlossen. NWOS wird gestartet (Boot with NWOS nicht automatisch aktiv)."
        $launcher = Join-Path $installDirectory "Start-NWOS.bat"
        if (Test-Path -LiteralPath $launcher -PathType Leaf) {
            Start-Process -FilePath "cmd.exe" -ArgumentList @("/c", "`"$launcher`"") -WorkingDirectory $installDirectory
        }
    }

    exit 0
}
catch {
    Write-Log ("FEHLER: " + $_.Exception.Message)
    try {
        Add-Type -AssemblyName System.Windows.Forms
        [System.Windows.Forms.MessageBox]::Show(
            "NWOS-Installation fehlgeschlagen:`n`n" + $_.Exception.Message + "`n`nProtokoll: $logPath",
            "NWOS Auto-Installer",
            [System.Windows.Forms.MessageBoxButtons]::OK,
            [System.Windows.Forms.MessageBoxIcon]::Error) | Out-Null
    }
    catch {
    }
    exit 1
}
