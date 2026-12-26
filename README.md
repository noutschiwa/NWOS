# NWOS VPT4

NWOS ist das Projekt für ein zukünftiges Betriebssystem. **VPT** steht für *Versions-Prototyp*. Die aktuelle Version **VPT4** (1.2.11.10) ist eine Windows-Desktop-Oberfläche in Entwicklung und noch kein eigenständiges Betriebssystem.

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

Alle Befehle im Projektordner ausführen, in dem `NWOS-Setup.bat` und `Setup.exe` liegen.

| Aufgabe | Befehl |
| --- | --- |
| Oberfläche installieren oder aktualisieren | `NWOS-Setup.bat` |
| NWOS starten | Desktop- oder Startmenü-Verknüpfung **NWOS** |
| Update prüfen | In NWOS: **Master-Button → Update** |
| Deinstallieren | `Setup.exe --uninstall` |
| Lokale KI mit Ollama einrichten | `NWOS-Setup.bat --with-local-ai` |
| Lokale KI überspringen | `NWOS-Setup.bat --without-local-ai` |

Voraussetzungen: Windows 10 oder 11 (x64). Eine separate .NET-Installation ist für das Ausführen nicht nötig. Benutzerdaten unter `%LOCALAPPDATA%\NWOS` bleiben bei der Deinstallation erhalten.

## Sicherheit und Kontrolle

- Die KI-Module ändern keine Dateien und starten keine Apps ohne ausdrückliche Bestätigung.
- Code-Vorschläge von Marc werden nur nach einem bestätigten Befehl (`ANWENDEN <ID>`) übernommen.
- Alice verschiebt nie selbst Dateien. Quarantäne erfolgt nur nach ausdrücklicher Auswahl.

## Mitmachen

Feedback und Fehlermeldungen sind willkommen. Bitte beschreibe dabei die Version (`version.txt`) und, wenn möglich, die Schritte bis zum Fehler.
