# NWOS Auto-Installer fuer USB-Sticks

Dieser Ordner baut einen bootfaehigen UEFI-USB-Stick, der einen PC automatisch
einrichtet:

1. Windows wird unbeaufsichtigt ueber `autounattend.xml` installiert (der
   Datentraeger wird dabei komplett geloescht).
2. Nach der ersten Windows-Anmeldung startet automatisch
   `NWOS-USB\Install-NWOS-FromUSB.ps1` vom Stick.
3. Das Skript zeigt einmal eine Bestaetigung, installiert NWOS, richtet den
   vorab konfigurierten NWOS-Login ein und aktiviert optional **Boot with NWOS**.
4. Danach startet der PC neu und bootet direkt in NWOS.

**Wichtig:** NWOS ist aktuell eine Windows-Desktop-Shell. Auch wenn der PC
direkt in NWOS startet, laeuft im Hintergrund Windows (Kernel, Treiber,
WLAN). Ein eigenes BIOS/UEFI oder ein eigener Kernel ist nicht Teil dieses
Pakets. Die Windows-Anmeldung bleibt als Notfallweg erhalten.

## Voraussetzungen

- Windows 10 oder 11 (x64), 16- oder 32-GB-USB-Stick (FAT32, max. 32 GB).
- Eine Windows-ISO mit `sources\install.wim` (bei Windows-11-ISOs mit
  `install.esd` ueber 4 GB nicht geeignet; `install.wim` wird automatisch in
  `install.swm`-Teile zerlegt).
- `Setup.exe` bzw. `NWOS-Setup.exe` aus einem GitHub Release im Projektordner
  oder per `-SetupExe` angegeben.
- Administratorrechte zum Erstellen des Sticks.
- Der Ziel-PC muss vom USB-Stick booten koennen (UEFI, ggf. Secure Boot
  deaktivieren oder Stick als vertrauenswuerdiges Bootmedium zulassen).

## Stick erstellen

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File NWOS-Portability\usb\New-NWOSUsb.ps1 `
  -WindowsIso "D:\ISOs\Win11.iso" `
  -UsbDrive E: `
  -SetupExe .\Setup.exe
```

Das Skript formatiert den Stick nur nach Rueckfrage (`LOESCHEN` eintippen) bzw.
mit `-Force` ohne Rueckfrage. `-ConfigPath` waehlt eine eigene
`NWOS-USB.json`; standardmaessig wird die mitgelieferte Datei verwendet.

## Konfiguration `NWOS-USB.json`

| Feld | Bedeutung | Standard |
| --- | --- | --- |
| `LoginMode` | `auto` (Login without Password), `password` (NWOS-Passwort aus `NwosPassword`), `prompt` (Einrichtung beim ersten Start, Boot with NWOS bleibt aus) | `auto` |
| `NwosEmail` | E-Mail fuer die NWOS-Passwortwiederherstellung (wird auf dem Ziel-PC mit DPAPI geschuetzt gespeichert) | `nwos@local.invalid` |
| `NwosPassword` | Nur bei `LoginMode: password`, mindestens 8 Zeichen | leer |
| `EnableBootWithNwos` | Boot with NWOS nach der Installation aktivieren | `true` |
| `RequireConfirmation` | Einmalige Bestaetigung am Ziel-PC anzeigen; mit `-Unattended` ueberspringbar | `true` |
| `RebootAfterInstall` | Nach der Installation automatisch neu starten | `true` |
| `InstallDir` | Zielordner fuer NWOS; leer = `%LOCALAPPDATA%\Programs\NWOS` | leer |
| `WindowsUser` | Lokaler Windows-Benutzer, der automatisch angemeldet wird | `NWOS` |
| `WindowsPassword` | Windows-Passwort dieses Benutzers | `NWOS` |
| `WindowsImageIndex` | Index des Windows-Images in der ISO (`/IMAGE/INDEX`) | `1` |
| `DiskNumber` | Datentraeger, auf dem Windows installiert wird (0 = erste Festplatte) | `0` |
| `AutoLogonCount` | Wie oft Windows automatisch anmeldet (1-999) | `999` |

### Sicherheitshinweise

- **Der Stick enthaelt Zugangsdaten im Klartext**, wenn `NwosPassword` oder
  `WindowsPassword` gesetzt sind (Windows benoetigt das Passwort fuer
  `autounattend.xml` und AutoLogon). Den Stick nach der Installation
  sicher aufbewahren oder die Datei vorher anpassen.
- **`LoginMode: auto`** aktiviert Login without Password: Jeder, der den PC
  startet, gelangt ohne NWOS-Passwort auf den Desktop. Fuer Geraete mit
  mehreren Nutzern `LoginMode: password` verwenden.
- **`EnableBootWithNwos`** aendert die Windows-Shell des angemeldeten
  Benutzers. Der Windows-Anmeldebildschirm bleibt erreichbar; im NWOS-Login
  stellt **Windows-Anmeldung wiederherstellen** den Explorer wieder her.
- **`DiskNumber`** bestimmt, welche Festplatte `autounattend.xml` komplett
  loescht. Bei mehreren Datentraegern vorher pruefen, sonst gehen Daten
  verloren. Der Stick formatiert nur den USB-Stick selbst.
- Die automatische Windows-Installation ist nur fuer UEFI vorgesehen. Fuer
  Legacy-BIOS/CSM muss `autounattend.xml` (Partitionierung) und ggf. der
  Bootsektor angepasst werden.

## Ablauf auf dem Ziel-PC

1. Stick einstecken, PC starten, Bootmenue (meist F12/F11/ESC) und den
   USB-Stick im UEFI-Modus waehlen.
2. Windows Setup laeuft ohne Eingaben durch (Festplatte wird geloescht).
3. Nach der ersten Anmeldung erscheint die NWOS-Bestaetigung. Mit **Ja**
   werden NWOS installiert, Login/Boot konfiguriert und der PC neu gestartet.
4. Der PC startet in NWOS. Protokoll: `%LOCALAPPDATA%\NWOS\usb-install.log`.

## Bereits vorhandenes Windows (ohne Neuinstallation)

`Install-NWOS.cmd` auf dem Stick ausfuehren (z. B. per Doppelklick) oder:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File NWOS-USB\Install-NWOS-FromUSB.ps1
```

Damit wird nur NWOS installiert und konfiguriert; Windows und die Festplatte
bleiben unveraendert. Eine echte Autostart-Funktion fuer eingelegte USB-Sticks
ignoriert Windows 10/11 bei Wechseldatentraegern aus Sicherheitsgruenden
(`autorun.inf` wird nicht ausgefuehrt).

## Deinstallation / Wiederherstellung

- Im NWOS-Login: **Windows-Anmeldung wiederherstellen**.
- In einer Administrator-Eingabeaufforderung:
  `"%LOCALAPPDATA%\Programs\NWOS\Application\NWOS.Bootstrap.Windows.exe" restore-shell`
- NWOS deinstallieren: `NWOS-Setup.exe --uninstall` (Boot with NWOS vorher
  deaktivieren bzw. `restore-shell` ausfuehren).

## Grenzen

- Kein eigenes BIOS/UEFI, kein eigener Kernel und keine eigenen WLAN-Treiber.
- Windows 11 benoetigt je nach Hardware TPM 2.0/Secure Boot; die
  Hardwarepruefung wird nicht umgangen.
- `autounattend.xml` installiert das Windows-Image mit Index
  `WindowsImageIndex`; bei ISOs mit mehreren Editionen vorher pruefen
  (`dism /Get-WimInfo /WimFile:...`).
