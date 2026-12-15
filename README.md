# NWOS (Next-Gen Windows Operating Shell)

`NWOS-Setup.bat` startet den gebündelten PC-Installer. Dieser installiert und
öffnet die vollständige NWOS-Windows-Oberfläche mit Taskleiste, App-Hub und
Systemmenüs. Setup startet nicht die separate einfache Portable-Demo-App. Die
WPF-Oberfläche und Cardinal werden mit ihrem Windows-Laufzeitpaket ausgeliefert;
auf dem Ziel-PC muss .NET deshalb nicht separat installiert sein. Der
Installer-Build benötigt weiterhin das .NET SDK. Die vollständige Umstellung
der Desktop-Oberfläche auf Java/Python ist noch nicht abgeschlossen.

Der portable Python/Cardinal-Kern stellt zusätzlich eine responsive lokale
Browseroberfläche für PC, Laptop, Tablet und Handy bereit. Er kann bei Bedarf
mit `Setup.exe --portable` separat installiert werden. Das langfristige Ziel
eines eigenständigen NWOS-Betriebssystems ist noch nicht erreicht.
Der Python-Kern enthält jetzt außerdem das persistente Cardinal-Uhr-Widget mit
dem bestehenden NWOS-Nachrichtenvertrag sowie die Desktop-Shell-Cardinal-
Funktionen für Icon-Sichtbarkeit, Smart Boxes und lokale Dateinamensuche.
Alya ist ebenfalls portiert, einschließlich ihrer optionalen, per Scope
geschützten OpenAI-Chat-Verbindung. Die komplette Taskleiste/WPF-Oberfläche und
weitere Cardinal-Module sind weiterhin nicht portiert. Marc unterstützt im
Python-Kern nun Ordnererstellung, Dateiumbenennung, Dateiorganisation und den
optional konfigurierten Chat. App-Starts werden erst nach ausdrücklicher
Bestätigung in der lokalen Oberfläche ausgeführt. Auch Schließen ist nur für
aktive, von NWOS gestartete Apps möglich: Die lokale Oberfläche zeigt diese an
und verlangt für jede Schließanfrage eine Bestätigung. Zuerst wird ein
geordnetes Beenden versucht, nach fünf Sekunden folgt nötigenfalls das
erzwungene Ende. Das Python-System Center liefert echte Prozess-, CPU-,
Speicher- und Datenträgerdaten und bereinigt ausschließlich alte Dateien direkt
im Temp-Ordner, nicht rekursiv. Autostart-Einträge des aktuellen Windows-
Benutzers lassen sich reversibel verwalten; Änderungen sind auf die lokale
Oberfläche mit ausdrücklicher Bestätigung beschränkt. Gewöhnliche Portable-IPC
erhält dafür keinen `SYSTEM_CHANGE`-Scope. Die responsive lokale Oberfläche
zeigt Prozess- und Systemdaten und verlangt vor der Temp-Bereinigung eine
explizite Bestätigung.
Als Migrationsschritt kann der Python-Kern unter Windows mit
`NWOS_ENABLE_WINDOWS_NAMED_PIPE=1` den bestehenden Cardinal-Pipe-Vertrag
bereitstellen. Das ist derzeit nur für Integrationstests gedacht: der Python-
Kern deckt noch nicht alle Desktop-Module ab und ersetzt weder den Standardstart
noch die vollständige Taskleiste.
Das Android-Paket enthält ebenfalls den portablen Python/Cardinal-Kern und
öffnet seine lokale Browseroberfläche in einer nativen Android-App. Es benötigt
Android 7.0+ (API 24+) und unterstützt arm64-Geräte sowie x86_64-Emulatoren.
Eine iOS-App und der vollständige Windows-Desktop sind nicht enthalten.

## Geräteprofile

Beim Start erkennt NWOS automatisch ein Profil anhand von Touch-Unterstützung, Tablet-Modus, Bildschirmbreite und verfügbarer Batterie. PC und Laptop erhalten die vollständige Taskleiste, Tablets eine kompaktere Ansicht und schmale Touch-Bildschirme eine Handy-Ansicht. Das Profil wird im Fenstertitel angezeigt. Die Erkennung und Profilregeln liegen im Ordner `Divice-changer`.

