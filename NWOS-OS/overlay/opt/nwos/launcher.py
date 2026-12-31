#!/usr/bin/env python3
"""NWOS OS Prototype launcher.

Compact X11/Tkinter shell that boots into a branded NWOS start screen and
starts Linux applications natively, Windows programs/games through Wine or
Steam/Proton, and Minecraft Java through Prism Launcher.
"""
from __future__ import annotations

import asyncio
import json
import os
import platform
import shutil
import subprocess
import sys
import threading
from datetime import datetime
from pathlib import Path

try:
    import tkinter as tk
    from tkinter import filedialog, messagebox
except Exception as error:  # pragma: no cover - depends on system Tk
    print(f"NWOS: Tkinter konnte nicht geladen werden: {error}", file=sys.stderr)
    raise SystemExit(1)

NWOS_VERSION = "VPT4 1.4.1.1"
BIN_DIR = Path("/opt/nwos/bin")
LOG_PATH = Path("/tmp/nwos-launcher.log")
CARDINAL_LIB_DIR = Path("/opt/nwos/lib")
CARDINAL_TARGET = "nwos.os"
CARDINAL_HOST = "127.0.0.1"
CARDINAL_PORT = 47631

if CARDINAL_LIB_DIR.is_dir() and str(CARDINAL_LIB_DIR) not in sys.path:
    sys.path.insert(0, str(CARDINAL_LIB_DIR))

BG = "#05070d"
PANEL = "#0d1424"
PANEL_HOVER = "#16213a"
ACCENT = "#22d3ee"
ACCENT_DIM = "#0e7490"
TEXT = "#e5f3ff"
MUTED = "#7c93b5"
DANGER = "#ef4444"
SUCCESS = "#22c55e"


def log(message: str) -> None:
    try:
        with LOG_PATH.open("a", encoding="utf-8") as handle:
            handle.write(f"[{datetime.now().isoformat(timespec='seconds')}] {message}\n")
    except OSError:
        pass


def run_detached(args: list[str], *, sudo: bool = False) -> None:
    command = (["sudo", "-n"] if sudo else []) + args
    try:
        log("start: " + " ".join(command))
        subprocess.Popen(
            command,
            stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            start_new_session=True,
        )
    except OSError as error:
        messagebox.showerror("NWOS", f"Programm konnte nicht gestartet werden:\n{command[0]}\n\n{error}")


def cardinal_call(message_type: str, payload: dict | None = None, *, timeout: float = 30.0) -> dict | None:
    """Sends an authenticated request to the Cardinal OS core.

    Returns the JSON object from the Cardinal response, or None when the core
    is not reachable or rejects the request. Callers fall back to local
    commands in that case so the live prototype stays usable.
    """
    try:
        from nwos_portable import (
            CardinalIpcClient,
            ModuleMessage,
            ModuleMessageOutcome,
            PermissionScope,
            load_or_create_secret,
        )
    except Exception as error:
        log(f"cardinal import failed: {error}")
        return None
    try:
        client = CardinalIpcClient(
            CARDINAL_HOST,
            CARDINAL_PORT,
            load_or_create_secret(),
            connect_timeout=2.5,
            request_timeout=timeout,
        )
        message = ModuleMessage.create(
            "nwos.oslauncher",
            CARDINAL_TARGET,
            message_type,
            json.dumps(payload or {}, separators=(",", ":")),
            PermissionScope.NONE,
        )

        async def send():
            return await client.send(message)

        result = asyncio.run(send())
    except Exception as error:
        log(f"cardinal call {message_type} failed: {error}")
        return None
    if result.outcome != ModuleMessageOutcome.DELIVERED or result.response is None:
        log(
            f"cardinal call {message_type} rejected: "
            f"outcome={result.outcome} reason={result.reason}"
        )
        return None
    try:
        data = json.loads(result.response.payload_json)
    except Exception as error:
        log(f"cardinal call {message_type} returned invalid JSON: {error}")
        return None
    return data if isinstance(data, dict) else None


