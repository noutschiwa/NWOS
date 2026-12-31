from __future__ import annotations

import asyncio
from datetime import datetime, timezone
import json
import os
import platform
import shutil
import socket
import subprocess
from pathlib import Path
from typing import Any, Callable, Sequence
from uuid import uuid4

from .contracts import ModuleMessage, PermissionScope
from .os_drivers import STATUS_PATH as DRIVER_STATUS_PATH
from .os_drivers import read_driver_status


MODULE_ID = "nwos.os"
NWOS_VERSION = "VPT4 1.4.1.1"
BIN_DIR = Path("/opt/nwos/bin")

CommandRunner = Callable[[Sequence[str], float], tuple[int, str, str]]
ProcessSpawner = Callable[[Sequence[str]], int]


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


def _spawn_detached(args: Sequence[str]) -> int:
    environment = os.environ.copy()
    environment.setdefault("DISPLAY", ":0")
    process = subprocess.Popen(
        list(args),
        stdin=subprocess.DEVNULL,
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
        start_new_session=os.name != "nt",
        env=environment,
    )
    return process.pid


def _nmcli_prefix() -> list[str]:
    if os.name == "nt":
        return ["nmcli"]
    geteuid = getattr(os, "geteuid", None)
    if geteuid is not None and geteuid() == 0:
        return ["nmcli"]
    if shutil.which("sudo"):
        return ["sudo", "-n", "nmcli"]
    return ["nmcli"]


def _power_prefix() -> list[str]:
    if os.name == "nt":
        return []
    geteuid = getattr(os, "geteuid", None)
    if geteuid is not None and geteuid() == 0:
        return []
    if shutil.which("sudo"):
        return ["sudo", "-n"]
    return []


def parse_nmcli_networks(output: str) -> list[tuple[str, str]]:
    """Parses `nmcli -t -f SSID,SECURITY` output into unique (ssid, security) pairs."""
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


def build_power_command(action: str) -> list[str]:
    if action not in {"shutdown", "reboot"}:
        raise ValueError("action muss 'shutdown' oder 'reboot' sein.")
    prefix = _power_prefix()
    verb = "poweroff" if action == "shutdown" else "reboot"
    if shutil.which("systemctl"):
        return [*prefix, "systemctl", verb]
    return [*prefix, verb]


def build_application_command(application: str, path: str | None = None) -> list[str]:
    if application == "minecraft":
        return [str(BIN_DIR / "nwos-prism")]
    if application == "steam":
        return [str(BIN_DIR / "nwos-steam")]
    if application == "files":
        return ["pcmanfm"]
    if application == "terminal":
        return ["xterm"]
    if application == "winecfg":
        return ["winetricks", "--gui"]
    if application == "windows-exe":
        if not path:
            raise ValueError("Für 'windows-exe' ist ein Dateipfad erforderlich.")
        executable = Path(path)
        if not executable.is_absolute() or not executable.is_file():
            raise FileNotFoundError(f"Windows-Programm nicht gefunden: {path}")
        return [str(BIN_DIR / "nwos-windows-exe"), str(executable)]
    raise ValueError(f"Unbekannte Anwendung: {application}")


