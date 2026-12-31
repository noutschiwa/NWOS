# NWOS VPT4

NWOS ist das Projekt für ein zukünftiges Betriebssystem. **VPT** steht für *Versions-Prototyp*. Die aktuelle Version **VPT4** (1.4.1.1) ist eine Windows-Desktop-Oberfläche in Entwicklung und noch kein eigenständiges Betriebssystem.

## Neu in VPT4

- **Neue Grafik**: überarbeitete Logos, Hintergründe und Master-Button.
- **Ressourcen-Pack**: Bilder aus dem Ordner `CGUI` lassen sich in den NWOS-Einstellungen unter **Design** auswählen, z. B. als Desktop-Hintergrund. Neue Bilder werden über **Aktualisieren** erkannt.
- **Engine Connect**: Mehrere Geräte können zu einem Verbund zusammengeschaltet werden, um Leistung gemeinsam zu nutzen. Verbindung über WLAN oder USB.
- **Neue GUI und HUD**: überarbeitete Oberfläche und Anzeige.
- **Stabilerer Kern**: mehr Leistung und verbesserte Optimierung.
- **Erweiterte Einstellungen**: zusätzliche Optionen für Design, Verhalten und Boxen.
- **Geräteprofile**: Die Oberfläche erkennt Tablet, Laptop oder Handy-Bildschirm und passt sich an.

## Early Access

- **Safe Workspace für KI-Systeme**: Ein abgesicherter Arbeitsbereich, in dem neue KI-Funktionen getestet werden können, bevor sie allgemein verfügbar sind. Die Funktion ist derzeit nur im Early-Access-Test verfügbar.

## In Planung

- **Voice- und Device-Control**: Den PC per Sprache steuern oder von unterwegs per Handy.
- **Verbesserter Geräteschutz durch Alice**: Stärkerer Schutz vor Malware.
- **Weitere Einstellungen**
- **Erste Boot- und BIOS-Tests**

*Diese Punkte sind noch nicht umgesetzt und können sich ändern.*

## Installation

Die fertigen Windows-Programme stehen unter **GitHub Releases** (`https://github.com/noutschiwa/NWOS/releases`). Im Repository selbst liegen keine `.exe`-Dateien; sie werden von GitHub Actions gebaut und an Releases angehängt.

| Release-Datei | Zweck |
| --- | --- |
| `NWOS-Setup.exe` / `Setup.exe` | Vollständiger NWOS-Desktop mit Taskbar (benötigt kein separates .NET) |
| `NWOS-Portable-Desktop.exe` | Kompakte Python-Status-Oberfläche (optional) |

Alle Befehle im Download-Ordner ausführen, in dem `NWOS-Setup.exe` bzw. `Setup.exe` liegt. Die im Repository enthaltene `NWOS-Setup.bat` startet eine der beiden EXEs aus demselben Ordner. Voraussetzungen: Windows 10 oder 11 (x64); eine separate .NET-Installation ist nicht nötig. Benutzerdaten unter `%LOCALAPPDATA%\NWOS` bleiben bei der Deinstallation erhalten.

| Aufgabe | Befehl |
| --- | --- |
| Oberfläche installieren oder aktualisieren | `NWOS-Setup.exe` |
| NWOS starten | Desktop- oder Startmenü-Verknüpfung **NWOS** |
| Update prüfen | In NWOS: **Master-Button → Update** (lädt `Setup.exe` aus dem neuesten GitHub Release) |
| Deinstallieren | `NWOS-Setup.exe --uninstall` |
| Lokale KI mit Ollama einrichten | `NWOS-Setup.exe --with-local-ai` |
| Lokale KI überspringen | `NWOS-Setup.exe --without-local-ai` |

### Release und Build (GitHub)

- **Automatischer Build**: Der Workflow `.github/workflows/dotnet-desktop.yml` baut und testet die Solution. Bei Pushes auf `main` und manuellen Starts werden `Setup.exe`, `NWOS-Setup.exe` und `NWOS-Portable-Desktop.exe` zusätzlich als Workflow-Artefakt bereitgestellt.
- **Release erstellen**: Einen Tag im Format `VPT4-1.4.1.1` (bzw. der aktuellen Version) veröffentlichen, z. B. `git tag VPT4-1.4.1.1` und `git push origin VPT4-1.4.1.1`. Der Workflow baut die Installer und hängt sie an das GitHub Release mit demselben Namen an.
- **Keine EXEs im Git**: `Setup.exe`, `NWOS-Setup.exe` und `NWOS-Portable-Desktop.exe` stehen in `.gitignore`; sie werden als Release-Assets veröffentlicht und nicht ins Repository eingecheckt. Die 100-MB-Grenze pro Git-Datei wird dadurch nicht berührt.
- **Lokal bauen**: `build.bat` baut die Solution aus jedem Checkout. Für den Installer `powershell -NoProfile -ExecutionPolicy Bypass -File NWOS-Portability\python\Build-Setup.ps1 -Python python` ausführen; danach liegt `Setup.exe` im Projektordner.

