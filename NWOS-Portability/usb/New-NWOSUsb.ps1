#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$WindowsIso,
    [Parameter(Mandatory = $true)][string]$UsbDrive,
    [string]$SetupExe,
    [string]$ConfigPath,
    [switch]$Force
)

$ErrorActionPreference = "Stop"
$scriptDirectory = $PSScriptRoot

function Assert-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw "Dieses Skript benoetigt Administratorrechte (USB-Stick formatieren, ISO einbinden)."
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

function ConvertTo-XmlText {
    param([AllowEmptyString()][string]$Text)
    return [System.Security.SecurityElement]::Escape($Text)
}

function Find-NwosSetupExecutable {
    param([Parameter(Mandatory = $true)][string]$ScriptDirectory)
    if (-not [string]::IsNullOrWhiteSpace($SetupExe)) {
        $resolved = (Resolve-Path -LiteralPath $SetupExe).Path
        if (-not (Test-Path -LiteralPath $resolved -PathType Leaf)) {
            throw "Setup.exe nicht gefunden: $SetupExe"
        }
        return $resolved
    }

    $repositoryRoot = Split-Path -Parent (Split-Path -Parent $ScriptDirectory)
    $candidates = @(
        (Join-Path $ScriptDirectory "Setup.exe"),
        (Join-Path $ScriptDirectory "NWOS-Setup.exe"),
        (Join-Path $repositoryRoot "Setup.exe"),
        (Join-Path $repositoryRoot "NWOS-Setup.exe")
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }

    throw "Setup.exe bzw. NWOS-Setup.exe nicht gefunden. Bitte -SetupExe angeben oder im Projektordner bereitstellen."
}

