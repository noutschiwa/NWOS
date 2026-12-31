# NWOS OS Prototype

Eigenstaendiger, bootfaehiger Linux-Live-Prototyp (Debian 12 „bookworm“) mit
NWOS-Startbildschirm und dem **Cardinal-KI-System als NWOS-Systemkern**. Er
startet ohne Windows direkt vom USB-Stick bzw. aus einer VM und ist auf
Kompatibilitaet mit Linux- und Windows-Programmen ausgelegt:

| Anwendung | Technik | Status |
| --- | --- | --- |
| Linux-Programme | natives Debian-Linux | laeuft nativ |
| Windows-Programme (`.exe`) | Wine + winetricks | laeuft ueber Wine (Kompatibilitaet je Programm unterschiedlich) |
| Windows-Spiele | Steam + Proton | laeuft ueber Steam Play/Proton; Anti-Cheat-Spiele oft nicht |
| Linux-Spiele | Steam nativ | laeuft nativ |
| Minecraft Java Edition | Prism Launcher + OpenJDK 17 | laeuft nativ (Launcher wird beim ersten Start geladen, Minecraft selbst nicht mitgeliefert) |
| Minecraft Bedrock Edition | Wine/Steam | nicht getestet, offiziell nicht fuer Linux/Wine freigegeben |

**Wichtig:** Das ist ein Linux-basierter Prototyp mit NWOS-Oberflaeche. Er
enthaelt weder ein eigenes BIOS/UEFI noch einen eigenen Hardware-Kernel oder
eigene Treiber. Firmware (BIOS/UEFI) bleibt die des Mainboards; der
Linux-Kernel und die Hardwaretreiber kommen von Debian Linux. „Kern“ im
NWOS-Sinn ist das Cardinal-System: Es verwaltet Module, Berechtigungen und
alle Systemaktionen der NWOS-Oberflaeche (siehe unten).

## Cardinal als NWOS-Kern

Der vorhandene Python-Kern `NWOS-Portability/python/nwos_portable` (Cardinal)
wird mit ins Live-System kopiert und beim Booten als Systemdienst
`nwos-cardinal.service` unter dem Benutzer `nwos` gestartet:

- **Module:** Cardinal laedt Alice (Systemcheck/Quarantaene), Alya (KI-Chat),
  Marc (Datei-/App-Aktionen), Desktop-Shell, Widgets, System-Center und das
  neue Linux-Modul `nwos.os` (`os_core.py`).
- **Neues OS-Modul `nwos.os`:** WLAN-Suche/-Verbindung (`nmcli`), App- und
  Spielstart (Minecraft/Prism, Steam, Wine, Dateien, Terminal),
  Herunterfahren/Neustart und Systemstatus.
- **Sicherheit:** Die lokale Schnittstelle ist an `127.0.0.1` gebunden,
  authentifiziert sich per HMAC mit einem nur fuer `nwos` lesbaren Schluessel
  (`~/.local/share/nwos/ipc-auth.bin`) und prueft die Cardinal-Scopes. Die
  Web-Oberflaeche laeuft zusaetzlich unter `http://127.0.0.1:47632/`.
- **NWOS-Launcher:** Der Startbildschirm (`launcher.py`) ist eine duenne
  Oberflaeche vor Cardinal. WLAN, App-Start, Energie und Systeminfo gehen als
  authentifizierte Cardinal-Nachrichten an `nwos.os`; nur wenn der Kern nicht
  erreichbar ist, greift der Launcher lokal auf `nmcli`/Direktstart zurueck.
- **KI-Funktionen:** Alya/Marc sind Teil des Kerns. Fuer KI-Chats muss
  entweder `OPENAI_API_KEY` gesetzt oder eine lokale Ollama-Instanz
  (`NWOS_AI_PROVIDER=local`) konfiguriert sein; die Datei `settings.json`
  liegt unter `~/.local/share/nwos/`. Ohne Konfiguration laeuft der Kern
  vollstaendig, nur die KI-Chat-Antworten sind dann nicht verfuegbar.

## Aufbau

```
NWOS-OS/
  build-iso.sh        baut die Hybrid-ISO (BIOS + UEFI) mit debootstrap/mksquashfs/grub-mkrescue
  packages.list       Debian-Paketliste (Xorg, Openbox, NetworkManager, Firmware, Wine, Steam, OpenJDK, ...)
  grub.cfg            Bootmenu (Live, Safe Graphics/nomodeset, Debug)
  overlay/
    opt/nwos/launcher.py           NWOS-Startbildschirm (Tkinter, Vollbild, Cardinal-Client)
    opt/nwos/bin/nwos-prism        Minecraft-Java-Launcher (Prism Launcher AppImage, Download beim ersten Start)
    opt/nwos/bin/nwos-steam        Steam-Start (Linux + Windows-Spiele via Proton)
    opt/nwos/bin/nwos-windows-exe  beliebige Windows-EXE mit Wine starten
    usr/local/bin/nwos-session     X11-Session (Openbox + NWOS-Launcher)
    home/nwos/.bash_profile        automatischer Start der grafischen Sitzung auf tty1
    etc/systemd/system/nwos-cardinal.service  Cardinal-Kern als Systemdienst
    etc/...                        Autologin, NetworkManager, Live-Konfiguration, sudoers
```

