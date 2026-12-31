from __future__ import annotations

import argparse
import json
import os
import platform
import subprocess
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Callable, Sequence

STATUS_PATH = Path("/run/nwos/drivers.json")
SYSFS_ROOT = Path("/sys")

CommandRunner = Callable[[Sequence[str], float], tuple[int, str, str]]
OutputWriter = Callable[[str], None]

GPU_MODULES: dict[str, list[str]] = {
    "0x8086": ["i915", "xe"],
    "0x1002": ["amdgpu", "radeon"],
    "0x10de": ["nouveau"],
    "0x1af4": ["virtio-pci", "bochs-drm", "qxl"],
    "0x1234": ["bochs-drm"],
    "0x15ad": ["vmwgfx"],
}

ETHERNET_MODULES: dict[str, list[str]] = {
    "0x8086": ["e1000e", "igb", "ixgbe", "e1000"],
    "0x10ec": ["r8169"],
    "0x14e4": ["tg3", "bnx2"],
    "0x1969": ["alx", "atl1c"],
    "0x1af4": ["virtio_net"],
    "0x15ad": ["vmxnet3"],
}

WIFI_MODULES: dict[str, list[str]] = {
    "0x8086": ["iwlwifi"],
    "0x8087": ["iwlwifi"],
    "0x10ec": ["rtw89_pci", "rtw88_pci", "rtl8xxxu"],
    "0x168c": ["ath11k_pci", "ath10k_pci", "ath9k"],
    "0x17cb": ["ath11k_pci", "ath10k_pci"],
    "0x14e4": ["brcmfmac", "b43"],
    "0x14c3": ["mt7921e", "mt76x2e", "mt76x0e"],
}

DEFAULT_GPU = ["i915", "amdgpu", "radeon", "nouveau", "vmwgfx", "virtio-pci"]
DEFAULT_ETHERNET = ["e1000e", "igb", "r8169", "tg3", "alx", "atl1c", "virtio_net"]
DEFAULT_WIFI = [
    "iwlwifi",
    "ath11k_pci",
    "ath10k_pci",
    "ath9k",
    "rtw89_pci",
    "rtw88_pci",
    "brcmfmac",
    "mt7921e",
]


def _run_command(args: Sequence[str], timeout: float) -> tuple[int, str, str]:
    try:
        completed = subprocess.run(
            list(args),
            capture_output=True,
            text=True,
            timeout=timeout,
            check=False,
            env=_command_environment(),
        )
        return completed.returncode, completed.stdout, completed.stderr
    except FileNotFoundError:
        return 127, "", f"{args[0]} nicht gefunden"
    except subprocess.TimeoutExpired:
        return 124, "", f"{args[0]}: Zeitüberschreitung"
    except OSError as error:
        return 1, "", str(error)


def _command_environment() -> dict[str, str]:
    environment = os.environ.copy()
    environment.setdefault("LC_ALL", "C")
    return environment


def _read_text(path: Path) -> str:
    try:
        return path.read_text(encoding="ascii", errors="ignore").strip()
    except OSError:
        return ""


def _driver_name(entry: Path) -> str:
    driver_link = entry / "driver"
    try:
        if driver_link.exists():
            return driver_link.resolve().name
    except OSError:
        pass
    return ""


def _usb_driver_name(entry: Path) -> str:
    driver = _driver_name(entry)
    if driver:
        return driver
    names: list[str] = []
    try:
        for interface in sorted(entry.glob("*:*")):
            name = _driver_name(interface)
            if name and name not in names:
                names.append(name)
    except OSError:
        pass
    return ", ".join(names)