Die bestehende vollständige NWOS-Desktop-Shell bleibt eine Windows-WPF-Anwendung.
Ihre Geräteprofile betreffen nur diese Windows-Oberfläche; Android wird von der
separaten mobilen NWOS-App unterstützt, iOS derzeit nicht.

## 1. Installation der vollständigen PC-Oberfläche

1. `NWOS-Setup.bat` starten. Setup installiert Cardinal und die vollständige WPF-Taskleiste nach `%LOCALAPPDATA%\Programs\NWOS` und öffnet NWOS. Eine bestehende NWOS-Installation mit den Ordnern `Cardinal` und `Ui` wird als Upgrade erkannt; andere, nicht zuordenbare Ordner werden weiterhin geschützt. Administratorrechte und eine separate .NET-Installation sind nicht erforderlich.
2. `Setup.exe --uninstall` entfernt die markierte vollständige Installation. Benutzerdaten unter `%LOCALAPPDATA%\NWOS` bleiben erhalten.
3. Für den separaten Python-Kern `Setup.exe --portable` verwenden. Dieser bietet die lokale Browseroberfläche und Alice-Systemchecks, aber nicht die vollständige Taskleiste.

Die WPF-PC-Version startet Cardinal und die NWOS-Taskleiste als eigenständige Windows-Anwendungen. Der optionale Portable-Kern liegt separat unter `%LOCALAPPDATA%\Programs\NWOS-Portable`; seine Protokolle befinden sich unter `%LOCALAPPDATA%\NWOS\nwos-portable.log`. Seine kompakte Desktop-Oberfläche ist nicht die vollständige Taskleiste.
Alice kann eine von dir ausdrücklich ausgewählte Datei innerhalb des
konfigurierten Überwachungsverzeichnisses nach zusätzlicher Bestätigung
reversibel isolieren oder wiederherstellen. Scans verschieben niemals selbst
Dateien; beim Wiederherstellen werden vorhandene Dateien nicht überschrieben.
Das native Android-Paket wird aus `NWOS-Portability\android` mit
`Build-Mobile.ps1` gebaut und als `setup.apk` im Projektstamm abgelegt. Es ist
debug-signiert und für Entwicklung/Tests gedacht; vor einer öffentlichen
Verteilung muss ein eigener Release-Schlüssel konfiguriert werden. Zum Bauen
sind JDK 17+, Python 3.13 und Android SDK 35/build-tools 35.0.0 erforderlich;
der Gradle-8.13-Wrapper ist enthalten. Das Paket
enthält den portablen Python/Cardinal-Kern und seine lokale Browseroberfläche;
derzeit nicht enthalten sind der vollständige Windows-Desktop, Windows-
Integration und eine iOS-App.
`NWOS-Portability\python\Build-Setup.ps1` erstellt `Setup.exe` mit der
vollständigen WPF-PC-Oberfläche und deren gebündelter Windows-Laufzeit sowie
`NWOS-Portable-Desktop.exe` als optionalen Python-Client. Für den Build werden
das .NET SDK und Python 3.10+ mit PyInstaller benötigt.

## 2. Vollständige Windows-Desktop-Shell

Die folgenden Beschreibungen der Taskleiste, Windows-Shell-Integration und
KI-Module beziehen sich auf die vollständige WPF-Anwendung. Für Entwickler
bleibt die Installation aus dem Quellcode über `Install-NWOS.ps1` verfügbar;
dieser Weg benötigt das .NET 8 SDK.

## 3. Legacy-Tutorial: vollständige Desktop-Shell installieren

### Installation (Legacy-Weg; benötigt .NET)

1. Das **vollständige NWOS-Projekt** aus dem Repository in einen lokalen Ordner entpacken. `NWOS-Setup.bat` und `Install-NWOS.ps1` müssen neben `NWOS.sln` liegen.
2. `Install-NWOS.ps1` explizit starten. Der Legacy-Installer benötigt Windows und das .NET 8 SDK oder neuer. Falls das SDK fehlt, bietet der Installer die Installation über `winget` an.
3. Die Fragen im Installer beantworten. Standardmäßig werden NWOS für den aktuellen Benutzer nach `%LOCALAPPDATA%\Programs\NWOS` installiert, der Cardinal-Kern bei der Anmeldung gestartet und NWOS anschließend gestartet. Administratorrechte sind für die normale Installation nicht erforderlich.
4. NWOS später über die Desktop-Verknüpfung **NWOS** oder über das Startmenü starten. Die installierte Startdatei lautet `%LOCALAPPDATA%\Programs\NWOS\Start-NWOS.bat`.