Beim ISO-Build wird `NWOS-Portability/python/nwos_portable` nach
`/opt/nwos/lib/nwos_portable` kopiert und der Dienst `nwos-cardinal.service`
aktiviert.

## ISO bauen

Lokal auf einem Linux-Rechner bzw. in einer Linux-VM:

```bash
sudo bash NWOS-OS/build-iso.sh
```

Ergebnis: `NWOS-OS.iso` und `NWOS-OS.iso.sha256` im Projektordner. Benoetigt
werden `debootstrap`, `squashfs-tools`, `xorriso`, `mtools` und
`grub-pc-bin`/`grub-efi-amd64-bin` (werden bei Bedarf automatisch installiert).
Der Build laedt Pakete aus dem Internet und dauert je nach Leitung ca.
10–25 Minuten; die ISO ist etwa 1,5–2,5 GB gross.

Auf Windows gibt es keinen lokalen Linux-Build. Stattdessen baut der
GitHub-Actions-Workflow `.github/workflows/dotnet-desktop.yml` die ISO im Job
`os-iso` auf `ubuntu-latest`:

- bei Pushes auf `main` und manuellen Starts als Workflow-Artefakt `NWOS-OS-ISO`
- bei Tags (`VPT*`) zusaetzlich als Release-Asset `NWOS-OS.iso` und
  `NWOS-OS.iso.sha256`

## Starten

1. ISO auf einen USB-Stick schreiben, z. B. mit Rufus, balenaEtcher oder
   `dd` (`dd if=NWOS-OS.iso of=/dev/sdX bs=4M status=progress`). Der Stick
   muss nicht extra formatiert werden.
2. Ziel-PC im UEFI- oder Legacy-BIOS-Modus vom Stick starten. Bei UEFI muss
   Secure Boot deaktiviert sein (die ISO ist nicht signiert).
3. Im Bootmenu **NWOS OS Prototype (Live)** waehlen. Bei Grafikproblemen
   **Safe Graphics / nomodeset** testen.
4. NWOS startet automatisch als Benutzer `nwos` (Passwort `nwos`, sudo ohne
   Passwort – reiner Prototyp).

## Bedienung im NWOS-Launcher

- **Minecraft**: startet `nwos-prism`. Beim ersten Mal wird die offizielle
  Prism-Launcher-AppImage von GitHub nach `~/Applications/` geladen; danach
  mit Microsoft-/Minecraft-Konto anmelden und Minecraft Java installieren.
- **Steam**: startet Steam (bzw. den Steam-Installer). Windows-Spiele in Steam
  unter *Einstellungen → Kompatibilitaet → Steam Play fuer alle anderen Titel
  aktivieren* einschalten – Proton startet sie dann automatisch.
- **Windows-App**: `.exe` auswaehlen und mit Wine starten. Fuer viele Programme
  hilft vorher **Wine-Konfiguration** (`winetricks --gui`), z. B. zum
  Installieren von `vcrun2022`, `dotnet48` oder `corefonts`.
- **WLAN**: Netzwerk auswaehlen, Passwort eingeben, verbinden (NetworkManager
  `nmcli`, aufgerufen ueber Cardinal `os.wifiScan`/`os.wifiConnect`).
  WLAN-Firmware fuer Intel, Realtek, Atheros und Broadcom ist im Image
  enthalten.
- **Dateien**, **Terminal**, **System**, **Neu starten**, **Herunterfahren** –
  App-Start und Energie laufen ueber Cardinal (`os.launch`, `os.power`), die
  Systeminfo zeigt den Cardinal-Status an. Im Kopf des Launchers steht, ob der
  Cardinal-Kern verbunden ist.

## Kompatibilitaet & Grenzen

- **Windows-Programme** laufen ueber Wine, nicht ueber Windows. Kopierschutz,
  Kernel-Treiber und Anti-Cheat (z. B. Easy Anti-Cheat, BattlEye, Vanguard)
  funktionieren haeufig nicht. Minecraft Java braucht kein Wine und laeuft
  nativ; Minecraft Bedrock ist unter Wine nicht garantiert.
- **Grafiktreiber**: Mesa/OpenGL/Vulkan fuer Intel/AMD und Nouveau fuer
  NVIDIA sind enthalten. Die proprietären NVIDIA-Treiber sind nicht
  mitgeliefert; fuer aktuelle Spiele ggf. nachinstallieren.
- **Kein Installer auf Festplatte**: Die ISO ist ein Live-System. Daten
  bleiben nur mit einem Persistenz-Datentraeger erhalten: eine Partition mit
  Label `persistence` anlegen und dort `persistence.conf` mit `/home` (oder
  `/ union`) ablegen (live-boot Persistence).
- **Erster Start benoetigt Internet** fuer Prism Launcher, Steam und
  Spiele-Downloads. Der Live-Prototyp bringt keine Spiele/Launcher-Dateien
  mit (Lizenzrecht).
- **Kein eigenes BIOS, kein eigener Hardware-Kernel**: Das bleibt ein
  separates Langzeitprojekt; dieser Prototyp zeigt die Machbarkeit eines
  Windows-unabhaengigen Boots mit Linux-Kernel und NWOS-Oberflaeche. Cardinal
  ist der KI-/Systemkern auf Anwendungsebene (Module, Berechtigungen,
  Systemaktionen, Alice/Alya/Marc), ersetzt aber keinen Hardware-Kernel und
  keine Treiber.