def _device_name(bus: str, class_number: int, vendor: str) -> str:
    if bus == "pci":
        base = (class_number >> 16) & 0xFF
        subclass = (class_number >> 8) & 0xFF
        if base == 0x03:
            return "Grafikkarte"
        if base == 0x02:
            if subclass == 0x00:
                return "Ethernet-Controller"
            if subclass == 0x80:
                return "WLAN-Controller"
            return "Netzwerkcontroller"
        if base == 0x04:
            return "Audio/Multimedia"
        if base == 0x01:
            if subclass == 0x08:
                return "NVMe-SSD"
            if subclass == 0x06:
                return "SATA-Controller"
            return "Speichercontroller"
        if base == 0x0C and subclass == 0x03:
            return "USB-Controller"
        if base == 0x0D:
            return "Bluetooth-Controller"
        if base == 0x06:
            return "PCI-Bridge"
        return "PCI-Gerät"
    if bus == "usb":
        if class_number == 0x09:
            return "USB-Hub"
        if class_number == 0x03:
            return "USB-HID"
        if class_number == 0x08:
            return "USB-Speicher"
        if class_number == 0xE0:
            return "USB-Wireless/Bluetooth"
        if class_number == 0x0E:
            return "USB-Video"
        if class_number == 0x01:
            return "USB-Audio"
        if class_number == 0x02:
            return "USB-Netzwerk"
        return "USB-Gerät"
    return "Gerät"


def candidate_modules(bus: str, class_code: str, vendor: str) -> list[str]:
    try:
        class_number = int(class_code, 16)
    except ValueError:
        class_number = 0
    if bus == "pci":
        base = (class_number >> 16) & 0xFF
        subclass = (class_number >> 8) & 0xFF
        if base == 0x03:
            return list(GPU_MODULES.get(vendor, DEFAULT_GPU))
        if base == 0x02:
            if subclass == 0x00:
                return list(ETHERNET_MODULES.get(vendor, DEFAULT_ETHERNET))
            return list(WIFI_MODULES.get(vendor, DEFAULT_WIFI))
        if base == 0x04:
            return ["snd_hda_intel", "snd_usb_audio", "snd_sof_pci_intel_tgl"]
        if base == 0x0C and subclass == 0x03:
            return ["xhci_pci", "xhci_hcd", "ehci_pci", "ohci_pci"]
        if base == 0x0D:
            return ["btusb", "btintel", "btrtl"]
        if base == 0x01:
            if subclass == 0x08:
                return ["nvme"]
            if subclass == 0x06:
                return ["ahci"]
            return ["ahci", "nvme", "virtio_blk", "virtio_scsi"]
        return []
    if bus == "usb":
        if class_number == 0xE0:
            return ["btusb", "btintel", "btrtl", "ath3k"]
        if class_number == 0x08:
            return ["usb-storage", "uas"]
        if class_number == 0x03:
            return ["usbhid", "hid_generic"]
        if class_number == 0x0E:
            return ["uvcvideo"]
        if class_number == 0x01:
            return ["snd_usb_audio"]
        if class_number == 0x02:
            return ["cdc_ether", "r8152", "usbnet"]
        return []
    return []


def package_hint(bus: str, class_code: str, vendor: str) -> str:
    try:
        class_number = int(class_code, 16)
    except ValueError:
        class_number = 0
    if bus == "pci":
        base = (class_number >> 16) & 0xFF
        subclass = (class_number >> 8) & 0xFF
        if base == 0x03 and vendor == "0x10de":
            return "nvidia-driver (proprietaer) oder Nouveau"
        if base == 0x02 and subclass != 0x00:
            if vendor in {"0x8086", "0x8087"}:
                return "firmware-iwlwifi"
            if vendor == "0x10ec":
                return "firmware-realtek"
            if vendor in {"0x168c", "0x17cb"}:
                return "firmware-atheros"
            if vendor == "0x14e4":
                return "firmware-brcm80211"
            return "firmware-misc-nonfree"
        if base in {0x02, 0x04, 0x03}:
            return "firmware-misc-nonfree"
    if bus == "usb" and class_number in {0xE0, 0x0E, 0x02}:
        return "firmware-misc-nonfree"
    return ""


