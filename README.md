# NWOS (Next-Gen Windows Operating Shell)

## Wichtigste Befehle für normale Nutzer

Alle Befehle im Projektordner ausführen, in dem `NWOS-Setup.bat` und `Setup.exe` liegen.

| Aufgabe | Befehl / Weg |
| --- | --- |
| Vollständige Windows-Oberfläche installieren oder aktualisieren | `NWOS-Setup.bat` |
| NWOS starten | Desktop-/Startmenü-Verknüpfung **NWOS** oder `%LOCALAPPDATA%\Programs\NWOS\Start-NWOS.bat` |
| Auf Update prüfen, aktualisieren oder lokal neu installieren | In NWOS: **Master-Button → Update** |
| NWOS deinstallieren | `Setup.exe --uninstall` (bei älterer Quellinstallation: `NWOS-Uninstall.bat`) |
| Portable Python-Version installieren | `Setup.exe --portable` |
| Lokale KI mit Ollama einrichten | `NWOS-Setup.bat --with-local-ai` |
| Anderes lokales KI-Modell wählen | `NWOS-Setup.bat --with-local-ai --local-ai-model qwen2.5-coder:7b` |
| Lokale KI-Prüfung überspringen | `NWOS-Setup.bat --without-local-ai` |

## Aktueller Stand

NWOS VPT4 ist eine vollständige Windows-Desktop-Shell mit WPF-Taskleiste,
App-Hub, Widgets, Smart Boxes, Geräteprofilen, Master-Menü und KI-Modulen. Die
WPF-Oberfläche und Cardinal werden mit ihrer Windows-Laufzeit ausgeliefert; auf
dem Ziel-PC muss .NET deshalb nicht separat installiert sein. Der Installer-Build
benötigt weiterhin das .NET SDK.

Die lokale Version steht im Format
`VPT<Prototyp> <Update>.<Unterupdate>.<Admin>.<Bugfix>` in `version.txt`
(derzeit `VPT4 1.2.11.6`) und wird bei der Installation nach
`%LOCALAPPDATA%\Programs\NWOS\version.txt`,
`%LOCALAPPDATA%\Programs\NWOS\Application\version.txt` sowie
`%LOCALAPPDATA%\NWOS\version.txt` geschrieben. Das Master-Menü enthält unter
**Neu starten** und **Herunterfahren** die Schaltfläche **Update**. Sie vergleicht
die lokale Version mit dem Repository `noutschiwa/NWOS` (Branch `main`):

- Ist auf GitHub eine neuere Version vorhanden, wird das GitHub-Archiv
  heruntergeladen, die alte Installation ersetzt und die lokale Version
  aktualisiert.
- Ist keine neuere Version vorhanden, wird NWOS lokal neu installiert; die
  Versionsnummer bleibt unverändert. Dafür wird der zuletzt verwendete lokale
  `Setup.exe`-Pfad aus `%LOCALAPPDATA%\NWOS\update-source.txt` genutzt, mit
  Fallback auf einen gleichen GitHub-Stand.

Protokoll und Fehlermeldungen des Updates liegen unter
`%LOCALAPPDATA%\NWOS\update.log` und `%LOCALAPPDATA%\NWOS\update-result.txt`.
Der Quellcode-Updater `AutoUpdate` nutzt dasselbe Repository und dieselbe
Versionsprüfung.

Der portable Python/Cardinal-Kern stellt zusätzlich eine responsive lokale
Browseroberfläche für PC, Laptop, Tablet und Handy bereit. Er kann bei Bedarf
mit `Setup.exe --portable` separat installiert werden. Das langfristige Ziel
eines eigenständigen NWOS-Betriebssystems ist noch nicht erreicht. Die
vollständige Umstellung der Desktop-Oberfläche auf Java/Python ist noch nicht
abgeschlossen.

Der Python-Kern enthält das persistente Cardinal-Uhr-Widget mit dem bestehenden
NWOS-Nachrichtenvertrag sowie die Desktop-Shell-Cardinal-Funktionen für
Icon-Sichtbarkeit, Smart Boxes und lokale Dateinamensuche. Alya ist ebenfalls
portiert, einschließlich ihrer optionalen, per Scope geschützten
OpenAI-Chat-Verbindung. Die komplette Taskleiste/WPF-Oberfläche und weitere
Cardinal-Module sind weiterhin nicht portiert. Marc unterstützt im Python-Kern
Ordnererstellung, Dateiumbenennung, Dateiorganisation und den optional
konfigurierten Chat. App-Starts werden erst nach ausdrücklicher Bestätigung in
der lokalen Oberfläche ausgeführt. Auch Schließen ist nur für aktive, von NWOS
gestartete Apps möglich: Die lokale Oberfläche zeigt diese an und verlangt für
jede Schließanfrage eine Bestätigung. Zuerst wird ein geordnetes Beenden
versucht, nach fünf Sekunden folgt nötigenfalls das erzwungene Ende.