## NWOS OS Prototype (Linux, Windows-kompatibel)

Unter `NWOS-OS/` liegt ein bootfaehiger Linux-Live-Prototyp (Debian 12) mit
NWOS-Startbildschirm, der ohne Windows startet, Linux-Programme nativ
ausfuehrt und Windows-Programme/-Spiele ueber Wine sowie Steam/Proton
unterstuetzt. Minecraft Java laeuft nativ ueber Prism Launcher und OpenJDK.

Der vorhandene Cardinal-Kern (`NWOS-Portability/python/nwos_portable`) laeuft
darin als Systemdienst `nwos-cardinal.service` und ist der NWOS-Systemkern:
Der Launcher steuert WLAN, App-/Spielstart, Energie und Systemstatus ueber
das authentifizierte Cardinal-Modul `nwos.os`; Alice/Alya/Marc bleiben als
Cardinal-Module verfuegbar.

- ISO bauen: GitHub-Actions-Job `os-iso` (Artefakt `NWOS-OS-ISO` bzw.
  Release-Asset `NWOS-OS.iso`) oder lokal auf Linux mit
  `sudo bash NWOS-OS/build-iso.sh`.
- Eigenes **NWOS Firmware Setup (UEFI)** unter `NWOS-OS/firmware/`:
  eigenstaendige UEFI-Anwendung mit BIOS-aehnlichem Setup-Menue,
  Auto-Start/Verzoegerung/Boot-Datei im UEFI-NVRAM und Boot-Auswahl; im
  UEFI-GRUB-Menue als **NWOS Firmware Setup (UEFI)** startbar.
- **NWOS Driver Setup** (`nwos-drivers.service` + Kachel **Treiber**):
  erkennt PCI-/USB-Hardware, laedt passende Linux-Kernel-Module per `modprobe`
  und meldet offene Geraete samt Firmware-Hinweis. Eigene Hardware-Treiber
  enthaelt NWOS nicht; Treiber und Firmware kommen vom Debian-Kernel.
- Details, Kompatibilitaet und Grenzen: `NWOS-OS/README.md`.

Hinweis: Der Prototyp nutzt den Linux-Kernel und Linux-Treiber. Das NWOS
Firmware Setup ist ein UEFI-Bootmanager/Setup und ersetzt weder das
Mainboard-BIOS/UEFI noch den Hardware-Kernel; Anti-Cheat-Spiele unter
Wine/Proton laufen oft nicht.

## USB-Auto-Installer

