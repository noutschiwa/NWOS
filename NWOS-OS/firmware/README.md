# NWOS Firmware Setup (UEFI)

`nwos_setup.c` ist eine eigenstaendige x86_64-UEFI-Anwendung (kein Betriebssystem,
keine Bibliotheken) und wird als `nwos-setup.efi` gebaut. Sie ist das
NWOS-Firmware-Setup und der NWOS-Bootmanager:

- startet vor dem Linux-Kernel und zeigt ein BIOS-aehnliches Setup-Menue
  (Firmware-Hersteller, UEFI-Version, Secure-Boot-Status, RAM, Speicherbereiche),
- verwaltet NWOS-Booteinstellungen (Auto-Start, Startverzoegerung 0/1/3/5/10 s,
  bevorzugte Boot-Datei) im UEFI-NVRAM (`NwosSetup`-Variable),
- startet den NWOS-Bootloader (`\EFI\NWOS\grubx64.efi`, `\EFI\NWOS\bootx64.efi`,
  `\EFI\BOOT\BOOTX64.EFI`, `\EFI\BOOT\grubx64.efi`) per `LoadImage`/`StartImage`,
- kann per `OsIndications` (`EFI_OS_INDICATIONS_BOOT_TO_FW_UI`) ins
  Mainboard-UEFI neu starten und den PC herunterfahren/neustarten,
- schreibt Debug-Meldungen optional auf COM1 (115200 8N1).

## Wichtige Abgrenzung

Das ist **kein Ersatz fuer das Mainboard-BIOS/UEFI**. Die Firmware auf dem
Mainboard initialisiert Hardware, Speicher und startet den Bootloader; sie
kann nicht durch eine normale Anwendung ersetzt oder installiert werden.
`nwos-setup.efi` ist ein UEFI-Bootmanager/Setup fuer NWOS, der von der
vorhandenen UEFI-Firmware geladen wird. Ein eigenes Hardware-BIOS bzw. ein
eigener Boot-Kern fuer Legacy-BIOS waere ein eigenes Firmware-Projekt.

## Bauen

```bash
# Debian/Ubuntu: apt-get install -y clang lld
bash NWOS-OS/firmware/build-firmware.sh

# Alternativ mit zig (falls kein clang/lld vorhanden ist):
zig cc -target x86_64-windows-gnu -ffreestanding -fno-stack-protector \
  -mno-red-zone -fno-builtin -fshort-wchar -std=c11 -O2 -Wall -Wextra \
  -nostdlib -Wl,/subsystem:efi_application \
  -o nwos-setup.efi NWOS-OS/firmware/nwos_setup.c
```

`NWOS-OS/build-iso.sh` baut `nwos-setup.efi` automatisch mit und legt sie
unter `/EFI/NWOS/nwos-setup.efi` auf der ISO ab. Im GRUB-Bootmenue erscheint
unter UEFI der Eintrag **NWOS Firmware Setup (UEFI)**; er startet das Setup per
`chainloader`. Von dort aus kann der Auto-Start aktiviert oder das Setup-Menue
aufgerufen werden.

## Bedienung

- Pfeiltasten hoch/runter: Eintrag waehlen
- Enter oder Links/Rechts: Einstellung aendern / Aktion ausfuehren
- Esc: NWOS starten
- Bei aktivem Auto-Start laeuft ein Countdown; eine beliebige Taste oeffnet
  das Setup-Menue vorzeitig.

Die Einstellungen werden erst mit **Einstellungen speichern** in den
UEFI-NVRAM geschrieben. Manche Mainboards/Secure-Boot-Konfigurationen
verweigern das Schreiben eigener NVRAM-Variablen; dann erscheint eine
Fehlermeldung und die Einstellungen gelten nur fuer die laufende Sitzung.