def parse_nmcli_wifi(output: str) -> list[tuple[str, str]]:
    networks: dict[str, str] = {}
    for line in output.splitlines():
        if not line.strip():
            continue
        fields: list[str] = []
        current: list[str] = []
        escaped = False
        for character in line:
            if escaped:
                current.append(character)
                escaped = False
            elif character == "\\":
                escaped = True
            elif character == ":":
                fields.append("".join(current))
                current = []
            else:
                current.append(character)
        fields.append("".join(current))
        if len(fields) < 2:
            continue
        ssid = fields[0].strip()
        security = fields[1].strip()
        if ssid:
            networks.setdefault(ssid, security)
    return sorted(networks.items(), key=lambda item: item[0].lower())


class NwosLauncher(tk.Tk):
    def __init__(self) -> None:
        super().__init__()
        self.title("NWOS")
        self.configure(bg=BG)
        self.attributes("-fullscreen", True)
        try:
            self.bind("<Escape>", lambda _event: None)
        except tk.TclError:
            pass

        self.clock_label = tk.Label(self, bg=BG, fg=TEXT, font=("DejaVu Sans", 13, "bold"))
        self.network_label = tk.Label(self, bg=BG, fg=MUTED, font=("DejaVu Sans", 10))
        self.core_label: tk.Label | None = None
        self._core_connected = False
        self._wifi_window: WifiWindow | None = None
        self._build_layout()
        self._update_clock()
        self._refresh_core_status()
        self._refresh_network_status()
        self.after(1500, self._maybe_prompt_wifi)
        self.protocol("WM_DELETE_WINDOW", lambda: None)

    def _build_layout(self) -> None:
        header = tk.Frame(self, bg=BG, padx=48, pady=28)
        header.pack(fill="x")
        brand = tk.Frame(header, bg=BG)
        brand.pack(side="left")
        tk.Label(
            brand,
            text="NWOS",
            bg=BG,
            fg=ACCENT,
            font=("DejaVu Sans", 34, "bold"),
        ).pack(anchor="w")
        tk.Label(
            brand,
            text=f"OS Prototype {NWOS_VERSION} · Linux · Windows & Linux Apps",
            bg=BG,
            fg=MUTED,
            font=("DejaVu Sans", 11),
        ).pack(anchor="w")
        self.core_label = tk.Label(
            brand,
            text="Cardinal-Kern: verbinde ...",
            bg=BG,
            fg=MUTED,
            font=("DejaVu Sans", 10),
        )
        self.core_label.pack(anchor="w", pady=(6, 0))
        self.clock_label.pack(side="right")

        content = tk.Frame(self, bg=BG, padx=48, pady=8)
        content.pack(fill="both", expand=True)
        for column in range(3):
            content.grid_columnconfigure(column, weight=1, uniform="tile")
        for row in range(3):
            content.grid_rowconfigure(row, weight=1, uniform="tile")

        tiles = [
            ("Minecraft", "Java Edition · Prism Launcher", self._launch_minecraft),
            ("Steam", "Linux- & Windows-Spiele (Proton)", self._launch_steam),
            ("Windows-App", "EXE mit Wine starten", self._launch_windows_exe),
            ("Dateien", "Dateimanager (PCManFM)", self._launch_files),
            ("Terminal", "xterm", self._launch_terminal),
            ("WLAN", "Netzwerk einrichten (NetworkManager)", self._open_wifi),
            ("System", "Über diesen NWOS-Prototyp", self._show_system_info),
            ("Treiber", "Hardware & Linux-Kernel-Module", self._show_driver_info),
            ("Wine-Konfiguration", "Windows-Umgebung einrichten", self._launch_winecfg),
        ]
        for index, (title, subtitle, command) in enumerate(tiles):
            row, column = divmod(index, 4)
            self._create_tile(content, title, subtitle, command, row, column)

        footer = tk.Frame(self, bg=BG, padx=48, pady=24)
        footer.pack(fill="x")
        tk.Button(
            footer,
            text="Herunterfahren",
            command=lambda: self._power("poweroff"),
            bg=PANEL,
            fg=DANGER,
            activebackground=PANEL_HOVER,
            activeforeground=DANGER,
            relief="flat",
            bd=0,
            padx=22,
            pady=12,
            font=("DejaVu Sans", 11, "bold"),
            cursor="hand2",
        ).pack(side="right")
        tk.Button(
            footer,
            text="Neu starten",
            command=lambda: self._power("reboot"),
            bg=PANEL,
            fg=TEXT,
            activebackground=PANEL_HOVER,
            activeforeground=ACCENT,
            relief="flat",
            bd=0,
            padx=22,
            pady=12,
            font=("DejaVu Sans", 11, "bold"),
            cursor="hand2",
        ).pack(side="right", padx=(0, 12))
        self.network_label.pack(side="left")

    def _create_tile(self, parent: tk.Frame, title: str, subtitle: str, command, row: int, column: int) -> None:
        outer = tk.Frame(parent, bg=PANEL, highlightthickness=1, highlightbackground="#17304d")
        outer.grid(row=row, column=column, sticky="nsew", padx=10, pady=10)
        outer.grid_rowconfigure(0, weight=1)
        outer.grid_columnconfigure(0, weight=1)

        inner = tk.Frame(outer, bg=PANEL, padx=26, pady=22, cursor="hand2")
        inner.grid(row=0, column=0, sticky="nsew")
        title_label = tk.Label(
            inner,
            text=title,
            bg=PANEL,
            fg=TEXT,
            font=("DejaVu Sans", 20, "bold"),
            anchor="w",
            cursor="hand2",
        )
        title_label.pack(anchor="w", pady=(18, 6))
        subtitle_label = tk.Label(
            inner,
            text=subtitle,
            bg=PANEL,
            fg=MUTED,
            font=("DejaVu Sans", 10),
            anchor="w",
            justify="left",
            wraplength=360,
            cursor="hand2",
        )
        subtitle_label.pack(anchor="w")
        accent = tk.Frame(inner, bg=ACCENT_DIM, height=3, width=72)
        accent.pack(anchor="w", pady=(22, 0))

        widgets = (outer, inner, title_label, subtitle_label, accent)

        def on_enter(_event=None) -> None:
            for widget in widgets:
                widget.configure(bg=PANEL_HOVER)

        def on_leave(_event=None) -> None:
            for widget in widgets:
                widget.configure(bg=PANEL)

        for widget in widgets:
            widget.bind("<Enter>", on_enter)
            widget.bind("<Leave>", on_leave)
            widget.bind("<Button-1>", lambda _event, action=command: action())

    def _update_clock(self) -> None:
        now = datetime.now()
        weekdays = ["Mo", "Di", "Mi", "Do", "Fr", "Sa", "So"]
        self.clock_label.configure(text=f"{weekdays[now.weekday()]}, {now:%d.%m.%Y}  {now:%H:%M}")
        self.after(1000, self._update_clock)

    def _refresh_core_status(self) -> None:
        def worker() -> None:
            status = cardinal_call("os.getStatus", timeout=8)
            self.after(0, lambda: self._apply_core_status(status))

        threading.Thread(target=worker, daemon=True).start()
        self.after(15000, self._refresh_core_status)

    def _apply_core_status(self, status: dict | None) -> None:
        if self.core_label is None:
            return
        try:
            if status and status.get("core"):
                self._core_connected = True
                self.core_label.configure(
                    text=f"Cardinal-Kern: verbunden · Linux-Kernel {status.get('kernel', '?')}",
                    fg=SUCCESS,
                )
            else:
                self._core_connected = False
                self.core_label.configure(
                    text="Cardinal-Kern: nicht erreichbar (lokaler Fallback)",
                    fg=DANGER,
                )
        except tk.TclError:
            pass

    def _refresh_network_status(self) -> None:
        def worker() -> None:
            text = "Netzwerk: unbekannt"
            status = cardinal_call("os.wifiStatus", timeout=8)
            if status is not None and status.get("available"):
                if status.get("connected"):
                    connected = str(status.get("connection") or "")
                    text = f"Netzwerk: verbunden ({connected})" if connected else "Netzwerk: verbunden"
                else:
                    text = "Netzwerk: nicht verbunden – WLAN-Kachel öffnen"
            else:
                try:
                    result = subprocess.run(
                        ["nmcli", "-t", "-f", "STATE", "general"],
                        capture_output=True,
                        text=True,
                        timeout=8,
                        check=False,
                    )
                    state = result.stdout.strip()
                    connected = self._nmcli_connection_name()
                    if state.startswith("connected") and connected:
                        text = f"Netzwerk: verbunden ({connected})"
                    elif state.startswith("connected"):
                        text = "Netzwerk: verbunden"
                    else:
                        text = "Netzwerk: nicht verbunden – WLAN-Kachel öffnen"
                except (OSError, subprocess.SubprocessError):
                    text = "Netzwerk: nmcli nicht verfügbar"
            self.after(0, lambda: self.network_label.configure(text=text))

        threading.Thread(target=worker, daemon=True).start()
        self.after(15000, self._refresh_network_status)

    @staticmethod
    def _nmcli_connection_name() -> str:
        try:
            result = subprocess.run(
                ["nmcli", "-t", "-f", "NAME", "connection", "show", "--active"],
                capture_output=True,
                text=True,
                timeout=8,
                check=False,
            )
        except (OSError, subprocess.SubprocessError):
            return ""
        names = [line.strip() for line in result.stdout.splitlines() if line.strip()]
        for name in names:
            if name and not name.lower().startswith("lo"):
                return name
        return ""

    def _launch_via_core(self, application: str, fallback: list[str], *, path: str | None = None) -> None:
        """Starts an application through the Cardinal OS core, falling back locally."""
        def worker() -> None:
            payload: dict[str, str] = {"application": application}
            if path:
                payload["path"] = path
            result = cardinal_call("os.launch", payload, timeout=15)
            if result is not None and result.get("pid") is not None:
                log(f"cardinal launched {application}: pid={result.get('pid')}")
                return
            log(f"cardinal launch failed for {application}; using local fallback")
            self.after(0, lambda: run_detached(fallback))

        threading.Thread(target=worker, daemon=True).start()

    def _launch_minecraft(self) -> None:
        self._launch_via_core("minecraft", [str(BIN_DIR / "nwos-prism")])

    def _launch_steam(self) -> None:
        self._launch_via_core("steam", [str(BIN_DIR / "nwos-steam")])

    def _launch_files(self) -> None:
        self._launch_via_core("files", ["pcmanfm"])

    def _launch_terminal(self) -> None:
        self._launch_via_core("terminal", ["xterm"])

    def _launch_winecfg(self) -> None:
        self._launch_via_core("winecfg", ["winetricks", "--gui"])

    def _launch_windows_exe(self) -> None:
        path = filedialog.askopenfilename(
            title="Windows-Programm oder Spiel auswählen",
            filetypes=[("Windows-Programme", "*.exe *.msi *.bat *.cmd"), ("Alle Dateien", "*.*")],
        )
        if not path:
            return
        log(f"windows exe: {path}")
        self._launch_via_core(
            "windows-exe",
            [str(BIN_DIR / "nwos-windows-exe"), path],
            path=path,
        )

    def _open_wifi(self) -> None:
        if self._wifi_window is not None and self._wifi_window.winfo_exists():
            self._wifi_window.lift()
            return
        self._wifi_window = WifiWindow(self)

    def _maybe_prompt_wifi(self) -> None:
        """Fragt beim ersten Start automatisch nach WLAN, wenn keine Verbindung besteht."""
        def worker() -> None:
            connected = False
            status = cardinal_call("os.wifiStatus", timeout=8)
            if status is not None and status.get("available"):
                connected = bool(status.get("connected"))
            else:
                try:
                    result = subprocess.run(
                        ["nmcli", "-t", "-f", "STATE", "general"],
                        capture_output=True,
                        text=True,
                        timeout=8,
                        check=False,
                    )
                    connected = result.stdout.strip().startswith("connected")
                except (OSError, subprocess.SubprocessError):
                    pass
            if not connected:
                self.after(0, self._open_wifi)

        threading.Thread(target=worker, daemon=True).start()

    def _show_system_info(self) -> None:
        kernel = platform.release()
        try:
            with open("/etc/nwos-release", encoding="utf-8") as handle:
                release = handle.read().strip()
        except OSError:
            release = "NWOS OS Prototype"

        def worker() -> None:
            status = cardinal_call("os.getStatus", timeout=8)
            self.after(0, lambda: self._show_system_info_dialog(release, kernel, status))

        threading.Thread(target=worker, daemon=True).start()

    def _show_driver_info(self) -> None:
        def worker() -> None:
            status = cardinal_call("os.driversStatus", timeout=8)
            if status is None or not status.get("available"):
                try:
                    completed = subprocess.run(
                        [str(BIN_DIR / "nwos-drivers"), "--json"],
                        capture_output=True,
                        text=True,
                        timeout=25,
                        check=False,
                    )
                    if completed.returncode == 0:
                        parsed = json.loads(completed.stdout)
                        if isinstance(parsed, dict):
                            status = parsed
                except (OSError, subprocess.SubprocessError, ValueError):
                    status = None
            self.after(0, lambda: self._show_driver_dialog(status))

        threading.Thread(target=worker, daemon=True).start()

    def _show_driver_dialog(self, status: dict | None) -> None:
        if not status or not status.get("available"):
            messagebox.showinfo(
                "NWOS Treiber",
                "Treiberstatus ist noch nicht verfügbar.\n\n"
                "Der Dienst nwos-drivers.service erzeugt ihn beim Start.\n"
                "In einer Konsole prüft `nwos-drivers` die Hardware erneut.",
            )
            return
        summary = status.get("summary") if isinstance(status.get("summary"), dict) else {}
        missing = status.get("missing") if isinstance(status.get("missing"), list) else []
        lines = [
            f"Linux-Kernel: {status.get('kernel', '?')}",
            (
                f"Geräte: {summary.get('total', 0)} erkannt · "
                f"{summary.get('bound', 0)} mit Kernel-Treiber · "
                f"{summary.get('missing', 0)} offen"
            ),
            "",
        ]
        if missing:
            lines.append("Offene Geräte:")
            for device in missing[:14]:
                if not isinstance(device, dict):
                    continue
                hint = str(device.get("packageHint") or "kein passendes Kernel-Modul gebunden")
                lines.append(
                    f"• {device.get('name', 'Gerät')} "
                    f"({device.get('vendor', '?')}:{device.get('device', '?')}) – {hint}"
                )
            if len(missing) > 14:
                lines.append(f"… und {len(missing) - 14} weitere")
            lines.append("")
        else:
            lines.append("Alle erkannten Geräte haben einen Linux-Kernel-Treiber.")
            lines.append("")
        lines.append(
            "NWOS lädt beim Start passende Linux-Kernel-Module und Firmware\n"
            "(Dienst nwos-drivers.service). Die Treiber stammen aus dem\n"
            "Debian-Linux-Kernel – NWOS enthält keine eigenen Hardware-Treiber.\n"
            "Hardware, für die der Kernel keinen Treiber/Firmware enthält, kann\n"
            "nicht durch eine einfache Zusatzdatei unterstützt werden; dafür\n"
            "wird ein passendes Kernel-Modul oder Firmware-Paket benötigt."
        )
        messagebox.showinfo("NWOS Treiber", "\n".join(lines))

    def _show_system_info_dialog(self, release: str, kernel: str, status: dict | None) -> None:
        drivers_text = "Treiber: Status nicht verfügbar"
        if status and status.get("core"):
            core_text = (
                f"Cardinal-Kern: verbunden ({status.get('core')}, "
                f"Modul {status.get('moduleId')})"
            )
            network = status.get("network") if isinstance(status.get("network"), dict) else {}
            if network.get("connected"):
                network_text = f"Netzwerk: verbunden ({network.get('connection') or network.get('state')})"
            else:
                network_text = f"Netzwerk: {network.get('state') or 'nicht verbunden'}"
            drivers = status.get("drivers") if isinstance(status.get("drivers"), dict) else {}
            summary = drivers.get("summary") if isinstance(drivers.get("summary"), dict) else {}
            if drivers.get("available") and summary:
                drivers_text = (
                    f"Treiber: {summary.get('bound', 0)}/{summary.get('total', 0)} Geräte "
                    f"mit Kernel-Treiber ({summary.get('missing', 0)} offen)"
                )
        else:
            core_text = "Cardinal-Kern: nicht erreichbar (lokaler Fallback)"
            network_text = "Netzwerk: unbekannt"
        messagebox.showinfo(
            "Über NWOS",
            f"{release}\n"
            f"NWOS-Version: {NWOS_VERSION}\n"
            f"Kernel: {kernel} ({platform.machine()})\n"
            f"{core_text}\n"
            f"{network_text}\n"
            f"{drivers_text}\n\n"
            "Der NWOS-Systemkern Cardinal verwaltet Module, Berechtigungen und\n"
            "die Aktionen WLAN, App-Start und Energie über eine lokale,\n"
            "authentifizierte Schnittstelle. Kernel und Treiber stammen von Debian Linux;\n"
            "NWOS lädt passende Kernel-Module beim Start automatisch.\n\n"
            "Linux-Programme laufen nativ.\n"
            "Windows-Programme und -Spiele laufen über Wine bzw. Steam/Proton.\n"
            "Minecraft Java läuft nativ über Prism Launcher + OpenJDK.\n\n"
            "Hinweis: Anti-Cheat-Spiele (z. B. mit Kernel-Treibern) laufen\n"
            "unter Linux/Wine oft nicht.",
        )

    def _power(self, action: str) -> None:
        label = "herunterfahren" if action == "poweroff" else "neu starten"
        if not messagebox.askyesno("NWOS", f"PC wirklich {label}?"):
            return
        core_action = "shutdown" if action == "poweroff" else "reboot"

        def worker() -> None:
            result = cardinal_call("os.power", {"action": core_action}, timeout=20)
            if result is not None and result.get("accepted"):
                log(f"cardinal power action accepted: {core_action}")
                return
            log(f"cardinal power action failed; using local fallback: {core_action}")
            self.after(0, lambda: run_detached(["systemctl", action], sudo=True))

        threading.Thread(target=worker, daemon=True).start()


