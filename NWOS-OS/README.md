# NWOS OS Prototype

Eigenstaendiger, bootfaehiger Linux-Live-Prototyp (Debian 12 „bookworm“) mit
NWOS-Startbildschirm. Er startet ohne Windows direkt vom USB-Stick bzw. aus
einer VM und ist auf Kompatibilitaet mit Linux- und Windows-Programmen
ausgelegt:

| Anwendung | Technik | Status |
| --- | --- | --- |
| Linux-Programme | natives Debian-Linux | laeuft nativ |
| Windows-Programme (`.exe`) | Wine + winetricks | laeuft ueber Wine (Kompatibilitaet je Programm unterschiedlich) |
| Windows-Spiele | Steam + Proton | laeuft ueber Steam Play/Proton; Anti-Cheat-Spiele oft nicht |
| Linux-Spiele | Steam nativ | laeuft nativ |
| Minecraft Java Edition | Prism Launcher + OpenJDK 17 | laeuft nativ (Launcher wird beim ersten Start geladen, Minecraft selbst nicht mitgeliefert) |
| Minecraft Bedrock Edition | Wine/Steam | nicht getestet, offiziell nicht fuer Linux/Wine freigegeben |

**Wichtig:** Das ist ein Linux-basierter Prototyp mit NWOS-Oberflaeche. Er
enthaelt weder ein eigenes BIOS/UEFI noch einen eigenen Kernel oder eigene
Treiber. Firmware (BIOS/UEFI) bleibt die des Mainboards; der Kernel und die
Hardwaretreiber kommen von Debian Linux.

## Aufbau

```
NWOS-OS/
  build-iso.sh        baut die Hybrid-ISO (BIOS + UEFI) mit debootstrap/mksquashfs/grub-mkrescue
  packages.list       Debian-Paketliste (Xorg, Openbox, NetworkManager, Firmware, Wine, Steam, OpenJDK, ...)
  grub.cfg            Bootmenu (Live, Safe Graphics/nomodeset, Debug)
  overlay/
    opt/nwos/launcher.py           NWOS-Startbildschirm (Tkinter, Vollbild)
    opt/nwos/bin/nwos-prism        Minecraft-Java-Launcher (Prism Launcher AppImage, Download beim ersten Start)
    opt/nwos/bin/nwos-steam        Steam-Start (Linux + Windows-Spiele via Proton)
    opt/nwos/bin/nwos-windows-exe  beliebige Windows-EXE mit Wine starten
    usr/local/bin/nwos-session     X11-Session (Openbox + NWOS-Launcher)
    home/nwos/.bash_profile        automatischer Start der grafischen Sitzung auf tty1
    etc/...                        Autologin, NetworkManager, Live-Konfiguration, sudoers
```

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
  `nmcli`). WLAN-Firmware fuer Intel, Realtek, Atheros und Broadcom ist im
  Image enthalten.
- **Dateien**, **Terminal**, **System**, **Neu starten**, **Herunterfahren**.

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
- **Kein eigenes BIOS, kein eigener Kernel**: Das bleibt ein separates
  Langzeitprojekt; dieser Prototyp zeigt die Machbarkeit eines
  Windows-unabhaengigen Boots mit Linux-Kernel und NWOS-Oberflaeche.