def _scan_pci(sysfs_root: Path) -> list[dict[str, Any]]:
    devices: list[dict[str, Any]] = []
    base = sysfs_root / "bus" / "pci" / "devices"
    if not base.is_dir():
        return devices
    for entry in sorted(base.iterdir()):
        class_code = _read_text(entry / "class")
        vendor = _read_text(entry / "vendor")
        device = _read_text(entry / "device")
        if not class_code and not vendor:
            continue
        try:
            class_number = int(class_code, 16)
        except ValueError:
            class_number = 0
        driver = _driver_name(entry)
        devices.append(
            {
                "id": f"pci:{entry.name}",
                "bus": "pci",
                "address": entry.name,
                "name": _device_name("pci", class_number, vendor),
                "vendor": vendor,
                "device": device,
                "class": class_code,
                "driver": driver,
                "candidates": candidate_modules("pci", class_code, vendor),
                "packageHint": package_hint("pci", class_code, vendor),
                "_entry": entry,
            }
        )
    return devices


def _scan_usb(sysfs_root: Path) -> list[dict[str, Any]]:
    devices: list[dict[str, Any]] = []
    base = sysfs_root / "bus" / "usb" / "devices"
    if not base.is_dir():
        return devices
    for entry in sorted(base.iterdir()):
        if ":" in entry.name:
            continue
        id_vendor = _read_text(entry / "idVendor")
        id_product = _read_text(entry / "idProduct")
        if not id_vendor and not id_product:
            continue
        class_text = _read_text(entry / "bDeviceClass")
        try:
            class_number = int(class_text or "0", 16)
        except ValueError:
            class_number = 0
        class_code = f"0x{class_number:06x}"
        vendor = f"0x{id_vendor.lower()}" if id_vendor else ""
        driver = _usb_driver_name(entry)
        devices.append(
            {
                "id": f"usb:{entry.name}",
                "bus": "usb",
                "address": entry.name,
                "name": _device_name("usb", class_number, vendor),
                "vendor": vendor,
                "device": id_product.lower(),
                "class": class_code,
                "driver": driver,
                "candidates": candidate_modules("usb", class_code, vendor),
                "packageHint": package_hint("usb", class_code, vendor),
                "_entry": entry,
            }
        )
    return devices


def scan_devices(sysfs_root: Path = SYSFS_ROOT) -> list[dict[str, Any]]:
    return [*_scan_pci(sysfs_root), *_scan_usb(sysfs_root)]


def _current_driver(device: dict[str, Any]) -> str:
    entry = device.get("_entry")
    if not isinstance(entry, Path):
        return ""
    if device.get("bus") == "usb":
        return _usb_driver_name(entry)
    return _driver_name(entry)


def apply_missing_modules(
    devices: list[dict[str, Any]],
    runner: CommandRunner = _run_command,
) -> list[dict[str, Any]]:
    attempted: list[dict[str, Any]] = []
    for device in devices:
        if device.get("driver"):
            continue
        for module in device.get("candidates", []):
            if not isinstance(module, str) or not module:
                continue
            code, stdout, stderr = runner(["modprobe", module], 20.0)
            detail = (stderr or stdout or "").strip().splitlines()
            attempted.append(
                {
                    "device": device["id"],
                    "module": module,
                    "exitCode": code,
                    "detail": (detail[-1] if detail else "")[:200],
                }
            )
            if code == 0 and _current_driver(device):
                break
    return attempted


def _public_device(device: dict[str, Any]) -> dict[str, Any]:
    driver = device.get("driver", "")
    return {
        "id": device.get("id", ""),
        "bus": device.get("bus", ""),
        "address": device.get("address", ""),
        "name": device.get("name", ""),
        "vendor": device.get("vendor", ""),
        "device": device.get("device", ""),
        "class": device.get("class", ""),
        "driver": driver,
        "status": "ok" if driver else "missing",
        "candidates": list(device.get("candidates", [])),
        "packageHint": device.get("packageHint", ""),
    }