class OsCoreModule:
    """Linux OS control module registered in the Cardinal core.

    The authenticated NWOS desktop shell invokes these actions over the local
    Cardinal IPC endpoint. Cardinal handles routing, permission scopes and
    audit logging; this module executes the low-level OS commands.
    """

    def __init__(
        self,
        *,
        runner: CommandRunner | None = None,
        spawner: ProcessSpawner | None = None,
        driver_status_path: Path | None = None,
    ) -> None:
        self._runner = runner or _run_command
        self._spawner = spawner or _spawn_detached
        self._driver_status_path = driver_status_path or DRIVER_STATUS_PATH

    async def handle_message(self, message: ModuleMessage) -> ModuleMessage:
        payload = self._parse_object(message.payload_json)
        if message.message_type == "os.getStatus":
            result: Any = await asyncio.to_thread(self._status)
        elif message.message_type == "os.wifiStatus":
            result = await asyncio.to_thread(self._wifi_status)
        elif message.message_type == "os.wifiScan":
            result = await asyncio.to_thread(self._wifi_scan)
        elif message.message_type == "os.wifiConnect":
            ssid = self._required_string(payload, "ssid")
            password = payload.get("password", "")
            if not isinstance(password, str) or len(password) > 256:
                raise ValueError("password muss eine Zeichenkette mit höchstens 256 Zeichen sein.")
            result = await asyncio.to_thread(self._wifi_connect, ssid, password)
        elif message.message_type == "os.launch":
            application = self._required_string(payload, "application")
            path = payload.get("path")
            if path is not None and not isinstance(path, str):
                raise ValueError("path muss eine Zeichenkette sein.")
            process_id = await asyncio.to_thread(self._launch, application, path)
            result = {"pid": process_id, "application": application}
        elif message.message_type == "os.power":
            action = self._required_string(payload, "action")
            accepted = await asyncio.to_thread(self._power, action)
            result = {"action": action, "accepted": accepted}
        elif message.message_type == "os.driversStatus":
            result = await asyncio.to_thread(self._drivers_status)
        else:
            raise NotImplementedError(
                f"Unbekannter MessageType {message.message_type!r} für {MODULE_ID}."
            )

        return ModuleMessage(
            message_id=uuid4().hex,
            source_module_id=MODULE_ID,
            target_module_id=message.source_module_id,
            message_type=f"{message.message_type}.result",
            payload_json=json.dumps(result, separators=(",", ":"), ensure_ascii=False),
            required_scope=PermissionScope.NONE,
            created_at=datetime.now(timezone.utc),
        )

    def _status(self) -> dict[str, Any]:
        return {
            "core": "NWOS Cardinal",
            "moduleId": MODULE_ID,
            "version": NWOS_VERSION,
            "kernel": platform.release(),
            "machine": platform.machine(),
            "hostname": socket.gethostname(),
            "platform": platform.platform(),
            "display": os.environ.get("DISPLAY", ""),
            "network": self._wifi_status(),
            "drivers": self._drivers_status(),
            "capabilities": ["wifi", "launch", "power", "system-status", "drivers"],
            "capturedAt": datetime.now(timezone.utc).isoformat(),
        }

    def _drivers_status(self) -> dict[str, Any]:
        return read_driver_status(self._driver_status_path)

    def _wifi_status(self) -> dict[str, Any]:
        code, stdout, stderr = self._runner(
            [*_nmcli_prefix(), "-t", "-f", "STATE", "general"],
            8.0,
        )
        if code != 0:
            return {
                "available": False,
                "connected": False,
                "state": "",
                "connection": "",
                "error": (stderr or stdout or "nmcli nicht verfügbar").strip()[:160],
            }
        state = stdout.strip()
        connection = ""
        if state.startswith("connected"):
            connection_code, connection_output, _ = self._runner(
                [*_nmcli_prefix(), "-t", "-f", "NAME", "connection", "show", "--active"],
                8.0,
            )
            if connection_code == 0:
                for line in connection_output.splitlines():
                    name = line.strip()
                    if name and not name.lower().startswith("lo"):
                        connection = name
                        break
        return {
            "available": True,
            "connected": state.startswith("connected"),
            "state": state,
            "connection": connection,
        }

    def _wifi_scan(self) -> dict[str, Any]:
        code, stdout, stderr = self._runner(
            [*_nmcli_prefix(), "-t", "-f", "SSID,SECURITY", "device", "wifi", "list", "--rescan", "yes"],
            45.0,
        )
        if code != 0:
            raise RuntimeError((stderr or stdout or "nmcli wifi list fehlgeschlagen").strip()[:240])
        networks = [
            {"ssid": ssid, "security": security}
            for ssid, security in parse_nmcli_networks(stdout)
        ]
        return {"networks": networks}

    def _wifi_connect(self, ssid: str, password: str) -> dict[str, Any]:
        args = [*_nmcli_prefix(), "device", "wifi", "connect", ssid]
        if password:
            args += ["password", password]
        code, stdout, stderr = self._runner(args, 75.0)
        lines = (stdout or stderr or "").strip().splitlines()
        detail = lines[-1] if lines else ""
        return {"connected": code == 0, "ssid": ssid, "detail": detail[:240]}

    def _launch(self, application: str, path: str | None) -> int:
        command = build_application_command(application, path)
        try:
            return self._spawner(command)
        except OSError as error:
            raise RuntimeError(f"{application} konnte nicht gestartet werden: {error}") from error

    def _power(self, action: str) -> bool:
        command = build_power_command(action)
        code, stdout, stderr = self._runner(command, 15.0)
        if code != 0:
            raise RuntimeError((stderr or stdout or f"Energiebefehl fehlgeschlagen ({code})").strip()[:240])
        return True

    @staticmethod
    def _parse_object(payload_json: str) -> dict[str, Any]:
        try:
            payload = json.loads(payload_json)
        except json.JSONDecodeError as error:
            raise ValueError("Payload muss gültiges JSON sein.") from error
        if not isinstance(payload, dict):
            raise ValueError("Payload muss ein JSON-Objekt sein.")
        return payload

    @staticmethod
    def _required_string(payload: dict[str, Any], name: str) -> str:
        value = payload.get(name)
        if not isinstance(value, str) or not value.strip():
            raise ValueError(f"{name} muss eine nicht-leere Zeichenkette sein.")
        return value