Der Installer **ersetzt die Windows-Shell nicht automatisch**. NWOS läuft zunächst als normale Anwendung zusätzlich zum Windows-Desktop. Das ist der empfohlene Einstieg. Erst wenn die Oberfläche getestet wurde und ein Rückweg bereitsteht, sollte die optionale Shell-Registrierung erwogen werden.

Für eine Installation mit anschließender ausdrücklicher Abfrage zur Registrierung als Windows-Shell kann im Projektordner PowerShell verwendet werden:

```powershell
.\Install-NWOS.ps1 -OfferShellRegistration
```

Die Registrierung betrifft nur das aktuelle Benutzerkonto. Der Installer verlangt eine getippte Bestätigung; die Umstellung wird erst bei der nächsten Windows-Anmeldung wirksam. Vorher in einer virtuellen Maschine testen.

### Orientierung in der NWOS-Taskleiste

- **Master-Button links:** Öffnet das zentrale Master-Menü. Dort findest du Windows-Einstellungen, NWOS-Einstellungen, Energieeinstellungen und die Funktionen zum Neustarten, Herunterfahren oder Zurückwechseln zu Windows.
- **Arbeitsflächen-Button:** Öffnet per Hover die Steuerung für virtuelle Desktops; dort lassen sich Arbeitsflächen wechseln, erstellen oder schließen.
- **Suche und Alice:** Das Suchfeld durchsucht Apps und Einstellungen. Der Alice-Button startet die Suche beziehungsweise ohne Suchbegriff einen manuellen Sicherheits-Scan. Der separate **CAI**-Taskleistenknopf öffnet Alyas/Marcs Chatfenster.
- **App-Hub in der Mitte:** Enthält angeheftete Apps. Apps lassen sich per Drag & Drop sortieren; Windows-Taskleisten-Verknüpfungen werden regelmäßig in den App-Hub übernommen. Über das Kontextmenü kannst du Apps starten, schließen oder aus dem Hub entfernen.
- **Rechte Taskleistenbereiche:** Bieten Audio-/Gerätesteuerung, Benachrichtigungen sowie Uhrzeit und Kalender.
- **Master-Menü / Funktionskanal:** Die Administrationskonsole wird über `/admin access <code>` geöffnet. Innerhalb des Kanals sind unter anderem `status`, `events` und `scan` verfügbar. Mit `/call "Alya"`, `/call "Alice"` oder `/call "Cardinal"` wählst du einen Chat.
- **Cardinal-Code-Agent:** Im Funktionskanal `/call "Cardinal"` eingeben. Mit `/workspace auto` sucht Cardinal begrenzt in üblichen NWOS-Projektordnern nach dem NWOS-Quellcode (einschließlich `NWOS.sln` und Cardinal-/Host-Projektdatei) und speichert den gefundenen Ordner als Workspace. Alternativ lässt sich der Pfad manuell mit `/workspace "C:\Pfad\zum\NWOS"` setzen. Danach kann Cardinal passende NWOS-Quelldateien lesen und Änderungsvorschläge vorbereiten. Prüfe den Vorschlag mit `/review <ID>`; erst `ANWENDEN <ID>` schreibt ihn. `/abbrechen <ID>` verwirft ihn. Änderungen sind auf Text-/Quelldateien innerhalb des NWOS-Projektordners beschränkt; Cardinal führt keine Befehle, Builds oder Tests aus. Vorschläge, Diffs und Status bleiben im lokalen Review-Verzeichnis `%LOCALAPPDATA%\NWOS\cardinal-code-review` dauerhaft einsehbar. Passende Quelltextausschnitte und die Aufgabenbeschreibung werden zur Erstellung des Vorschlags an OpenAI gesendet; wahrscheinliche Schlüssel und Secrets werden vorher redigiert. Für den Chat muss `OPENAI_API_KEY` im Cardinal-Prozess verfügbar sein.
- **CAI-Fenster:** Der Taskleistenknopf **CAI** öffnet den eigenständigen Chat außerhalb des Admin-Menüs. Links kannst du **Alya**, **Marc** oder **Alya-Marc** wählen; im Kombimodus antworten beide auf dieselbe Unterhaltung. Der Button **Alice: Systemcheck** startet einen lesenden Diagnosebericht. Alyas, Marcs und Kombi-Unterhaltungen werden getrennt unter `%LOCALAPPDATA%\NWOS\ai-memory` protokolliert und als lokales Kurzprotokoll sowie letzte Nachrichten beim Wiederaufnehmen als Kontext verwendet. Chatnachrichten und Kontext werden an den konfigurierten KI-Anbieter übertragen.

