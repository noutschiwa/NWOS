#!/usr/bin/env bash
# Builds the bootable NWOS OS prototype live ISO.
#
# Intended to run as root on Debian/Ubuntu (e.g. GitHub Actions ubuntu-latest
# or any Linux machine). It uses debootstrap, installs the NWOS overlay and
# packages, creates a squashfs, and wraps everything into a hybrid BIOS/UEFI
# ISO with grub-mkrescue.
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
SUITE="${NWOS_SUITE:-bookworm}"
MIRROR="${NWOS_MIRROR:-http://deb.debian.org/debian}"
SECURITY_MIRROR="${NWOS_SECURITY_MIRROR:-http://security.debian.org/debian-security}"
WORK_DIR="${NWOS_BUILD_DIR:-$SCRIPT_DIR/build-iso}"
ROOTFS="$WORK_DIR/rootfs"
ISO_DIR="$WORK_DIR/iso"
OUTPUT="${1:-$REPO_ROOT/NWOS-OS.iso}"

if [ "$(id -u)" -ne 0 ]; then
    echo "Fehler: build-iso.sh muss als root ausgefuehrt werden (sudo bash NWOS-OS/build-iso.sh)." >&2
    exit 1
fi

echo "==> Host-Werkzeuge pruefen"
if ! command -v debootstrap >/dev/null 2>&1 \
    || ! command -v mksquashfs >/dev/null 2>&1 \
    || ! command -v grub-mkrescue >/dev/null 2>&1 \
    || ! command -v xorriso >/dev/null 2>&1 \
    || ! command -v clang >/dev/null 2>&1 \
    || ! command -v lld-link >/dev/null 2>&1; then
    export DEBIAN_FRONTEND=noninteractive
    apt-get update
    apt-get install -y --no-install-recommends \
        debootstrap debian-archive-keyring squashfs-tools xorriso mtools dosfstools \
        grub-pc-bin grub-efi-amd64-bin grub-common clang lld
fi

echo "==> Arbeitsverzeichnis vorbereiten"
rm -rf "$WORK_DIR"
mkdir -p "$ROOTFS" "$ISO_DIR/live" "$ISO_DIR/boot/grub"

echo "==> Debian $SUITE Basis installieren (debootstrap)"
debootstrap \
    --arch=amd64 \
    --variant=minbase \
    --components=main,contrib,non-free,non-free-firmware \
    "$SUITE" "$ROOTFS" "$MIRROR"

cat > "$ROOTFS/etc/apt/sources.list" <<EOF
deb $MIRROR $SUITE main contrib non-free non-free-firmware
deb $MIRROR $SUITE-updates main contrib non-free non-free-firmware
deb $SECURITY_MIRROR $SUITE-security main contrib non-free non-free-firmware
EOF

# 32-bit-Unterstuetzung fuer Wine und Steam
chroot "$ROOTFS" dpkg --add-architecture i386
cp -L /etc/resolv.conf "$ROOTFS/etc/resolv.conf"

cleanup() {
    set +e
    for mountpoint in dev/pts dev proc sys; do
        if mountpoint -q "$ROOTFS/$mountpoint" 2>/dev/null; then
            umount -lf "$ROOTFS/$mountpoint" 2>/dev/null || true
        fi
    done
}
trap cleanup EXIT

echo "==> Pseudo-Dateisysteme einbinden"
mount --bind /dev "$ROOTFS/dev"
mount --bind /dev/pts "$ROOTFS/dev/pts"
mount -t proc proc "$ROOTFS/proc"
mount -t sysfs sys "$ROOTFS/sys"

export DEBIAN_FRONTEND=noninteractive
chroot "$ROOTFS" /usr/bin/env DEBIAN_FRONTEND=noninteractive apt-get update

echo "==> Pakete installieren (NWOS-OS/packages.list)"
mapfile -t PACKAGES < <(grep -v '^[[:space:]]*#' "$SCRIPT_DIR/packages.list" | grep -v '^[[:space:]]*$')
chroot "$ROOTFS" /usr/bin/env DEBIAN_FRONTEND=noninteractive \
    apt-get install -y --no-install-recommends "${PACKAGES[@]}"

echo "==> Benutzer, Locale und System konfigurieren"
chroot "$ROOTFS" sed -i 's/^# *de_DE.UTF-8 UTF-8/de_DE.UTF-8 UTF-8/' /etc/locale.gen
chroot "$ROOTFS" locale-gen de_DE.UTF-8
chroot "$ROOTFS" useradd -m -U -s /bin/bash -G sudo,audio,video,render,input,netdev,plugdev,dialout nwos
echo 'nwos:nwos' | chroot "$ROOTFS" chpasswd
echo "nwos" > "$ROOTFS/etc/hostname"
printf '127.0.0.1\tlocalhost nwos\n' > "$ROOTFS/etc/hosts"
chroot "$ROOTFS" systemctl enable NetworkManager.service
chroot "$ROOTFS" systemctl set-default multi-user.target