def build_status(
    *,
    runner: CommandRunner = _run_command,
    sysfs_root: Path = SYSFS_ROOT,
    apply: bool = False,
) -> dict[str, Any]:
    devices = scan_devices(sysfs_root)
    attempted: list[dict[str, Any]] = []
    if apply:
        attempted = apply_missing_modules(devices, runner)
        devices = scan_devices(sysfs_root)
    public_devices = [_public_device(device) for device in devices]
    bound = sum(1 for device in public_devices if device["status"] == "ok")
    missing_devices = [device for device in public_devices if device["status"] != "ok"]
    return {
        "available": True,
        "generatedAt": datetime.now(timezone.utc).isoformat(),
        "kernel": platform.release(),
        "platform": platform.system(),
        "applied": apply,
        "attemptedModules": attempted,
        "summary": {
            "total": len(public_devices),
            "bound": bound,
            "missing": len(missing_devices),
        },
        "devices": public_devices,
        "missing": missing_devices,
    }


def write_status(payload: dict[str, Any], path: Path = STATUS_PATH) -> bool:
    try:
        path.parent.mkdir(parents=True, exist_ok=True)
        temporary = path.with_name(path.name + ".tmp")
        temporary.write_text(
            json.dumps(payload, ensure_ascii=False, indent=2, sort_keys=True),
            encoding="utf-8",
        )
        temporary.replace(path)
        return True
    except OSError:
        return False


def read_driver_status(path: Path = STATUS_PATH) -> dict[str, Any]:
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError) as error:
        return {
            "available": False,
            "error": str(error)[:200],
            "summary": {"total": 0, "bound": 0, "missing": 0},
            "devices": [],
            "missing": [],
        }
    if not isinstance(data, dict):
        return {
            "available": False,
            "error": "Ungültige Treiberstatus-Datei",
            "summary": {"total": 0, "bound": 0, "missing": 0},
            "devices": [],
            "missing": [],
        }
    data["available"] = True
    return data


def format_status(payload: dict[str, Any]) -> str:
    if not payload.get("available", True):
        return f"NWOS Driver Setup: Status nicht verfügbar ({payload.get('error', 'unbekannt')})"
    summary = payload.get("summary") if isinstance(payload.get("summary"), dict) else {}
    lines = [
        f"NWOS Driver Setup - Kernel {payload.get('kernel', '?')}",
        (
            f"Geräte: {summary.get('total', 0)} gesamt, "
            f"{summary.get('bound', 0)} mit Kernel-Treiber, "
            f"{summary.get('missing', 0)} offen"
        ),
    ]
    missing = payload.get("missing") if isinstance(payload.get("missing"), list) else []
    if missing:
        lines.append("Offene Geräte:")
        for device in missing:
            hint = device.get("packageHint") or ""
            suffix = f" - Hinweis: {hint}" if hint else ""
            lines.append(
                f"  - {device.get('name', 'Gerät')} ({device.get('vendor', '?')}:"
                f"{device.get('device', '?')}, {device.get('address', '?')}){suffix}"
            )
    else:
        lines.append("Alle erkannten Geräte haben einen Kernel-Treiber.")
    return "\n".join(lines)


def main(
    argv: Sequence[str] | None = None,
    *,
    out: OutputWriter = print,
    runner: CommandRunner = _run_command,
    sysfs_root: Path = SYSFS_ROOT,
    status_path: Path = STATUS_PATH,
) -> int:
    parser = argparse.ArgumentParser(
        prog="nwos-drivers",
        description="NWOS driver setup: detects hardware and loads matching Linux kernel modules.",
    )
    parser.add_argument("--apply", action="store_true", help="fehlende Kernel-Module per modprobe laden")
    parser.add_argument("--write-status", action="store_true", help=f"Status nach {status_path} schreiben")
    parser.add_argument("--json", action="store_true", help="JSON statt Text ausgeben")
    parser.add_argument("--status", action="store_true", help="gespeicherten Status lesen statt neu zu scannen")
    args = parser.parse_args(list(argv) if argv is not None else None)

    if args.status:
        payload = read_driver_status(status_path)
    else:
        payload = build_status(runner=runner, sysfs_root=sysfs_root, apply=args.apply)
        if args.write_status or args.apply:
            write_status(payload, status_path)

    if args.json:
        out(json.dumps(payload, ensure_ascii=False, indent=2, sort_keys=True))
    else:
        out(format_status(payload))
    return 0 if payload.get("available", True) else 1


if __name__ == "__main__":
    raise SystemExit(main())