Die Taskleiste fährt ein, wenn der Mauszeiger sie verlässt, und erscheint wieder, wenn der Zeiger den unteren Bildschirmrand berührt. Die **Windows-Taste** öffnet oder schließt das NWOS-Mastermenü; andere Windows-Tastenkombinationen wie Win+E werden weitergereicht.

### Von NWOS zurück zu Windows wechseln

- **Sofort zurück zum Windows-Desktop:** Master-Menü öffnen und **NWOS herunterfahren** wählen. Nach der Sicherheitsabfrage startet NWOS den Windows-Explorer und beendet die NWOS-Oberfläche. Dabei wird der PC nicht heruntergefahren.
- **Dauerhaft wieder die Windows-Shell verwenden:** Wenn NWOS als Windows-Shell registriert wurde, bleibt diese Einstellung für die nächste Anmeldung bestehen. In Windows ein Terminal öffnen und den folgenden Befehl ausführen:

  ```powershell
  & "$env:LOCALAPPDATA\Programs\NWOS\Cardinal\NWOS.Bootstrap.Windows.exe" restore-shell
  ```

  Danach abmelden und erneut anmelden (oder Windows neu starten). Explorer ist dann wieder als Windows-Shell eingetragen. Das Zurücksetzen kann auch vor dem nächsten Login aus einer Eingabeaufforderung erfolgen.

- **NWOS deinstallieren:** `NWOS-Uninstall.bat` im Projektordner starten oder in Windows unter **Einstellungen > Apps** NWOS deinstallieren. Das Deinstallationsskript stellt eine registrierte Windows-Shell zuerst auf Explorer zurück. NWOS-Daten unter `%LOCALAPPDATA%\NWOS` bleiben standardmäßig erhalten; ihre Löschung ist optional und umfasst auch die Alice-Quarantäne.

### OpenAI-Chat konfigurieren

Für die KI-Chats von Alya, Alice, Marc und Cardinal `OPENAI_API_KEY` als Benutzer- oder Systemumgebungsvariable setzen und NWOS neu starten; alle verwenden denselben konfigurierten Schlüssel. Optional kann `OPENAI_MODEL` gesetzt werden; Standard ist `gpt-4o-mini`. Den API-Key nicht in Quellcode, Konfigurationsdateien oder Commits speichern. Chatnachrichten werden zur Verarbeitung an die OpenAI-API gesendet; abhängig vom OpenAI-Konto können Kosten entstehen. Cardinal sendet zur Codeaufgabe ausgewählte NWOS-Dateiausschnitte und die Aufgabenbeschreibung an die API. Alices Systemcheck läuft lokal und überträgt seinen Bericht nicht an den KI-Anbieter. Ohne API-Key bleiben lokale Alice-Funktionen wie Ereignisse und Sicherheits-Scan verfügbar.

### Lokale KI ohne OpenAI-Key

NWOS unterstützt lokale KI mit Ollama. Bei der Windows-Installation kann Ollama zusammen mit einem Modell automatisch eingerichtet werden:

```bat
NWOS-Setup.bat --with-local-ai
```

