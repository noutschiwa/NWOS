from __future__ import annotations

import json
import logging
import os
from pathlib import Path
import queue
import subprocess
import sys
import threading
import time
from typing import Callable
import tkinter as tk
from tkinter import ttk
from urllib.error import URLError
from urllib.request import Request, urlopen


_BASE_URL = "http://127.0.0.1:47632"


def _request_json(path: str, payload: dict[str, object] | None = None) -> object:
    headers = {"Accept": "application/json"}
    data = None
    method = "GET"
    if payload is not None:
        method = "POST"
        data = json.dumps(payload).encode("utf-8")
        headers["Content-Type"] = "application/json"
        headers["Origin"] = _BASE_URL
    request = Request(f"{_BASE_URL}{path}", data=data, headers=headers, method=method)
    with urlopen(request, timeout=3) as response:
        return json.loads(response.read().decode("utf-8"))


def _service_command(install_dir: Path) -> tuple[list[str], dict[str, str]]:
    environment = {
        **os.environ,
        "NWOS_OPEN_WEB_UI": "0",
        "NWOS_PORTABLE_INSTALL_DIR": str(install_dir),
    }
    if getattr(sys, "frozen", False):
        return [str(install_dir / "NWOS-Portable.exe"), "--run-service"], environment
    package_root = str(Path(__file__).resolve().parents[1])
    environment["PYTHONPATH"] = package_root
    return [sys.executable, "-m", "nwos_portable"], environment