function New-AutoUnattendXml {
    param(
        [Parameter(Mandatory = $true)][string]$TemplatePath,
        [Parameter(Mandatory = $true)]$Config,
        [Parameter(Mandatory = $true)][string]$OutputPath
    )
    $windowsUser = [string](Get-JsonValue -Object $Config -Name "WindowsUser" -DefaultValue "NWOS")
    if ($windowsUser -notmatch "^[A-Za-z0-9._-]{1,20}$") {
        throw "WindowsUser ist ungueltig (1-20 Zeichen: Buchstaben, Zahlen, . _ -)."
    }
    $windowsPassword = [string](Get-JsonValue -Object $Config -Name "WindowsPassword" -DefaultValue "")
    if ([string]::IsNullOrEmpty($windowsPassword)) {
        throw "WindowsPassword darf nicht leer sein."
    }
    $imageIndex = [int](Get-JsonValue -Object $Config -Name "WindowsImageIndex" -DefaultValue 1)
    if ($imageIndex -lt 1) {
        throw "WindowsImageIndex muss mindestens 1 sein."
    }
    $diskNumber = [int](Get-JsonValue -Object $Config -Name "DiskNumber" -DefaultValue 0)
    if ($diskNumber -lt 0) {
        throw "DiskNumber darf nicht negativ sein."
    }
    $autoLogonCount = [int](Get-JsonValue -Object $Config -Name "AutoLogonCount" -DefaultValue 999)
    if ($autoLogonCount -lt 1 -or $autoLogonCount -gt 999) {
        throw "AutoLogonCount muss zwischen 1 und 999 liegen."
    }

    # Der Befehl wird als Base64-kodiertes PowerShell-Skript eingebettet, damit
    # keine Anfuehrungszeichen- oder Pfadprobleme mit dem Laufwerksbuchstaben
    # des USB-Sticks entstehen.
    $firstLogonScript = @"
`$ErrorActionPreference = 'Stop'
`$installer = Get-PSDrive -PSProvider FileSystem |
    ForEach-Object { Join-Path `$_.Root 'NWOS-USB\Install-NWOS-FromUSB.ps1' } |
    Where-Object { Test-Path -LiteralPath `$_ -PathType Leaf } |
    Select-Object -First 1
if (-not `$installer) { throw 'NWOS-USB-Installer wurde auf keinem Laufwerk gefunden.' }
& `$installer
"@
    $encodedCommand = [Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes($firstLogonScript))
    $firstLogonCommand = "powershell.exe -NoProfile -ExecutionPolicy Bypass -EncodedCommand $encodedCommand"

    $xml = Get-Content -LiteralPath $TemplatePath -Raw -Encoding UTF8
    $xml = $xml.Replace("{{WINDOWS_USER}}", (ConvertTo-XmlText $windowsUser))
    $xml = $xml.Replace("{{WINDOWS_PASSWORD}}", (ConvertTo-XmlText $windowsPassword))
    $xml = $xml.Replace("{{IMAGE_INDEX}}", [string]$imageIndex)
    $xml = $xml.Replace("{{DISK_NUMBER}}", [string]$diskNumber)
    $xml = $xml.Replace("{{AUTOLOGON_COUNT}}", [string]$autoLogonCount)
    $xml = $xml.Replace("{{FIRST_LOGON_COMMAND}}", (ConvertTo-XmlText $firstLogonCommand))

    try {
        [xml]$parsed = $xml
    }
    catch {
        throw "Erzeugte autounattend.xml ist kein gueltiges XML: $($_.Exception.Message)"
    }

    [System.IO.File]::WriteAllText($OutputPath, $xml, (New-Object System.Text.UTF8Encoding($false)))
    return $parsed
}

$isoImage = $null
try {
    Assert-Administrator

    if (-not (Test-Path -LiteralPath $WindowsIso -PathType Leaf)) {
        throw "Windows-ISO nicht gefunden: $WindowsIso"
    }
    if (-not (Test-Path -LiteralPath $scriptDirectory -PathType Container)) {
        throw "USB-Skriptordner nicht gefunden: $scriptDirectory"
    }

    if ([string]::IsNullOrWhiteSpace($ConfigPath)) {
        $ConfigPath = Join-Path $scriptDirectory "NWOS-USB.json"
    }
    if (-not (Test-Path -LiteralPath $ConfigPath -PathType Leaf)) {
        throw "Konfigurationsdatei nicht gefunden: $ConfigPath"
    }
    $config = Get-Content -LiteralPath $ConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json

    $driveLetter = ($UsbDrive.Trim().TrimEnd("\") -replace ":$", "")
    if ($driveLetter -notmatch "^[A-Za-z]$") {
        throw "UsbDrive muss ein Laufwerksbuchstabe sein, z. B. E: oder E."
    }
    $driveLetter = $driveLetter.ToUpperInvariant()
    $systemDrive = $env:SystemDrive.TrimEnd(":").ToUpperInvariant()
    if ($driveLetter -eq $systemDrive) {
        throw "Das Systemlaufwerk $driveLetter`: darf nicht formatiert werden."
    }

    $partition = Get-Partition -DriveLetter $driveLetter -ErrorAction Stop
    $disk = $partition | Get-Disk
    if ($disk.IsSystem -or $disk.IsBoot) {
        throw "Datentraeger $($disk.Number) ist ein System- oder Boot-Datentraeger und darf nicht formatiert werden."
    }
    if ($disk.BusType -ne "USB" -and -not $Force) {
        throw "Ziel $driveLetter`: ist laut Windows kein USB-Datentraeger (BusType=$($disk.BusType)). Mit -Force erzwingen."
    }
    $sizeGb = [math]::Round($disk.Size / 1GB, 1)
    if ($disk.Size -gt 32GB) {
        throw "Der USB-Stick ist mit $sizeGb GB groesser als 32 GB. FAT32 fuer UEFI-Boot wird nur bis 32 GB unterstuetzt; bitte einen 16- oder 32-GB-Stick verwenden."
    }

    if (-not $Force) {
        Write-Host "ACHTUNG: USB-Laufwerk $driveLetter`: ($sizeGb GB) wird KOMPLETT GELOESCHT." -ForegroundColor Yellow
        $answer = Read-Host "Zum Fortfahren exakt LOESCHEN eingeben"
        if ($answer -cne "LOESCHEN") {
            throw "Abgebrochen - keine Aenderung am USB-Stick."
        }
    }

    $setupPath = Find-NwosSetupExecutable -ScriptDirectory $scriptDirectory
    $targetRoot = "$driveLetter`:\"

    Write-Host "Formatiere $driveLetter`: als FAT32 (Label NWOSUSB) ..."
    Format-Volume -DriveLetter $driveLetter -FileSystem FAT32 -NewFileSystemLabel "NWOSUSB" -Confirm:$false -Force | Out-Null

    Write-Host "Binde Windows-ISO ein ..."
    $isoImage = Mount-DiskImage -ImagePath (Resolve-Path -LiteralPath $WindowsIso).Path -PassThru
    $isoVolume = Get-DiskImage -ImagePath (Resolve-Path -LiteralPath $WindowsIso).Path | Get-Volume
    if (-not $isoVolume -or -not $isoVolume.DriveLetter) {
        throw "Windows-ISO konnte nicht als Laufwerk eingebunden werden."
    }
    $sourceRoot = "$($isoVolume.DriveLetter):\"

    Write-Host "Kopiere Windows-Setup-Dateien auf den USB-Stick ..."
    & robocopy.exe $sourceRoot $targetRoot /E /XF install.wim install.esd autounattend.xml /NFL /NDL /NJH /NJS /NP /R:2 /W:2 | Out-Null
    if ($LASTEXITCODE -ge 8) {
        throw "Kopieren der Windows-ISO ist fehlgeschlagen (robocopy Exitcode $LASTEXITCODE)."
    }

    $targetSources = Join-Path $targetRoot "sources"
    New-Item -ItemType Directory -Force -Path $targetSources | Out-Null
    $sourceWim = Join-Path $sourceRoot "sources\install.wim"
    $sourceEsd = Join-Path $sourceRoot "sources\install.esd"
    if (Test-Path -LiteralPath $sourceWim -PathType Leaf) {
        if ((Get-Item -LiteralPath $sourceWim).Length -gt 4GB) {
            Write-Host "install.wim ist groesser als 4 GB und wird fuer FAT32 in SWM-Teile zerlegt ..."
            $dism = Join-Path $env:SystemRoot "System32\dism.exe"
            $swmPattern = Join-Path $targetSources "install.swm"
            & $dism /English /Split-Image "/ImageFile:$sourceWim" "/SWMFile:$swmPattern" /FileSize:3800 /CheckIntegrity
            if ($LASTEXITCODE -ne 0) {
                throw "dism /Split-Image ist fehlgeschlagen (Exitcode $LASTEXITCODE)."
            }
        }
        else {
            Copy-Item -LiteralPath $sourceWim -Destination (Join-Path $targetSources "install.wim") -Force
        }
    }
    elseif (Test-Path -LiteralPath $sourceEsd -PathType Leaf) {
        if ((Get-Item -LiteralPath $sourceEsd).Length -gt 4GB) {
            throw "install.esd ist groesser als 4 GB und kann nicht nach FAT32 kopiert werden. Bitte eine Windows-ISO mit install.wim verwenden."
        }
        Copy-Item -LiteralPath $sourceEsd -Destination (Join-Path $targetSources "install.esd") -Force
    }
    else {
        throw "Die Windows-ISO enthaelt weder sources\install.wim noch sources\install.esd."
    }

    Write-Host "Kopiere NWOS-Dateien auf den USB-Stick ..."
    $usbContent = Join-Path $targetRoot "NWOS-USB"
    New-Item -ItemType Directory -Force -Path $usbContent | Out-Null
    foreach ($file in @("Install-NWOS-FromUSB.ps1", "Install-NWOS.cmd", "autounattend.template.xml")) {
        Copy-Item -LiteralPath (Join-Path $scriptDirectory $file) -Destination (Join-Path $usbContent $file) -Force
    }
    Copy-Item -LiteralPath $ConfigPath -Destination (Join-Path $usbContent "NWOS-USB.json") -Force
    Copy-Item -LiteralPath (Join-Path $scriptDirectory "Install-NWOS.cmd") -Destination (Join-Path $targetRoot "Install-NWOS.cmd") -Force
    Copy-Item -LiteralPath $setupPath -Destination (Join-Path $usbContent "Setup.exe") -Force

    Write-Host "Erzeuge autounattend.xml ..."
    $templatePath = Join-Path $scriptDirectory "autounattend.template.xml"
    New-AutoUnattendXml -TemplatePath $templatePath -Config $config -OutputPath (Join-Path $targetRoot "autounattend.xml") | Out-Null

    Write-Host ""
    Write-Host "Fertig. Der NWOS-USB-Stick ist bereit:" -ForegroundColor Green
    Write-Host "  - UEFI-Boot: PC vom USB-Stick starten -> Windows wird unbeaufsichtigt installiert"
    Write-Host "  - Danach installiert der Stick NWOS automatisch und startet (je nach NWOS-USB.json) in NWOS"
    Write-Host "  - Bereits vorhandenes Windows: Install-NWOS.cmd auf dem Stick ausfuehren"
    Write-Host "  - Notfall: im NWOS-Login 'Windows-Anmeldung wiederherstellen' oder restore-shell"
}
finally {
    if ($null -ne $isoImage) {
        try {
            Dismount-DiskImage -ImagePath (Resolve-Path -LiteralPath $WindowsIso).Path -ErrorAction SilentlyContinue | Out-Null
        }
        catch {
        }
    }
}