Das interaktive Setup prüft zuerst, ob Ollama bereits installiert ist. Ist es das, wird der Download von `OllamaSetup.exe` übersprungen und die vorhandene Installation für diese NWOS-Instanz aktiviert: `Start-NWOS.bat` setzt `NWOS_AI_PROVIDER=local` und `NWOS_LOCAL_AI_MODEL`. Fehlt Ollama, fragt das Setup, ob Ollama und das Modell `llama3.2` eingerichtet werden sollen. Dafür lädt es den offiziellen Ollama-Installer und das Modell herunter; zusammen benötigen sie mehrere GB und mindestens 8 GB freien Speicher. Der Installer wird anhand der Release-Prüfsumme validiert und eine vorhandene digitale Signatur geprüft. Ollama wird nicht in `Setup.exe` eingebettet, damit der NWOS-Download nicht um mehrere GB anwächst. Für unbeaufsichtigte Installationen kann `NWOS-Setup.bat --with-local-ai` die Installation direkt auswählen; `--without-local-ai` überspringt die Prüfung und die Rückfrage. Ein anderes Modell kann angegeben werden: `NWOS-Setup.bat --with-local-ai --local-ai-model qwen2.5-coder:7b`. Für Offline-Installationen können `OllamaSetup.exe` und die zugehörige `sha256sum.txt` neben `Setup.exe` liegen oder mit `--ollama-installer C:\Pfad\OllamaSetup.exe` angegeben werden. `Install-NWOS.ps1` prüft dieselbe vorhandene Installation, lädt Ollama nicht herunter und trägt die Aktivierung in den Starter der Instanz ein.

Nach erfolgreichem Modelltest aktiviert das Setup `NWOS_AI_PROVIDER=local` und `NWOS_LOCAL_AI_MODEL` für den aktuellen Windows-Benutzer und startet NWOS. Standardmäßig wird `llama3.2` unter `http://127.0.0.1:11434/v1/chat/completions` angesprochen; mit `NWOS_LOCAL_AI_URL` kann ein anderer lokaler OpenAI-kompatibler Endpunkt festgelegt werden. Externe Hosts, Zugangsdaten in der URL und HTTP-Weiterleitungen werden abgelehnt. Im lokalen Modus wird kein API-Key gesendet oder benötigt. Chats und Cardinals ausgewählte Quelltexte gehen an den lokalen Modellserver auf diesem Gerät. Modell-Download und Aktualisierung benötigen Internet; die Inferenz kann danach offline erfolgen. Auf langsameren oder speicherarmen Geräten kann sie deutlich langsamer sein. Verwende nur einen lokalen Server mit lokal laufendem Modell; ein eigener Weiterleitungsdienst könnte Inhalte trotz Loopback-Verbindung an Dritte senden.

Alya prüft im lokalen Modus beim Start und beim Öffnen des Chats über Ollamas `/api/tags`, ob Ollama erreichbar und das ausgewählte Modell installiert ist. Falls nicht, zeigt sie einen Hinweis mit dem fehlenden Schritt, etwa Ollama zu starten oder `ollama pull llama3.2` auszuführen. Diese Prüfung blockiert den Chat-Start höchstens drei Sekunden.

Ohne `NWOS_AI_PROVIDER=local` bleibt OpenAI der Standard und benötigt weiterhin `OPENAI_API_KEY`. Für die Rückkehr zu OpenAI `setx NWOS_AI_PROVIDER openai` ausführen und NWOS neu starten.

## 4. Legacy-Funktionsumfang

### Desktop-Shell und Taskleiste

- WPF-Taskleiste mit modularen Bereichen für Alya, virtuelle Desktops, Suche, App-Hub, Master-Menü, Audio, Benachrichtigungen und Uhr/Kalender.
- Auto-Hide bei inaktiver Maus und Einfahren bei Berührung des unteren Bildschirmrands.
- Windows-Taste als Umschalter für das Master-Menü; weitere Windows-Tastenkombinationen werden weitergereicht.
- App-Hub mit gespeicherten App-Verknüpfungen, Drag & Drop, Laufzeitindikator und Kontextmenü. Verknüpfungen aus der Windows-Taskleiste werden aus dem benutzerspezifischen TaskBar-Ordner importiert.
- Master-Menü mit Suche, NWOS-Einstellungen, Windows- und Energieeinstellungen, Admin-Funktionskanal, Neustart, Herunterfahren und **NWOS herunterfahren** zum sofortigen Wechsel zum Windows-Desktop.
- Shell-Registrierung und Wiederherstellung sind als explizite Bootstrap-Befehle verfügbar; die Registrierung erfolgt nicht automatisch bei der Standardinstallation.