echo "==> NWOS-Overlay und Cardinal-Kern kopieren"
cp -a "$SCRIPT_DIR/overlay/." "$ROOTFS/"
mkdir -p "$ROOTFS/opt/nwos/lib"
cp -a "$REPO_ROOT/NWOS-Portability/python/nwos_portable" "$ROOTFS/opt/nwos/lib/nwos_portable"
find "$ROOTFS/opt/nwos/lib" -type d -name '__pycache__' -exec rm -rf {} +
find "$ROOTFS/opt/nwos" "$ROOTFS/usr/local/bin/nwos-session" "$ROOTFS/home/nwos/.bash_profile" \
    "$ROOTFS/etc/sudoers.d/nwos" "$ROOTFS/etc/live/config.conf.d/nwos.conf" \
    "$ROOTFS/etc/systemd/system/getty@tty1.service.d/autologin.conf" \
    "$ROOTFS/etc/systemd/system/nwos-cardinal.service" \
    "$ROOTFS/etc/systemd/system/nwos-drivers.service" \
    "$ROOTFS/etc/default/locale" "$ROOTFS/etc/nwos-release" \
    -type f -exec sed -i 's/\r$//' {} +

chmod 0755 "$ROOTFS/usr/local/bin/nwos-session" "$ROOTFS/opt/nwos/launcher.py"
chmod 0755 "$ROOTFS/opt/nwos/bin/"*
chmod -R a+rX "$ROOTFS/opt/nwos/lib"
chmod 0440 "$ROOTFS/etc/sudoers.d/nwos"
chown root:root "$ROOTFS/etc/sudoers.d/nwos"
chroot "$ROOTFS" systemctl enable nwos-cardinal.service
chroot "$ROOTFS" systemctl enable nwos-drivers.service
NWOS_UID="$(chroot "$ROOTFS" id -u nwos)"
NWOS_GID="$(chroot "$ROOTFS" id -g nwos)"
chown -R "$NWOS_UID:$NWOS_GID" "$ROOTFS/home/nwos"

echo "==> Paket-Caches bereinigen"
chroot "$ROOTFS" apt-get clean
rm -rf "$ROOTFS/var/lib/apt/lists/"* "$ROOTFS/var/cache/apt/archives/"*.deb
rm -f "$ROOTFS/etc/resolv.conf"

echo "==> Pseudo-Dateisysteme aushaengen"
cleanup
trap - EXIT

echo "==> Kernel und Initrd kopieren"
KERNEL_IMAGE="$(find "$ROOTFS/boot" -maxdepth 1 -type f -name 'vmlinuz-*' | sort -V | tail -n 1)"
INITRD_IMAGE="$(find "$ROOTFS/boot" -maxdepth 1 -type f -name 'initrd.img-*' | sort -V | tail -n 1)"
if [ -z "$KERNEL_IMAGE" ] || [ -z "$INITRD_IMAGE" ]; then
    echo "Fehler: Kernel oder Initrd wurde im Rootfs nicht gefunden." >&2
    exit 1
fi
cp -L "$KERNEL_IMAGE" "$ISO_DIR/live/vmlinuz"
cp -L "$INITRD_IMAGE" "$ISO_DIR/live/initrd.img"

echo "==> Squashfs erzeugen (zstd)"
mksquashfs "$ROOTFS" "$ISO_DIR/live/filesystem.squashfs" \
    -noappend -comp zstd -Xcompression-level 15 -quiet
printf '%s\n' "$(du -sx --block-size=1 "$ROOTFS" | cut -f1)" > "$ISO_DIR/live/filesystem.size"
cp "$SCRIPT_DIR/grub.cfg" "$ISO_DIR/boot/grub/grub.cfg"

echo "==> NWOS Firmware Setup (UEFI) bauen"
mkdir -p "$ISO_DIR/EFI/NWOS"
bash "$SCRIPT_DIR/firmware/build-firmware.sh" "$WORK_DIR/nwos-setup.efi"
cp "$WORK_DIR/nwos-setup.efi" "$ISO_DIR/EFI/NWOS/nwos-setup.efi"

echo "==> Hybrid-ISO (BIOS + UEFI) erzeugen"
mkdir -p "$(dirname "$OUTPUT")"
grub-mkrescue -o "$OUTPUT" "$ISO_DIR" 2>&1 | tail -n 20

echo "==> Pruefsumme schreiben"
(
    cd "$(dirname "$OUTPUT")"
    sha256sum "$(basename "$OUTPUT")" > "$(basename "$OUTPUT").sha256"
)

echo "==> Fertig: $OUTPUT ($(du -h "$OUTPUT" | cut -f1))"
if [ "${NWOS_KEEP_BUILD:-0}" != "1" ]; then
    rm -rf "$WORK_DIR"
fi