class NWOSDesktopApp:
    def __init__(self, root: tk.Tk) -> None:
        self.root = root
        self.install_dir = Path(
            os.environ.get("NWOS_PORTABLE_INSTALL_DIR", str(Path(sys.executable).resolve().parent))
        ).resolve()
        self._closed = threading.Event()
        self._ui_updates: queue.SimpleQueue[tuple[Callable[..., None], tuple[object, ...]]] = (
            queue.SimpleQueue()
        )
        self._started_service = False
        self._service_process: subprocess.Popen[bytes] | None = None
        self._logger = logging.getLogger("nwos.portable.desktop")
        self._status_text = tk.StringVar(value="NWOS wird gestartet …")
        self._create_window()
        self.root.protocol("WM_DELETE_WINDOW", self.close)
        self.root.after(100, self._drain_ui_updates)
        threading.Thread(target=self._connect_or_start_service, daemon=True).start()

    def _create_window(self) -> None:
        self.root.title("NWOS")
        self.root.geometry("860x620")
        self.root.minsize(620, 420)
        self.root.configure(background="#0b1220")

        style = ttk.Style(self.root)
        style.theme_use("clam")
        style.configure("TFrame", background="#0b1220")
        style.configure("Card.TFrame", background="#121d30")
        style.configure("TLabel", background="#0b1220", foreground="#eef3ff")
        style.configure("Title.TLabel", font=("Segoe UI", 22, "bold"))
        style.configure("Status.TLabel", background="#121d30", foreground="#9be2bd")
        style.configure("TButton", padding=(12, 8))

        outer = ttk.Frame(self.root, padding=24)
        outer.pack(fill="both", expand=True)
        ttk.Label(outer, text="NWOS", style="Title.TLabel").pack(anchor="w")
        ttk.Label(
            outer,
            text="Dein System. Dein Überblick.",
            foreground="#aab8cf",
        ).pack(anchor="w", pady=(2, 18))

        status_card = ttk.Frame(outer, style="Card.TFrame", padding=16)
        status_card.pack(fill="x")
        ttk.Label(status_card, textvariable=self._status_text, style="Status.TLabel").pack(anchor="w")
        ttk.Label(
            status_card,
            text="Der portable Cardinal-Kern läuft lokal auf diesem PC.",
            background="#121d30",
            foreground="#aab8cf",
        ).pack(anchor="w", pady=(6, 0))

        actions = ttk.Frame(outer)
        actions.pack(fill="x", pady=14)
        ttk.Button(actions, text="Status aktualisieren", command=self.refresh_status).pack(
            side="left", padx=(0, 8)
        )
        ttk.Button(actions, text="Alice-Systemcheck", command=self.run_system_check).pack(
            side="left", padx=(0, 8)
        )
        ttk.Button(actions, text="Ereignisse laden", command=self.load_events).pack(side="left")

        report_card = ttk.Frame(outer, style="Card.TFrame", padding=14)
        report_card.pack(fill="both", expand=True)
        ttk.Label(
            report_card,
            text="NWOS-Systemübersicht",
            background="#121d30",
            font=("Segoe UI", 12, "bold"),
        ).pack(anchor="w", pady=(0, 8))
        self._output = tk.Text(
            report_card,
            wrap="word",
            state="disabled",
            background="#0d1728",
            foreground="#d7e3f7",
            insertbackground="#eef3ff",
            relief="flat",
            padx=12,
            pady=12,
            font=("Consolas", 10),
        )
        self._output.pack(fill="both", expand=True)
        self._set_output(
            "Willkommen bei NWOS.\n"
            "Der native Desktop startet den lokalen Python-Kern und benötigt keinen Browser."
        )

    def _set_output(self, text: str) -> None:
        self._output.configure(state="normal")
        self._output.delete("1.0", "end")
        self._output.insert("1.0", text)
        self._output.configure(state="disabled")

    def _on_ui(self, callback: Callable[..., None], *args: object) -> None:
        if not self._closed.is_set():
            self._ui_updates.put((callback, args))

    def _drain_ui_updates(self) -> None:
        while not self._closed.is_set():
            try:
                callback, args = self._ui_updates.get_nowait()
            except queue.Empty:
                break
            callback(*args)
        if not self._closed.is_set():
            self.root.after(100, self._drain_ui_updates)

    def _connect_or_start_service(self) -> None:
        last_error: Exception | None = None
        try:
            _request_json("/api/status")
        except (URLError, TimeoutError, OSError, ValueError) as error:
            last_error = error
            command, environment = _service_command(self.install_dir)
            creation_flags = getattr(subprocess, "CREATE_NO_WINDOW", 0) if os.name == "nt" else 0
            try:
                self._service_process = subprocess.Popen(
                    command,
                    env=environment,
                    cwd=self.install_dir,
                    stdin=subprocess.DEVNULL,
                    stdout=subprocess.DEVNULL,
                    stderr=subprocess.DEVNULL,
                    close_fds=True,
                    creationflags=creation_flags,
                )
            except OSError as error:
                self._on_ui(self._show_error, f"NWOS konnte nicht gestartet werden: {error}")
                return
            self._started_service = True

        deadline = time.monotonic() + 20
        while not self._closed.is_set() and time.monotonic() < deadline:
            try:
                status = _request_json("/api/status")
                self._on_ui(self._show_status, status)
                return
            except (URLError, TimeoutError, OSError, ValueError) as error:
                last_error = error
                time.sleep(0.25)
        if not self._closed.is_set():
            self._logger.error("NWOS core did not become reachable: %s", last_error)
            self._on_ui(
                self._show_error,
                "Der lokale NWOS-Kern wurde gestartet, ist aber nicht erreichbar. "
                f"Letzter Verbindungsfehler: {last_error}\n"
                "Prüfe die Protokolldateien unter %LOCALAPPDATA%\\NWOS.",
            )

    def _show_status(self, status: object) -> None:
        if not isinstance(status, dict):
            self._show_error("NWOS hat einen ungültigen Status zurückgegeben.")
            return
        self._status_text.set(
            f"NWOS aktiv · Python {status.get('pythonVersion', 'unbekannt')} · "
            f"{status.get('architecture', 'PC')}"
        )
        self._set_output(
            f"NWOS ist installiert und läuft.\n\n"
            f"Betriebssystem: {status.get('operatingSystem', 'Nicht verfügbar')}\n"
            f"Prozessoren: {status.get('processorCount', 'Nicht verfügbar')}\n"
            f"Laufzeit: Python {status.get('pythonVersion', 'unbekannt')}\n\n"
            "Wähle „Alice-Systemcheck“, um eine lokale Diagnose auszuführen."
        )

    def _show_error(self, message: str) -> None:
        self._status_text.set("NWOS konnte nicht verbunden werden")
        self._set_output(message)

    def _run_request(self, path: str, label: str) -> None:
        self._status_text.set(f"{label} läuft …")

        def worker() -> None:
            try:
                result = _request_json(path)
                self._on_ui(self._show_result, label, result)
            except (URLError, TimeoutError, OSError, ValueError) as error:
                self._on_ui(self._show_error, f"{label} fehlgeschlagen: {error}")

        threading.Thread(target=worker, daemon=True).start()

    def _show_result(self, label: str, result: object) -> None:
        self._status_text.set(f"NWOS aktiv · {label} abgeschlossen")
        if label == "Alice-Systemcheck" and isinstance(result, dict):
            system = result.get("system", {})
            security = result.get("security", {})
            findings = security.get("findings", [])
            warnings = result.get("warnings", [])
            lines = [
                "Alice-Systemcheck abgeschlossen (nur lesend).",
                "",
                f"Betriebssystem: {system.get('osDescription', 'Nicht verfügbar')}",
                f"Prozessoren: {system.get('processorCount', 'Nicht verfügbar')}",
                f"Geprüfte Dateien: {security.get('scannedFiles', 0)}",
                f"Erkennungen: {len(findings)}",
                "",
                "Ergebnisse:",
            ]
            lines.extend(
                f"- {item.get('severity', 'Hinweis')} · {item.get('ruleId', '')}: "
                f"{item.get('filePath', '')}"
                for item in findings
            )
            lines.extend(["", "Hinweise:"])
            lines.extend(f"- {warning}" for warning in warnings)
            if not findings and not warnings:
                lines.append("- Keine Auffälligkeiten gefunden.")
            self._set_output("\n".join(lines))
        else:
            self._set_output(json.dumps(result, indent=2, ensure_ascii=False))

    def refresh_status(self) -> None:
        self._run_request("/api/status", "Status")

    def run_system_check(self) -> None:
        self._run_request("/api/alice/system-check", "Alice-Systemcheck")

    def load_events(self) -> None:
        self._run_request("/api/alice/events?count=20", "Ereignisse")

    def close(self) -> None:
        self._closed.set()
        if self._started_service:
            try:
                _request_json("/api/shutdown", {})
                if self._service_process is not None:
                    self._service_process.wait(timeout=5)
            except (URLError, TimeoutError, OSError, ValueError, subprocess.TimeoutExpired):
                self._logger.exception("Could not stop the NWOS core cleanly when closing the desktop.")
        self.root.destroy()


def main() -> int:
    log_directory = Path(
        os.environ.get(
            "LOCALAPPDATA",
            str(Path.home() / ".local" / "share"),
        )
    ) / "NWOS"
    log_directory.mkdir(parents=True, exist_ok=True)
    logging.basicConfig(
        filename=log_directory / "nwos-desktop.log",
        encoding="utf-8",
        level=logging.INFO,
    )
    try:
        root = tk.Tk()
        NWOSDesktopApp(root)
        root.mainloop()
    except tk.TclError as error:
        logging.getLogger("nwos.portable.desktop").exception(
            "NWOS Desktop could not be displayed.",
            exc_info=True,
        )
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
