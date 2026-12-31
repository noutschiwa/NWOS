#!/usr/bin/env bash
# Builds the NWOS Firmware Setup UEFI application (nwos-setup.efi).
#
# Requires clang + lld-link (Debian/Ubuntu: apt install clang lld) or zig.
# Usage: bash NWOS-OS/firmware/build-firmware.sh [output.efi]
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
OUTPUT="${1:-$SCRIPT_DIR/nwos-setup.efi}"
SOURCE="$SCRIPT_DIR/nwos_setup.c"

if [ ! -f "$SOURCE" ]; then
    echo "Fehler: $SOURCE nicht gefunden." >&2
    exit 1
fi

mkdir -p "$(dirname "$OUTPUT")"

if command -v clang >/dev/null 2>&1 && command -v lld-link >/dev/null 2>&1; then
    TMP_DIR="$(mktemp -d)"
    trap 'rm -rf "$TMP_DIR"' EXIT
    clang \
        -target x86_64-unknown-windows \
        -ffreestanding -fno-stack-protector -mno-red-zone -fno-builtin \
        -fshort-wchar -std=c11 -O2 -Wall -Wextra \
        -c "$SOURCE" -o "$TMP_DIR/nwos_setup.o"
    lld-link \
        /subsystem:efi_application \
        /entry:EfiMain \
        /nodefaultlib \
        /out:"$OUTPUT" \
        "$TMP_DIR/nwos_setup.o"
elif command -v zig >/dev/null 2>&1; then
    zig cc \
        -target x86_64-windows-gnu \
        -ffreestanding -fno-stack-protector -mno-red-zone -fno-builtin \
        -fshort-wchar -std=c11 -O2 -Wall -Wextra \
        -nostdlib -Wl,/subsystem:efi_application \
        -o "$OUTPUT" "$SOURCE"
else
    echo "Fehler: clang+lld-link oder zig wird zum Bauen von nwos-setup.efi benoetigt." >&2
    echo "Debian/Ubuntu: apt-get install -y clang lld" >&2
    exit 1
fi

if [ ! -s "$OUTPUT" ]; then
    echo "Fehler: $OUTPUT wurde nicht erzeugt." >&2
    exit 1
fi

echo "==> Firmware-Setup gebaut: $OUTPUT ($(wc -c < "$OUTPUT") Bytes)"