### Cardinal-Module und KI

- **Cardinal:** Verwaltet Module, Berechtigungen und die Named-Pipe-IPC zwischen Diensten und UI.
- **Cardinal-Code-Agent:** Marc leitet NWOS-Entwicklungsaufträge intern über Cardinals berechtigungsgeprüften Nachrichtenweg weiter. Cardinal liest dafür relevante Text-/Quelldateien nur aus dem validierten NWOS-Arbeitsbereich und erstellt Vorschläge mit exakter Ersetzung. Bei Modulfehlern kann Cardinal begrenzte, secret-redigierte Diagnosen ebenfalls als Vorschläge prüfen; gleiche Fehler werden zehn Minuten und insgesamt höchstens fünf Fehlerprüfungen pro Stunde zugelassen. Keine Dateiänderung erfolgt ohne explizites `ANWENDEN <ID>`. Ein dauerhaftes lokales Review speichert Aufgabe, Patch, Prüfschritte, Status und Hashes. Befehle und Tests werden nicht automatisch ausgeführt; Tests bleiben konkrete Vorschläge zur kontrollierten manuellen Ausführung.
- **Alya:** Benutzerkontakt und optionaler OpenAI-Chat.
- **Alice:** Suche, Ereignisse, manuell auslösbarer Sicherheits-Scan und lesender Systemcheck mit verfügbaren Windows-Metriken, Laufwerken, Prozessübersicht und Datei-Heuristiken im überwachten Verzeichnis. Der Check ändert keine Nutzdateien oder Systemeinstellungen; Erkennungen werden lokal im Audit protokolliert. Die Heuristiken ersetzen kein Antivirus-Produkt und scannen nicht das gesamte System.
- **Marc:** Lokale NWOS-Funktionen sowie separater OpenAI-Chat; Chatnachrichten führen keine Datei-, Prozess- oder Systemeinstellungen-Aktionen aus. Im Marc-Modus des CAI-Chats startet `/nwos <Auftrag>` die Übergabe über `marc.developNwos` an Cardinal; es entstehen ausschließlich prüfbare Codevorschläge.
- **Widgets und System Center:** Weitere Modul- und Systemfunktionen, abhängig von der jeweiligen Konfiguration.

## 5. Legacy-Entwicklung und manueller Start

### Voraussetzungen

- Windows 10 oder Windows 11, x64
- .NET 8 SDK oder neuer
- Optional: Visual Studio 2022 oder JetBrains Rider

Im Projektstammverzeichnis bauen:

```powershell
dotnet build NWOS.sln
```

Die UI direkt starten:

```powershell
dotnet run --project src\NWOS.DesktopShell.Ui\NWOS.DesktopShell.Ui.csproj
```

Für den normalen installierten Betrieb den Installer beziehungsweise `Start-NWOS.bat` verwenden, damit Cardinal und UI gemeinsam gestartet werden.

### Relevante Projektbereiche

```text
NWOS/
├── src/
│   ├── NWOS.DesktopShell.Ui/       # WPF-Oberfläche und Taskleiste
│   ├── NWOS.Bootstrap.Windows/     # Einstiegspunkt, Shell- und Startbefehle
│   ├── NWOS.Host/                  # Cardinal-Host
│   ├── NWOS.Ipc/                   # Named-Pipe-Kommunikation
│   ├── NWOS.SystemCenter/          # System Center
│   ├── NWOS.Settings/              # Konfigurationsverwaltung
│   └── NWOS.WindowsIntegration/    # Windows-Integration
├── NWOS-KISysteme/                 # KI- und Cardinal-Projekte
│   ├── NWOS.Cardinal/              # Modulregistrierung, Routing und Berechtigungen
│   ├── NWOS.Alya/                  # Alya-Modul
│   ├── NWOS.Alice/                 # Alice-Modul
│   └── NWOS.Marc/                  # Marc-Modul
├── tests/                           # xUnit-Unit- und Integrationstests
├── Install-NWOS.ps1                # Installation aus dem Quellcode
└── Uninstall-NWOS.ps1              # Deinstallation
```