class WifiWindow(tk.Toplevel):
    def __init__(self, master: NwosLauncher) -> None:
        super().__init__(master)
        self.title("NWOS WLAN")
        self.configure(bg=BG)
        self.geometry("620x520")
        self.transient(master)
        self.grab_set()

        tk.Label(
            self,
            text="WLAN einrichten",
            bg=BG,
            fg=ACCENT,
            font=("DejaVu Sans", 20, "bold"),
            padx=24,
            pady=18,
        ).pack(anchor="w")
        tk.Label(
            self,
            text="Netzwerk auswählen, Passwort eingeben und verbinden.\n"
            "Die Treiber sind im Live-System enthalten; das Internet wird für\n"
            "Steam, Prism Launcher und Spiele-Downloads benötigt.",
            bg=BG,
            fg=MUTED,
            font=("DejaVu Sans", 10),
            justify="left",
            padx=24,
        ).pack(anchor="w")

        list_frame = tk.Frame(self, bg=BG, padx=24, pady=12)
        list_frame.pack(fill="both", expand=True)
        self.listbox = tk.Listbox(
            list_frame,
            bg=PANEL,
            fg=TEXT,
            selectbackground=ACCENT_DIM,
            selectforeground=TEXT,
            highlightthickness=0,
            bd=0,
            font=("DejaVu Sans", 11),
            activestyle="none",
        )
        self.listbox.pack(fill="both", expand=True)
        self.networks: list[tuple[str, str]] = []

        controls = tk.Frame(self, bg=BG, padx=24, pady=12)
        controls.pack(fill="x")
        tk.Label(controls, text="Passwort:", bg=BG, fg=TEXT, font=("DejaVu Sans", 10)).pack(side="left")
        self.password_entry = tk.Entry(
            controls,
            show="*",
            bg=PANEL,
            fg=TEXT,
            insertbackground=TEXT,
            relief="flat",
            font=("DejaVu Sans", 11),
            width=28,
        )
        self.password_entry.pack(side="left", padx=10, ipady=6)
        self.password_entry.bind("<Return>", lambda _event: self._connect())

        buttons = tk.Frame(self, bg=BG, padx=24, pady=(0, 16))
        buttons.pack(fill="x")
        self.status_label = tk.Label(buttons, text="Suche Netzwerke ...", bg=BG, fg=MUTED, font=("DejaVu Sans", 9))
        self.status_label.pack(side="left")
        tk.Button(buttons, text="Schließen", command=self.destroy, bg=PANEL, fg=TEXT, relief="flat", padx=16, pady=8).pack(
            side="right"
        )
        tk.Button(buttons, text="Verbinden", command=self._connect, bg=ACCENT_DIM, fg=TEXT, relief="flat", padx=16, pady=8).pack(
            side="right", padx=8
        )
        tk.Button(buttons, text="Aktualisieren", command=self.refresh, bg=PANEL, fg=TEXT, relief="flat", padx=16, pady=8).pack(
            side="right"
        )
        self.refresh()

    def _run_nmcli(self, args: list[str]) -> tuple[int, str, str]:
        try:
            completed = subprocess.run(
                ["sudo", "-n", "nmcli", *args],
                capture_output=True,
                text=True,
                timeout=60,
                check=False,
            )
            return completed.returncode, completed.stdout, completed.stderr
        except (OSError, subprocess.SubprocessError) as error:
            return 1, "", str(error)

    def refresh(self) -> None:
        self.status_label.configure(text="Suche Netzwerke ...", fg=MUTED)

        def worker() -> None:
            result = cardinal_call("os.wifiScan", timeout=60)
            if result is not None and isinstance(result.get("networks"), list):
                networks = [
                    (str(item.get("ssid", "")), str(item.get("security", "")))
                    for item in result["networks"]
                    if isinstance(item, dict) and str(item.get("ssid", "")).strip()
                ]
                self.after(0, lambda: self._apply_networks(networks))
                return
            code, stdout, stderr = self._run_nmcli(["device", "wifi", "list", "--rescan", "yes"])
            if code != 0:
                self.after(0, lambda: self.status_label.configure(text=f"Fehler: {(stderr or 'nmcli').strip()[:90]}", fg=DANGER))
                return
            networks = parse_nmcli_wifi(stdout)
            self.after(0, lambda: self._apply_networks(networks))

        threading.Thread(target=worker, daemon=True).start()

    def _apply_networks(self, networks: list[tuple[str, str]]) -> None:
        try:
            if not self.winfo_exists():
                return
            self.networks = networks
            self.listbox.delete(0, tk.END)
            for ssid, security in networks:
                label = f"{ssid}  ({'offen' if not security or security == '--' else security})"
                self.listbox.insert(tk.END, label)
            if networks:
                self.listbox.selection_set(0)
                self.status_label.configure(text=f"{len(networks)} Netzwerke gefunden", fg=MUTED)
            else:
                self.status_label.configure(text="Keine WLAN-Netzwerke gefunden", fg=MUTED)
        except tk.TclError:
            pass

    def _connect(self) -> None:
        selection = self.listbox.curselection()
        if not selection or selection[0] >= len(self.networks):
            self.status_label.configure(text="Bitte ein Netzwerk auswählen", fg=DANGER)
            return
        ssid, security = self.networks[selection[0]]
        password = self.password_entry.get()
        needs_password = bool(security and security != "--")
        if needs_password and not password:
            self.status_label.configure(text="Bitte Passwort eingeben", fg=DANGER)
            return
        self.status_label.configure(text=f"Verbinde mit {ssid} ...", fg=MUTED)
        args = ["device", "wifi", "connect", ssid]
        if needs_password:
            args += ["password", password]

        def worker() -> None:
            result = cardinal_call(
                "os.wifiConnect",
                {"ssid": ssid, "password": password if needs_password else ""},
                timeout=80,
            )
            if result is not None:
                if result.get("connected"):
                    self.after(0, lambda: self.status_label.configure(text=f"Verbunden mit {ssid}", fg=SUCCESS))
                    self.after(0, self.master._refresh_network_status)
                else:
                    detail = str(result.get("detail") or "Verbindung fehlgeschlagen")
                    self.after(0, lambda: self.status_label.configure(text=f"Fehlgeschlagen: {detail[:90]}", fg=DANGER))
                return
            code, stdout, stderr = self._run_nmcli(args)
            message = (stdout or stderr or "").strip().splitlines()
            detail = message[-1] if message else ""
            if code == 0:
                self.after(0, lambda: self.status_label.configure(text=f"Verbunden mit {ssid}", fg=SUCCESS))
                self.after(0, self.master._refresh_network_status)
            else:
                self.after(0, lambda: self.status_label.configure(text=f"Fehlgeschlagen: {detail[:90]}", fg=DANGER))

        threading.Thread(target=worker, daemon=True).start()


def main() -> int:
    app = NwosLauncher()
    app.mainloop()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
