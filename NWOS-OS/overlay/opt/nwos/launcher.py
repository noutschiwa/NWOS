#!/usr/bin/env python3
"""NWOS OS Prototype launcher.

Compact X11/Tkinter shell that boots into a branded NWOS start screen and
starts Linux applications natively, Windows programs/games through Wine or
Steam/Proton, and Minecraft Java through Prism Launcher.
"""
from __future__ import annotations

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
        self._wifi_window: WifiWindow | None = None
        self._build_layout()
        self._update_clock()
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
        self.clock_label.pack(side="right")

        content = tk.Frame(self, bg=BG, padx=48, pady=8)
        content.pack(fill="both", expand=True)
        for column in range(4):
            content.grid_columnconfigure(column, weight=1, uniform="tile")
        for row in range(2):
            content.grid_rowconfigure(row, weight=1, uniform="tile")

        tiles = [
            ("Minecraft", "Java Edition · Prism Launcher", self._launch_minecraft),
            ("Steam", "Linux- & Windows-Spiele (Proton)", lambda: run_detached([str(BIN_DIR / "nwos-steam")])),
            ("Windows-App", "EXE mit Wine starten", self._launch_windows_exe),
            ("Dateien", "Dateimanager (PCManFM)", lambda: run_detached(["pcmanfm"])),
            ("Terminal", "xterm", lambda: run_detached(["xterm"])),
            ("WLAN", "Netzwerk einrichten (NetworkManager)", self._open_wifi),
            ("System", "Über diesen NWOS-Prototyp", self._show_system_info),
            ("Wine-Konfiguration", "Windows-Umgebung einrichten", lambda: run_detached(["winetricks", "--gui"])),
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

    def _refresh_network_status(self) -> None:
        def worker() -> None:
            text = "Netzwerk: unbekannt"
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

    def _launch_minecraft(self) -> None:
        run_detached([str(BIN_DIR / "nwos-prism")])

    def _launch_windows_exe(self) -> None:
        path = filedialog.askopenfilename(
            title="Windows-Programm oder Spiel auswählen",
            filetypes=[("Windows-Programme", "*.exe *.msi *.bat *.cmd"), ("Alle Dateien", "*.*")],
        )
        if not path:
            return
        log(f"windows exe: {path}")
        run_detached([str(BIN_DIR / "nwos-windows-exe"), path])

    def _open_wifi(self) -> None:
        if self._wifi_window is not None and self._wifi_window.winfo_exists():
            self._wifi_window.lift()
            return
        self._wifi_window = WifiWindow(self)

    def _maybe_prompt_wifi(self) -> None:
        """Fragt beim ersten Start automatisch nach WLAN, wenn keine Verbindung besteht."""
        def worker() -> None:
            state = ""
            try:
                result = subprocess.run(
                    ["nmcli", "-t", "-f", "STATE", "general"],
                    capture_output=True,
                    text=True,
                    timeout=8,
                    check=False,
                )
                state = result.stdout.strip()
            except (OSError, subprocess.SubprocessError):
                pass
            if not state.startswith("connected"):
                self.after(0, self._open_wifi)

        threading.Thread(target=worker, daemon=True).start()

    def _show_system_info(self) -> None:
        kernel = platform.release()
        try:
            with open("/etc/nwos-release", encoding="utf-8") as handle:
                release = handle.read().strip()
        except OSError:
            release = "NWOS OS Prototype"
        messagebox.showinfo(
            "Über NWOS",
            f"{release}\n"
            f"NWOS-Version: {NWOS_VERSION}\n"
            f"Kernel: {kernel} ({platform.machine()})\n\n"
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
        run_detached(["systemctl", action], sudo=True)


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