Fuer einen PC ohne eingerichtetes Windows gibt es unter `NWOS-Portability\usb\`
einen bootfaehigen UEFI-USB-Auto-Installer:

- `New-NWOSUsb.ps1` erstellt aus einer Windows-ISO, `Setup.exe` und
  `NWOS-USB.json` einen bootfaehigen Stick. Windows wird unbeaufsichtigt
  installiert (Datentraeger wird geloescht), danach installiert der Stick NWOS
  automatisch, richtet den vorab konfigurierten NWOS-Login ein und aktiviert
  optional Boot with NWOS.
- `Install-NWOS.cmd` auf dem Stick installiert NWOS auch auf einem bereits
  vorhandenen Windows, ohne die Festplatte anzufassen.
- Login-Modus (`auto`, `password`, `prompt`), Bestaetigung, Neustart und
  Windows-Benutzer werden in `NWOS-USB.json` vorab festgelegt.

Details, Sicherheitshinweise und Grenzen stehen in
`NWOS-Portability\usb\README.md`. NWOS laeuft dabei weiterhin auf Windows als
Basis (kein eigenes BIOS, kein eigener Kernel, keine eigenen Treiber).

## Boot with NWOS, Login und Notfall

- **Passwort und E-Mail**: Das NWOS-Passwort wird nur als PBKDF2-Hash gespeichert. E-Mail-Adresse und SMTP-Passwort werden mit Windows-DPAPI (`DataProtectionScope.CurrentUser`) geschützt; der Schlüssel liegt im Windows-Benutzerschlüsselbund und wird nicht aus Benutzer-/Rechnernamen abgeleitet.
- **Login without Password**: Ist die Option aktiv, wird das lokale NWOS-Passwort gelöscht und NWOS meldet sich automatisch an. Zum Deaktivieren muss sofort ein neues Passwort gesetzt werden.
- **Bewusste Sicherheitsentscheidung – Wiederherstellung ohne NWOS-Passwort**: Der Button **„Windows-Anmeldung wiederherstellen“** im Login-Bildschirm beendet Boot with NWOS und startet den Windows-Desktop, ohne das NWOS-Passwort abzufragen. Das ist als Notfallweg gewollt (die Windows-Anmeldung bleibt erreichbar). Daraus folgt: **Das NWOS-Passwort schützt nicht gegen Personen mit direktem Zugriff auf das Gerät.** Wer physisch am PC sitzt, kann den Notfallweg nutzen. Gegen Zugriff aus der Ferne oder über das Netzwerk schützt es weiterhin im Rahmen der Windows-Benutzeranmeldung.
- **Shell-Absturz und Alt+F4**: Läuft NWOS als Windows-Shell, bleibt ein kleiner Supervisor-Prozess aktiv, während Login und NWOS als Kindprozess laufen. Alt+F4 im Login-Fenster wird abgefangen. Beendet sich der NWOS-Prozess oder stürzt er ab, startet der Supervisor die Anmeldung neu, statt den Benutzer abzumelden. Wer den Supervisor im Task-Manager beendet, kommt je nach Zustand auf dem Desktop zurück oder wird von Windows abgemeldet; die Registry-Wiederherstellung bleibt über den externen Befehl unten möglich.
- **Task-Manager-Richtlinie (optional, standardmäßig aus)**: In den NWOS-Einstellungen unter **Boot** kann die Option **„Task-Manager deaktivieren (DisableTaskMgr)“** nach ausdrücklicher Bestätigung aktiviert werden. Sie setzt den Benutzerwert `HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\System\DisableTaskMgr = 1`, sodass der Task-Manager nicht gestartet werden kann. Windows schützt diesen Richtlinien-Schlüssel; NWOS fordert daher beim Setzen und Entfernen eine Administratorbestätigung (UAC) an. Der Installer setzt diesen Wert nicht und NWOS aktiviert ihn nicht von selbst. Rückgängig machen: Option in den NWOS-Einstellungen deaktivieren, Clear ausführen, `restore-shell` als Administrator starten oder den Wert direkt in einer Administrator-Eingabeaufforderung entfernen (auch im abgesicherten Modus):

  ```cmd
  reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\System" /v DisableTaskMgr /f
  ```
  
  Hinweis: Die Richtlinie ist nur eine zusätzliche Hürde für den Supervisor, kein vollständiger Schutz. Wer Administratorrechte für den angemeldeten Benutzer besitzt, kann den Wert jederzeit selbst entfernen.
- **Notfall von außen / im abgesicherten Modus**: In einer Eingabeaufforderung (auch im abgesicherten Modus mit demselben Windows-Benutzer) ausführen:

  ```cmd
  "%LOCALAPPDATA%\Programs\NWOS\Application\NWOS.Bootstrap.Windows.exe" restore-shell
  ```

  Der Befehl stellt `explorer.exe` als Shell wieder her und deaktiviert Boot with NWOS; die NWOS-Login-Daten bleiben erhalten. In einer Administrator-Eingabeaufforderung entfernt er zusätzlich die optionale Task-Manager-Sperre. Alternativ im Login-Fenster **„Windows-Anmeldung wiederherstellen“** wählen oder die Windows-Anmeldung über den abgesicherten Modus nutzen. Nach `restore-shell` wirkt die Änderung ab dem nächsten Login.
- **Alles löschen**: In den NWOS-Einstellungen unter **Boot → Clear** werden E-Mail-Adresse, NWOS-Passwort, Wiederherstellungscodes, Login without Password, Boot with NWOS und die Task-Manager-Sperre entfernt und die Windows-Shell wiederhergestellt.

## Sicherheit und Kontrolle

- Die KI-Module ändern keine Dateien und starten keine Apps ohne ausdrückliche Bestätigung.
- Code-Vorschläge von Marc werden nur nach einem bestätigten Befehl (`ANWENDEN <ID>`) übernommen.
- Alice verschiebt nie selbst Dateien. Quarantäne erfolgt nur nach ausdrücklicher Auswahl.

## Mitmachen

Feedback und Fehlermeldungen sind willkommen. Bitte beschreibe dabei die Version (`version.txt`) und, wenn möglich, die Schritte bis zum Fehler.