Das Python-System Center liefert echte Prozess-, CPU-, Speicher- und
Datenträgerdaten und bereinigt ausschließlich alte Dateien direkt im Temp-Ordner,
nicht rekursiv. Autostart-Einträge des aktuellen Windows-Benutzers lassen sich
reversibel verwalten; Änderungen sind auf die lokale Oberfläche mit
ausdrücklicher Bestätigung beschränkt. Gewöhnliche Portable-IPC erhält dafür
keinen `SYSTEM_CHANGE`-Scope. Die responsive lokale Oberfläche zeigt Prozess-
und Systemdaten und verlangt vor der Temp-Bereinigung eine explizite
Bestätigung.

Als Migrationsschritt kann der Python-Kern unter Windows mit
`NWOS_ENABLE_WINDOWS_NAMED_PIPE=1` den bestehenden Cardinal-Pipe-Vertrag
bereitstellen. Das ist derzeit nur für Integrationstests gedacht: Der Python-Kern
deckt noch nicht alle Desktop-Module ab und ersetzt weder den Standardstart noch
die vollständige Taskleiste.

Das Android-Paket enthält ebenfalls den portablen Python/Cardinal-Kern und
öffnet seine lokale Browseroberfläche in einer nativen Android-App. Es benötigt
Android 7.0+ (API 24+) und unterstützt arm64-Geräte sowie x86_64-Emulatoren.
Eine iOS-App und der vollständige Windows-Desktop sind nicht enthalten.

## Geräteprofile

Beim Start erkennt NWOS automatisch ein Profil anhand von Touch-Unterstützung, Tablet-Modus, Bildschirmbreite und verfügbarer Batterie. PC und Laptop erhalten die vollständige Taskleiste, Tablets eine kompaktere Ansicht und schmale Touch-Bildschirme eine Handy-Ansicht. Das Profil wird im Fenstertitel angezeigt. Die Erkennung und Profilregeln liegen im Ordner `Divice-changer`.

Die bestehende vollständige NWOS-Desktop-Shell bleibt eine Windows-WPF-Anwendung.
Ihre Geräteprofile betreffen nur diese Windows-Oberfläche; Android wird von der
separaten mobilen NWOS-App unterstützt, iOS derzeit nicht.

## 1. Installation, Start und Update der vollständigen PC-Oberfläche

