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

## Boot with NWOS, Login und Notfall

- **Passwort und E-Mail**: Das NWOS-Passwort wird nur als PBKDF2-Hash gespeichert. E-Mail-Adresse und SMTP-Passwort werden mit Windows-DPAPI (`DataProtectionScope.CurrentUser`) geschützt; der Schlüssel liegt im Windows-Benutzerschlüsselbund und wird nicht aus Benutzer-/Rechnernamen abgeleitet.
- **Login without Password**: Ist die Option aktiv, wird das lokale NWOS-Passwort gelöscht und NWOS meldet sich automatisch an. Zum Deaktivieren muss sofort ein neues Passwort gesetzt werden.
- **Bewusste Sicherheitsentscheidung – Wiederherstellung ohne NWOS-Passwort**: Der Button **„Windows-Anmeldung wiederherstellen“** im Login-Bildschirm beendet Boot with NWOS und startet den Windows-Desktop, ohne das NWOS-Passwort abzufragen. Das ist als Notfallweg gewollt (die Windows-Anmeldung bleibt erreichbar). Daraus folgt: **Das NWOS-Passwort schützt nicht gegen Personen mit direktem Zugriff auf das Gerät.** Wer physisch am PC sitzt, kann den Notfallweg nutzen. Gegen Zugriff aus der Ferne oder über das Netzwerk schützt es weiterhin im Rahmen der Windows-Benutzeranmeldung.
- **Shell-Absturz und Alt+F4**: Läuft NWOS als Windows-Shell, bleibt ein kleiner Supervisor-Prozess aktiv, während Login und NWOS als Kindprozess laufen. Alt+F4 im Login-Fenster wird abgefangen. Beendet sich der NWOS-Prozess oder stürzt er ab, startet der Supervisor die Anmeldung neu, statt den Benutzer abzumelden. Wer den Supervisor im Task-Manager beendet, kommt je nach Zustand auf dem Desktop zurück oder wird von Windows abgemeldet; die Registry-Wiederherstellung bleibt über den externen Befehl unten möglich.
- **Task-Manager-Richtlinie (optional, standardmäßig aus)**: In den NWOS-Einstellungen unter **Boot** kann die Option **„Task-Manager deaktivieren (DisableTaskMgr)“** nach ausdrücklicher Bestätigung aktiviert werden. Sie setzt den Benutzerwert `HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\System\DisableTaskMgr = 1`, sodass der Task-Manager nicht gestartet werden kann. Der Installer setzt diesen Wert nicht und NWOS aktiviert ihn nicht von selbst. Rückgängig machen: Option in den NWOS-Einstellungen deaktivieren, Clear oder `restore-shell` ausführen oder den Wert direkt entfernen (auch im abgesicherten Modus):
  
  ```cmd
  reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\System" /v DisableTaskMgr /f
  ```
  
  Hinweis: Die Richtlinie ist nur eine zusätzliche Hürde für den Supervisor, kein vollständiger Schutz. Ein angemeldeter Windows-Benutzer kann den Wert jederzeit selbst entfernen.
- **Notfall von außen / im abgesicherten Modus**: In einer Eingabeaufforderung (auch im abgesicherten Modus mit demselben Windows-Benutzer) ausführen:

  ```cmd
  "%LOCALAPPDATA%\Programs\NWOS\Application\NWOS.Bootstrap.Windows.exe" restore-shell
  ```

  Der Befehl stellt `explorer.exe` als Shell wieder her, deaktiviert Boot with NWOS und entfernt die optionale Task-Manager-Sperre; die NWOS-Login-Daten bleiben erhalten. Alternativ im Login-Fenster **„Windows-Anmeldung wiederherstellen“** wählen oder die Windows-Anmeldung über den abgesicherten Modus nutzen. Nach `restore-shell` wirkt die Änderung ab dem nächsten Login.
- **Alles löschen**: In den NWOS-Einstellungen unter **Boot → Clear** werden E-Mail-Adresse, NWOS-Passwort, Wiederherstellungscodes, Login without Password, Boot with NWOS und die Task-Manager-Sperre entfernt und die Windows-Shell wiederhergestellt.

## Sicherheit und Kontrolle

- Die KI-Module ändern keine Dateien und starten keine Apps ohne ausdrückliche Bestätigung.
- Code-Vorschläge von Marc werden nur nach einem bestätigten Befehl (`ANWENDEN <ID>`) übernommen.
- Alice verschiebt nie selbst Dateien. Quarantäne erfolgt nur nach ausdrücklicher Auswahl.

## Mitmachen

Feedback und Fehlermeldungen sind willkommen. Bitte beschreibe dabei die Version (`version.txt`) und, wenn möglich, die Schritte bis zum Fehler.