1. `NWOS-Setup.bat` starten. Das gebündelte `Setup.exe` installiert die vollständige WPF-Taskleiste samt Cardinal nach `%LOCALAPPDATA%\Programs\NWOS\Application`, legt `Start-NWOS.bat`, Desktop- und Startmenü-Verknüpfungen sowie die Versionsdatei `version.txt` an und öffnet NWOS. Eine bestehende Vollinstallation mit `Application` oder eine ältere Installation mit `Cardinal` und `Ui` wird als Upgrade erkannt; andere, nicht zuordenbare Ordner werden weiterhin geschützt. Administratorrechte und eine separate .NET-Installation sind nicht erforderlich.
2. `Setup.exe --uninstall` entfernt die markierte vollständige Installation. Benutzerdaten unter `%LOCALAPPDATA%\NWOS` bleiben erhalten. Bei einer älteren Installation aus dem Quellcode kann die Deinstallation zusätzlich über `NWOS-Uninstall.bat` gestartet werden.
3. Das **Update** im Master-Menü prüft die lokale Version gegen GitHub und aktualisiert NWOS oder installiert die gleiche Version lokal neu. Details stehen unter [Aktueller Stand](#aktueller-stand) und in der Master-Menü-Beschreibung unten.
4. Für den separaten Python-Kern `Setup.exe --portable` verwenden. Dieser bietet die lokale Browseroberfläche und Alice-Systemchecks, aber nicht die vollständige Taskleiste.
5. Für unbeaufsichtigte Installationen stehen `Setup.exe --no-launch --without-local-ai` und optional `--install-dir <Zielordner>` zur Verfügung. Der Update-Helfer nutzt diesen nicht interaktiven Installationsweg.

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
vollständigen WPF-PC-Oberfläche, deren gebündelter Windows-Laufzeit und
`version.txt` sowie `NWOS-Portable-Desktop.exe` als optionalen Python-Client.
Für den Build werden das .NET SDK und Python 3.10+ mit PyInstaller benötigt.

## 2. Vollständige Windows-Desktop-Shell

Die folgenden Beschreibungen der Taskleiste, Smart Boxes, Windows-Shell-Integration
und KI-Module beziehen sich auf die vollständige WPF-Anwendung. Für Entwickler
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

- **Master-Button links:** Öffnet das zentrale Master-Menü. Dort findest du Windows-Einstellungen, NWOS-Einstellungen, Energieeinstellungen, die Funktionen zum Neustarten, Herunterfahren oder Zurückwechseln zu Windows sowie die Schaltflächen **Update** und **Engine Connect** und die Anzeige der lokalen Version. Das Update prüft GitHub (`noutschiwa/NWOS`, Branch `main`), lädt bei einer neueren Version das Archiv herunter und ersetzt die Installation; ohne neuere Version installiert es NWOS lokal neu, ohne die Versionsnummer zu ändern. Fortschritt und Fehler werden in `%LOCALAPPDATA%\NWOS\update.log` bzw. `update-result.txt` protokolliert.
- **Arbeitsflächen-Button:** Öffnet per Hover die Steuerung für virtuelle Desktops; dort lassen sich Arbeitsflächen wechseln, erstellen oder schließen.
- **Suche und Alice:** Das Suchfeld durchsucht Apps und Einstellungen. Der Alice-Button startet die Suche beziehungsweise ohne Suchbegriff einen manuellen Sicherheits-Scan. Der separate **CAI**-Taskleistenknopf öffnet Alyas/Marcs Chatfenster.
- **App-Hub in der Mitte:** Enthält angeheftete Apps. Apps lassen sich per Drag & Drop sortieren; Windows-Taskleisten-Verknüpfungen werden regelmäßig in den App-Hub übernommen. Über das Kontextmenü kannst du Apps starten, schließen oder aus dem Hub entfernen.
- **Rechte Taskleistenbereiche:** Bieten Audio-/Gerätesteuerung, Benachrichtigungen sowie Uhrzeit und Kalender.
- **Master-Menü / Funktionskanal:** Die Administrationskonsole wird über `/admin access <code>` geöffnet. Innerhalb des Kanals sind unter anderem `status`, `events` und `scan` verfügbar. Mit `/call "Alya"`, `/call "Alice"` oder `/call "Cardinal"` wählst du einen Chat.
- **Cardinal-Code-Agent:** Im Funktionskanal `/call "Cardinal"` eingeben. Mit `/workspace auto` sucht Cardinal begrenzt in üblichen NWOS-Projektordnern nach dem NWOS-Quellcode (einschließlich `NWOS.sln` und Cardinal-/Host-Projektdatei) und speichert den gefundenen Ordner als Workspace. Alternativ lässt sich der Pfad manuell mit `/workspace "C:\Pfad\zum\NWOS"` setzen. Danach kann Cardinal passende NWOS-Quelldateien lesen und Änderungsvorschläge vorbereiten. Prüfe den Vorschlag mit `/review <ID>`; erst `ANWENDEN <ID>` schreibt ihn. `/abbrechen <ID>` verwirft ihn. Änderungen sind auf Text-/Quelldateien innerhalb des NWOS-Projektordners beschränkt; Cardinal führt keine Befehle, Builds oder Tests aus. Vorschläge, Diffs und Status bleiben im lokalen Review-Verzeichnis `%LOCALAPPDATA%\NWOS\cardinal-code-review` dauerhaft einsehbar. Passende Quelltextausschnitte und die Aufgabenbeschreibung werden zur Erstellung des Vorschlags an OpenAI gesendet; wahrscheinliche Schlüssel und Secrets werden vorher redigiert. Für den Chat muss `OPENAI_API_KEY` im Cardinal-Prozess verfügbar sein.
- **CAI-Fenster:** Der Taskleistenknopf **CAI** öffnet den eigenständigen Chat außerhalb des Admin-Menüs. Links kannst du **Alya**, **Marc** oder **Alya-Marc** wählen; im Kombimodus antworten beide auf dieselbe Unterhaltung. Der Button **Alice: Systemcheck** startet einen lesenden Diagnosebericht. Alyas, Marcs und Kombi-Unterhaltungen werden getrennt unter `%LOCALAPPDATA%\NWOS\ai-memory` protokolliert und als lokales Kurzprotokoll sowie letzte Nachrichten beim Wiederaufnehmen als Kontext verwendet. Chatnachrichten und Kontext werden an den konfigurierten KI-Anbieter übertragen.

Die Taskleiste fährt ein, wenn der Mauszeiger sie verlässt, und erscheint wieder, wenn der Zeiger den unteren Bildschirmrand berührt. Die **Windows-Taste** öffnet oder schließt das NWOS-Mastermenü; andere Windows-Tastenkombinationen wie Win+E werden weitergereicht.

### Smart Boxes

Smart Boxes sind frei platzierbare, schwebende Ablagefenster für Dateien, Ordner, Verknüpfungen und Apps. Die Einstellungen sind pro Box und global in den NWOS-Einstellungen verfügbar.

- **Erstellen und Verwalten:** Master-Menü → **NWOS-Einstellungen** → **Design** → **Boxen**. Dort lassen sich Boxen erstellen, auswählen, umbenennen, anpassen und dauerhaft löschen.
- **Darstellung und Verhalten:** Name, Transparenz (0–80 %), Farbe im Format `#RRGGBB`, Symbolgröße (16–128 px) sowie das Öffnungsverhalten: **Mit Maus-Hover öffnen/schließen**, **Mit Klick öffnen/schließen**, **Dauerhaft geöffnet** oder **Dauerhaft geschlossen**. Die Darstellung wird sofort übernommen.
- **Passwort / Sichtschutz:** Jede Box kann mit einem Passwort (8–128 Zeichen) gesperrt und wieder entsperrt werden. Gesperrte Boxen zeigen ihre Inhalte nicht an und nehmen keine Änderungen an. Der Sichtschutz versteckt nur die Anzeige in der Box; die verknüpften Dateien bleiben im Explorer erreichbar.
- **Im Box-Fenster:** Die Titelleiste lässt sich zum Verschieben ziehen; die Position wird gespeichert. Der Pfeil-Button pinnt die Box dauerhaft offen bzw. schließt sie wieder. Das Zahnrad öffnet die direkten Box-Einstellungen (Name, Transparenz, Farbe, Symbolgröße, Öffnungsverhalten, Passwort setzen/entfernen und **Box löschen ...** mit Bestätigung). Im Klick-Modus schaltet ein Doppelklick auf die Titelleiste die Box um.
- **Drag & Drop:** Dateien, Ordner, Verknüpfungen und App-Hub-Kacheln lassen sich in eine Box ziehen. Elemente können per Doppelklick oder Kontextmenü **Öffnen** gestartet, über **Aus Box entfernen** entfernt oder zwischen Boxen verschoben werden. Beim Ziehen aus einer Box in den Explorer oder App-Hub wird das Element aus der Quellbox entfernt. Doppelte Einträge werden nicht mehrfach angelegt.
- **Löschen:** Eine Box kann sowohl über das Zahnrad als auch in den NWOS-Einstellungen unter **Design** nach Bestätigung gelöscht werden. Die verknüpften Dateien und Programme bleiben erhalten. Die Box-Daten werden lokal in `%LOCALAPPDATA%\NWOS\smartboxes.json` gespeichert.

### Engine Connect

Engine Connect ist das Multi-Client-Arbeitssystem von NWOS. Es ist standardmäßig deaktiviert und wird im Master-Menü über **Engine Connect** als frei verschiebbares Einstellungsfenster geöffnet.

- **Aktivierung und Status:** Im Panel lässt sich Engine Connect ein- und ausschalten. Angezeigt werden Verbindungsstatus, Gerätename, Port sowie die lokalen LAN-/WLAN-IP-Adressen. Die Einstellungen liegen lokal in `%LOCALAPPDATA%\NWOS\engine-connect.json` (oder im Verzeichnis `NWOS_CONFIG_DIR`).
- **WLAN und USB:** Bei aktiviertem Engine Connect lauscht NWOS standardmäßig auf TCP-Port `47631`; UDP-Port `47632` beantwortet Discovery-Anfragen (`engineconnect.discover` → `engineconnect.announce`). USB-Geräte lassen sich über **USB-Geräte suchen** finden, sofern ADB installiert ist; alternativ verbindet sich ein per USB-Tethering angebundenes Gerät über die angezeigte IP-Adresse.
- **Ausdrückliche Freigabe:** Jedes neue Gerät landet zunächst als ausstehende Anfrage mit sechsstelliger Prüfnummer im Panel. Erst **Zulassen** erzeugt ein Zugangstoken und speichert dessen Hash; **Ablehnen** verwirft die Anfrage. Autorisierte Geräte werden dauerhaft gespeichert, können entfernt werden und müssen sich bei späteren Verbindungen mit ihrem Token anmelden. Unterstützt werden Desktop-PCs, Laptops, Smartphones und Tablets.
- **Erweiterter Bildschirm & Anordnung:** Autorisierte Geräte mit Bildschirmfähigkeit können über **Als Bildschirm** als Erweiterungsbildschirm angefordert werden. Im Bereich **Erweiterter Bildschirm** lässt sich die Anordnung über **Bildschirme anzeigen & anordnen** nach unten aufklappen. Die Ansicht orientiert sich an den Windows-Anzeigeeinstellungen: Alle lokalen Monitore und verbundenen Erweiterungsbildschirme erscheinen als nummerierte Kacheln (die ausgewählte Kachel ist blau hervorgehoben, weitere Kacheln grau). **Identifizieren** blendet auf lokalen Monitoren eine Nummernanzeige ein und sendet `screen.identify` an verbundene Geräte. Kacheln lassen sich anklicken, gedrückt halten und verschieben (mit Raster- und Kantenrasterung); **Anordnung übernehmen** lehnt überlappende Anordnungen ab, wendet die Positionen lokaler Monitore über die Windows-Anzeige-API (`SetDisplayConfig` mit `ChangeDisplaySettingsEx` als Rückfallebene) an und speichert bzw. sendet die Anordnung der Erweiterungsbildschirme (Index, Position, Auflösung) über `screen.extend`. Das Auswahlfeld **Diese Anzeigen erweitern** stellt die lokalen Bildschirme auf **Erweitern**, **Duplizieren** oder **Nur Bildschirm N** um und übernimmt dabei eine gespeicherte lokale Anordnung, sofern vorhanden. Die eigentliche Bildübertragung, Eingabeumleitung und ein virtueller Anzeigentreiber müssen vom Gegenstück bzw. einem passenden Windows-Treiber bereitgestellt werden und sind nicht Teil dieses Repositorys; die Umschaltung der lokalen Anzeigemodi setzt entsprechende Unterstützung durch den Windows-Grafiktreiber voraus.
- **Gemeinsame Ressourcen:** Engine Connect erfasst lokal CPU-Kerne und -Auslastung, freien/gesamten RAM, GPU-Name und VRAM. Für CPU, GPU, RAM und VRAM lassen sich Freigabe und maximaler Anteil konfigurieren. Verbundene Geräte melden ihre Ressourcen über `resource.report`/`heartbeat`. Der Scheduler verteilt Aufgaben nach der Richtlinie **Dynamisch**, **Ausgeglichen** oder **Nur lokal** und bevorzugt Geräte mit passender Fähigkeit und freier Kapazität; die Schaltfläche **Verteilung mit Testaufgabe prüfen** zeigt die aktuelle Entscheidung. Die Ausführung zugewiesener Aufgaben (`task.assign`/`task.result`) übernimmt das jeweilige Gegenstück.
- **Protokoll:** Die Kommunikation zwischen Engine-Connect-Gegenstellen ist zeilenbasiertes JSON über TCP (Nachrichtentypen u. a. `pair.request`, `pair.pending`, `pair.approved`, `pair.rejected`, `auth.request`, `auth.result`, `heartbeat`, `resource.report`, `screen.extend`, `screen.identify`, `screen.status`, `task.assign`, `task.result`, `disconnect`). Es werden keine Daten an Cloud-Dienste gesendet; Verbindungen sind nur im lokalen Netzwerk möglich, solange Engine Connect aktiviert ist.

### Von NWOS zurück zu Windows wechseln

- **Sofort zurück zum Windows-Desktop:** Master-Menü öffnen und **NWOS herunterfahren** wählen. Nach der Sicherheitsabfrage startet NWOS den Windows-Explorer und beendet die NWOS-Oberfläche. Dabei wird der PC nicht heruntergefahren.
- **Dauerhaft wieder die Windows-Shell verwenden:** Wenn NWOS als Windows-Shell registriert wurde, bleibt diese Einstellung für die nächste Anmeldung bestehen. In Windows ein Terminal öffnen und den passenden Befehl ausführen. Für die aktuelle Vollinstallation liegt die Bootstrap-Datei unter `Application`, bei der Legacy-Installation unter `Cardinal`:

  ```powershell
  & "$env:LOCALAPPDATA\Programs\NWOS\Application\NWOS.Bootstrap.Windows.exe" restore-shell
  # Legacy-Installation:
  # & "$env:LOCALAPPDATA\Programs\NWOS\Cardinal\NWOS.Bootstrap.Windows.exe" restore-shell
  ```

  Danach abmelden und erneut anmelden (oder Windows neu starten). Explorer ist dann wieder als Windows-Shell eingetragen. Das Zurücksetzen kann auch vor dem nächsten Login aus einer Eingabeaufforderung erfolgen.

- **NWOS deinstallieren:** `Setup.exe --uninstall` im Projektordner ausführen oder in Windows unter **Einstellungen > Apps** NWOS deinstallieren. Bei einer älteren Quellinstallation steht zusätzlich `NWOS-Uninstall.bat` bereit; dieses Skript stellt eine registrierte Windows-Shell zuerst auf Explorer zurück. NWOS-Daten unter `%LOCALAPPDATA%\NWOS` bleiben standardmäßig erhalten; ihre Löschung ist optional und umfasst auch die Alice-Quarantäne.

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

## 4. Weitere Funktionen der Desktop-Shell

### Desktop-Shell und Taskleiste

- WPF-Taskleiste mit modularen Bereichen für Alya, virtuelle Desktops, Suche, App-Hub, Master-Menü, Audio, Benachrichtigungen und Uhr/Kalender.
- Auto-Hide bei inaktiver Maus und Einfahren bei Berührung des unteren Bildschirmrands.
- Windows-Taste als Umschalter für das Master-Menü; weitere Windows-Tastenkombinationen werden weitergereicht.
- App-Hub mit gespeicherten App-Verknüpfungen, Drag & Drop, Laufzeitindikator und Kontextmenü. Verknüpfungen aus der Windows-Taskleiste werden aus dem benutzerspezifischen TaskBar-Ordner importiert.
- Smart Boxes mit frei verschiebbaren Boxen, gespeicherten Positionen, Hover-/Klick-/Dauerbetrieb, Passwort-Sichtschutz, Farb-/Transparenz-/Symbolgrößenanpassung, Drag & Drop zwischen Explorer, App-Hub und Boxen sowie Löschen per Zahnrad oder in den NWOS-Einstellungen unter **Design**.
- Master-Menü mit Suche, NWOS-Einstellungen, Windows- und Energieeinstellungen, Admin-Funktionskanal, Neustart, Herunterfahren, **NWOS herunterfahren** zum sofortigen Wechsel zum Windows-Desktop, **Update** mit Anzeige der lokalen Version sowie **Engine Connect** für Multi-Client-Arbeit über WLAN/USB.
- Versions- und Updateverwaltung: `version.txt` im Projekt- und Installationsordner, Anzeige und Prüfung über `NwosVersion`/`NwosUpdateService` sowie automatische Update-Prüfung in `AutoUpdate`.
- Shell-Registrierung und Wiederherstellung sind als explizite Bootstrap-Befehle verfügbar; die Registrierung erfolgt nicht automatisch bei der Standardinstallation.

### Cardinal-Module und KI

- **Cardinal:** Verwaltet Module, Berechtigungen und die Named-Pipe-IPC zwischen Diensten und UI.
- **Cardinal-Code-Agent:** Marc leitet NWOS-Entwicklungsaufträge intern über Cardinals berechtigungsgeprüften Nachrichtenweg weiter. Cardinal liest dafür relevante Text-/Quelldateien nur aus dem validierten NWOS-Arbeitsbereich und erstellt Vorschläge mit exakter Ersetzung. Bei Modulfehlern kann Cardinal begrenzte, secret-redigierte Diagnosen ebenfalls als Vorschläge prüfen; gleiche Fehler werden zehn Minuten und insgesamt höchstens fünf Fehlerprüfungen pro Stunde zugelassen. Keine Dateiänderung erfolgt ohne explizites `ANWENDEN <ID>`. Ein dauerhaftes lokales Review speichert Aufgabe, Patch, Prüfschritte, Status und Hashes. Befehle und Tests werden nicht automatisch ausgeführt; Tests bleiben konkrete Vorschläge zur kontrollierten manuellen Ausführung.
- **Alya:** Benutzerkontakt und optionaler OpenAI-Chat.
- **Alice:** Suche, Ereignisse, manuell auslösbarer Sicherheits-Scan und lesender Systemcheck mit verfügbaren Windows-Metriken, Laufwerken, Prozessübersicht und Datei-Heuristiken im überwachten Verzeichnis. Der Check ändert keine Nutzdateien oder Systemeinstellungen; Erkennungen werden lokal im Audit protokolliert. Die Heuristiken ersetzen kein Antivirus-Produkt und scannen nicht das gesamte System.
- **Marc:** Lokale NWOS-Funktionen sowie separater OpenAI-Chat; Chatnachrichten führen keine Datei-, Prozess- oder Systemeinstellungen-Aktionen aus. Im Marc-Modus des CAI-Chats startet `/nwos <Auftrag>` die Übergabe über `marc.developNwos` an Cardinal; es entstehen ausschließlich prüfbare Codevorschläge.
- **Widgets und System Center:** Weitere Modul- und Systemfunktionen, abhängig von der jeweiligen Konfiguration.

## 5. Entwicklung, Tests und manueller Start

### Voraussetzungen

- Windows 10 oder Windows 11, x64
- .NET 8 SDK oder neuer
- Python 3.10+ mit PyInstaller für den `Setup.exe`-Build
- Optional: Visual Studio 2022 oder JetBrains Rider

Im Projektstammverzeichnis bauen:

```powershell
dotnet build NWOS.sln
```

Die Desktop-Shell-Tests ausführen:

```powershell
dotnet test tests\NWOS.DesktopShell.Tests\NWOS.DesktopShell.Tests.csproj
```

Die Engine-Connect-Tests ausführen:

```powershell
dotnet test tests\NWOS.EngineConnect.Tests\NWOS.EngineConnect.Tests.csproj
```

Die Python-Installer- und Portabilitätstests ausführen:

```powershell
python -m unittest discover -s NWOS-Portability\python
```

`Setup.exe` mit der vollständigen WPF-Oberfläche, gebündelter Windows-Laufzeit
und `version.txt` neu bauen:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File NWOS-Portability\python\Build-Setup.ps1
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
│   ├── NWOS.DesktopShell.Ui/       # WPF-Oberfläche, Taskleiste, Smart Boxes, Update-Button, Engine-Connect-Panel
│   ├── NWOS.EngineConnect/         # Engine-Connect-Kern: Autorisierung, LAN/USB, Ressourcen-Scheduler, Protokoll
│   ├── NWOS.DesktopShell/          # Desktop-Shell-Logik, BoxManager und SmartBox
│   ├── NWOS.Core/                  # Gemeinsame Typen, u. a. NwosVersion
│   ├── NWOS.Bootstrap.Windows/     # Einstiegspunkt, Shell- und Startbefehle
│   ├── NWOS.Host/                  # Cardinal-Host
│   ├── NWOS.Ipc/                   # Named-Pipe-Kommunikation
│   ├── NWOS.SystemCenter/          # System Center
│   ├── NWOS.Settings/              # Konfigurationsverwaltung
│   ├── NWOS.ConfigSetup/           # NWOS-Einstellungen inkl. Design und Boxen
│   └── NWOS.WindowsIntegration/    # Windows-Integration
├── NWOS-KISysteme/                 # KI- und Cardinal-Projekte
│   ├── NWOS.Cardinal/              # Modulregistrierung, Routing und Berechtigungen
│   ├── NWOS.Alya/                  # Alya-Modul
│   ├── NWOS.Alice/                 # Alice-Modul
│   └── NWOS.Marc/                  # Marc-Modul
├── AutoUpdate/                     # Quellcode-Updater mit GitHub-Versionsprüfung
├── NWOS-Portability/               # Python-Kern, Android und Setup-Build
├── tests/                           # xUnit-Unit- und Integrationstests
├── version.txt                      # Lokale NWOS-Version, z. B. VPT4 1.2.11.6
├── Setup.exe                        # Gebündelter Windows-Installer
├── Install-NWOS.ps1                 # Installation aus dem Quellcode
└── Uninstall-NWOS.ps1               # Deinstallation
```
