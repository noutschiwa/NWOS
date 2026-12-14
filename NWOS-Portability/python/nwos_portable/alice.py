from __future__ import annotations

import asyncio
import ctypes
from datetime import datetime, timezone
import json
import logging
import os
from pathlib import Path
import platform
import shutil
import sys
import time
from typing import Any
import uuid

from .contracts import ModuleMessage, PermissionScope
from .quarantine import QuarantineService


ALICE_MODULE_ID = "nwos.alice"
SYSTEM_CHECK_MESSAGE_TYPE = "alice.systemCheck"
RECENT_EVENTS_MESSAGE_TYPE = "alice.getRecentEvents"
LIST_QUARANTINED_MESSAGE_TYPE = "alice.listQuarantined"
QUARANTINE_MESSAGE_TYPE = "alice.quarantine"
RESTORE_MESSAGE_TYPE = "alice.restore"
MAX_SCAN_FILES = 20_000
MAX_FINDINGS = 500
MAX_RECENT_EVENTS = 1_000
DOCUMENT_EXTENSIONS = frozenset(
    {".pdf", ".docx", ".doc", ".xlsx", ".xls", ".jpg", ".jpeg", ".png", ".txt"}
)
EXECUTABLE_EXTENSIONS = frozenset(
    {".exe", ".scr", ".bat", ".cmd", ".vbs", ".js", ".ps1", ".msi"}
)
SCAN_SCOPE = (
    "Nur Alices konfiguriertes Verzeichnis; transparente Dateinamens-Heuristiken, "
    "kein Antivirus- oder vollständiger Malware-Scan."
)
LIMITATIONS = (
    "Keine Windows-Defender-/Antivirus-Abfrage, kein vollständiger Datenträger- "
    "oder Malware-Scan."
)


class AliceSystemCheck:
    """Read-only Alice diagnostics and filename heuristics, without .NET."""

    def __init__(
        self,
        watched_directory: str | os.PathLike[str] | None = None,
        state_directory: str | os.PathLike[str] | None = None,
        logger: logging.Logger | None = None,
    ) -> None:
        self._watched_directory = Path(watched_directory).expanduser().resolve() if watched_directory else None
        self._state_directory = Path(state_directory).expanduser() if state_directory else None
        self._logger = logger or logging.getLogger(__name__)
        self._scan_lock = asyncio.Lock()
        self._quarantine = (
            QuarantineService(self._state_directory, self._watched_directory, self._logger)
            if self._state_directory is not None and self._watched_directory is not None
            else None
        )

    async def handle_message(self, message: ModuleMessage) -> ModuleMessage:
        if message.message_type == SYSTEM_CHECK_MESSAGE_TYPE:
            result = await self.run_system_check()
        elif message.message_type == RECENT_EVENTS_MESSAGE_TYPE:
            result = await asyncio.to_thread(self._read_recent_events, message.payload_json)
        elif message.message_type == LIST_QUARANTINED_MESSAGE_TYPE:
            result = await asyncio.to_thread(self.list_quarantined)
        elif message.message_type == QUARANTINE_MESSAGE_TYPE:
            payload = _parse_json_object(message.payload_json, message.message_type)
            file_path = payload.get("filePath")
            if not isinstance(file_path, str) or not file_path:
                raise ValueError("alice.quarantine requires a non-empty filePath")
            quarantine_id = await asyncio.to_thread(self.quarantine_file, file_path)
            result = {"quarantineId": quarantine_id}
        elif message.message_type == RESTORE_MESSAGE_TYPE:
            payload = _parse_json_object(message.payload_json, message.message_type)
            quarantine_id = payload.get("quarantineId")
            if not isinstance(quarantine_id, str):
                raise ValueError("alice.restore requires a quarantineId")
            await asyncio.to_thread(self.restore_file, quarantine_id)
            result = {"restored": True, "quarantineId": quarantine_id}
        else:
            raise ValueError(f"Unsupported Alice message type: {message.message_type}")
        return ModuleMessage.create(
            ALICE_MODULE_ID,
            message.source_module_id,
            f"{message.message_type}.result",
            json.dumps(result, separators=(",", ":"), ensure_ascii=False),
            PermissionScope.NONE,
        )

    def get_recent_events(self, count: int = 20) -> list[dict[str, Any]]:
        if type(count) is not int or not 0 <= count <= MAX_RECENT_EVENTS:
            raise ValueError(f"count must be an integer between 0 and {MAX_RECENT_EVENTS}")
        return self._read_recent_events(json.dumps({"count": count}))

    def _read_recent_events(self, payload_json: str) -> list[dict[str, Any]]:
        payload = _parse_json_object(payload_json, RECENT_EVENTS_MESSAGE_TYPE)
        count = payload.get("count", 20)
        if type(count) is not int or not 0 <= count <= MAX_RECENT_EVENTS:
            raise ValueError(f"count must be an integer between 0 and {MAX_RECENT_EVENTS}")

        log_path = self._audit_log_path
        if log_path is None or not log_path.is_file():
            return []
        events: list[dict[str, Any]] = []
        with log_path.open(encoding="utf-8") as audit_file:
            for line in audit_file:
                try:
                    value = json.loads(line)
                except json.JSONDecodeError:
                    self._logger.warning("Ignoring malformed Alice audit-log line.")
                    continue
                if isinstance(value, dict):
                    events.append(_normalize_audit_event(value))
        events.sort(key=_event_timestamp, reverse=True)
        return events[:count]

    @property
    def _audit_log_path(self) -> Path | None:
        return self._state_directory / "alice-audit-log.jsonl" if self._state_directory else None

    def list_quarantined(self) -> dict[str, str]:
        if self._quarantine is None:
            return {}
        try:
            return self._quarantine.list_quarantined()
        except RuntimeError as exc:
            self._logger.warning("Could not read Alice quarantine manifest: %s", exc)
            return {}

    def quarantine_file(self, file_path: str | os.PathLike[str]) -> str:
        if self._quarantine is None:
            raise RuntimeError("Alice quarantine requires configured state and watched directories")
        return self._quarantine.quarantine(file_path)

    def restore_file(self, quarantine_id: str) -> None:
        if self._quarantine is None:
            raise RuntimeError("Alice restore requires configured state and watched directories")
        self._quarantine.restore(quarantine_id)

    async def run_system_check(self) -> dict[str, Any]:
        warnings: list[str] = []
        memory = _capture_memory()
        if memory is None:
            warnings.append("RAM-Werte konnten auf dieser Plattform nicht ermittelt werden.")

        process_count = _capture_process_count()
        if process_count is None:
            warnings.append("Prozessanzahl konnte auf dieser Plattform nicht ermittelt werden.")

        volumes = _capture_volumes(warnings)
        if self._watched_directory is None:
            warnings.append(
                "Alices Scan-Verzeichnis ist nicht konfiguriert; "
                "zum Aktivieren NWOS_ALICE_WATCHED_DIRECTORY setzen."
            )
        elif not self._watched_directory.is_dir():
            warnings.append(
                f"Alices Scan-Verzeichnis ist nicht verfügbar: {self._watched_directory}"
            )
        scan = await self._scan_configured_directory()
        warnings.extend(scan["warnings"])

        security = {
            "checkedDirectory": str(self._watched_directory) if self._watched_directory else None,
            "directoryAvailable": bool(self._watched_directory and self._watched_directory.is_dir()),
            "scanScope": SCAN_SCOPE,
            "scannedFiles": scan["scannedFiles"],
            "findings": scan["findings"],
            "auditEventsRecorded": scan["auditEventsRecorded"],
            "auditLogUpdated": scan["auditLogUpdated"],
            "automaticChangesMade": False,
            "limitations": LIMITATIONS,
        }
        system = {
            "osDescription": platform.platform(),
            "framework": f"Python {platform.python_version()}",
            "architecture": platform.machine(),
            "processArchitecture": platform.architecture()[0],
            "processorCount": os.cpu_count(),
            "uptime": _format_uptime(time.monotonic()),
            "activeProcessCount": process_count,
            "enumeratedProcessCount": process_count,
            "processes": [],
            "omittedProcesses": process_count,
            "cpuUsagePercent": None,
            "totalMemoryBytes": memory[0] if memory else None,
            "availableMemoryBytes": memory[1] if memory else None,
            "metricsCapturedAt": datetime.now(timezone.utc).isoformat(),
            "windowsProviderDisks": None,
            "volumes": volumes,
        }
        warnings.append(
            "CPU-Auslastung und Prozessdetails sind im portablen Python-Kern noch nicht verfügbar."
        )
        return {
            "capturedAt": datetime.now(timezone.utc).isoformat(),
            "system": system,
            "security": security,
            "warnings": warnings,
        }

    async def _scan_configured_directory(self) -> dict[str, Any]:
        result: dict[str, Any] = {
            "scannedFiles": 0,
            "findings": [],
            "auditEventsRecorded": 0,
            "auditLogUpdated": False,
            "warnings": [],
        }
        root = self._watched_directory
        if root is None or not root.is_dir():
            return result

        async with self._scan_lock:
            findings_limit_reported = False

            def on_walk_error(exc: OSError) -> None:
                result["warnings"].append(f"Verzeichnis konnte nicht gelesen werden: {exc}")

            for directory, subdirectories, filenames in os.walk(
                root,
                followlinks=False,
                onerror=on_walk_error,
            ):
                current = Path(directory)
                subdirectories[:] = [
                    name
                    for name in subdirectories
                    if not (current / name).is_symlink()
                ]
                for filename in filenames:
                    file_path = current / filename
                    try:
                        if file_path.is_symlink() or not file_path.is_file():
                            continue
                        result["scannedFiles"] += 1
                        if result["scannedFiles"] > MAX_SCAN_FILES:
                            result["scannedFiles"] = MAX_SCAN_FILES
                            result["warnings"].append(
                                f"Scan-Limit von {MAX_SCAN_FILES} Dateien erreicht; "
                                "weitere Dateien wurden nicht geprüft."
                            )
                            return result
                        finding = _evaluate_file_name(file_path)
                        if finding is None:
                            continue
                        if len(result["findings"]) < MAX_FINDINGS:
                            result["findings"].append(finding)
                        elif not findings_limit_reported:
                            result["warnings"].append(
                                f"Ausgabe-Limit von {MAX_FINDINGS} Treffern erreicht; "
                                "weitere Treffer werden weiterhin protokolliert."
                            )
                            findings_limit_reported = True
                        await self._append_audit_event(finding, result)
                    except (OSError, PermissionError) as exc:
                        result["warnings"].append(
                            f"Datei konnte nicht geprüft werden: {file_path} ({exc})"
                        )
            return result

    async def _append_audit_event(self, finding: dict[str, Any], result: dict[str, Any]) -> None:
        if self._state_directory is None:
            result["warnings"].append(
                "Treffer erkannt, aber kein Audit-Verzeichnis konfiguriert; "
                "Ereignis wurde nicht persistent protokolliert."
            )
            return
        try:
            await asyncio.to_thread(self._write_audit_event, finding)
            result["auditEventsRecorded"] += 1
            result["auditLogUpdated"] = True
        except OSError as exc:
            self._logger.exception("Could not write Alice audit event.")
            result["warnings"].append(f"Alice-Audit-Ereignis konnte nicht gespeichert werden: {exc}")

    def _write_audit_event(self, finding: dict[str, Any]) -> None:
        assert self._state_directory is not None
        self._state_directory.mkdir(parents=True, exist_ok=True)
        log_path = self._audit_log_path
        assert log_path is not None
        with log_path.open("a", encoding="utf-8", newline="\n") as audit_file:
            audit_file.write(
                json.dumps(_serialize_audit_event(finding), ensure_ascii=False, separators=(",", ":"))
                + "\n"
            )


def _evaluate_file_name(file_path: Path) -> dict[str, Any] | None:
    file_name = file_path.name
    outer_extension = file_path.suffix.lower()
    rule_id: str | None = None
    severity = "Info"
    if outer_extension in EXECUTABLE_EXTENSIONS:
        preceding_extension = Path(file_name[: -len(outer_extension)]).suffix.lower()
        if preceding_extension in DOCUMENT_EXTENSIONS:
            rule_id = "double-extension-executable"
            severity = "Critical"
    if rule_id is None and outer_extension in EXECUTABLE_EXTENSIONS:
        if file_path.parent.name.casefold() == "downloads":
            rule_id = "new-executable-in-downloads"
    if rule_id is None:
        return None

    explanations = {
        "double-extension-executable": (
            f"Datei '{file_name}' hat eine Dokument-Endung gefolgt von einer "
            "ausführbaren Endung - ein verbreitetes Tarnungsmuster."
        ),
        "new-executable-in-downloads": (
            f"Ausführbare Datei im Downloads-Ordner: '{file_name}'. "
            "Rein informativ, keine automatische Aktion."
        ),
    }
    return {
        "eventId": uuid.uuid4().hex,
        "filePath": str(file_path),
        "ruleId": rule_id,
        "explanation": explanations[rule_id],
        "severity": severity,
        "autoActionTaken": False,
        "detectedAt": datetime.now(timezone.utc).isoformat(),
    }


def _parse_json_object(payload_json: str, message_type: str) -> dict[str, Any]:
    try:
        payload = json.loads(payload_json)
    except json.JSONDecodeError as exc:
        raise ValueError(f"{message_type} payload must be valid JSON") from exc
    if not isinstance(payload, dict):
        raise ValueError(f"{message_type} payload must be a JSON object")
    return payload


def _serialize_audit_event(event: dict[str, Any]) -> dict[str, Any]:
    return {
        "EventId": event["eventId"],
        "FilePath": event["filePath"],
        "RuleId": event["ruleId"],
        "Explanation": event["explanation"],
        "Severity": {"Info": 0, "Suspicious": 1, "Critical": 2}[event["severity"]],
        "AutoActionTaken": event["autoActionTaken"],
        "DetectedAt": event["detectedAt"],
    }


def _normalize_audit_event(event: dict[str, Any]) -> dict[str, Any]:
    severity = event.get("severity", event.get("Severity"))
    if type(severity) is int:
        severity = {0: "Info", 1: "Suspicious", 2: "Critical"}.get(severity)
    if not isinstance(severity, str):
        severity = "Info"
    detected_at = event.get("detectedAt", event.get("DetectedAt"))
    if not isinstance(detected_at, str):
        detected_at = ""
    return {
        "eventId": event.get("eventId", event.get("EventId", "")),
        "filePath": event.get("filePath", event.get("FilePath", "")),
        "ruleId": event.get("ruleId", event.get("RuleId", "")),
        "explanation": event.get("explanation", event.get("Explanation", "")),
        "severity": severity,
        "autoActionTaken": event.get("autoActionTaken", event.get("AutoActionTaken", False)),
        "detectedAt": detected_at,
    }


def _event_timestamp(event: dict[str, Any]) -> float:
    try:
        timestamp = datetime.fromisoformat(event["detectedAt"].replace("Z", "+00:00"))
        if timestamp.utcoffset() is None:
            return float("-inf")
        return timestamp.timestamp()
    except (AttributeError, TypeError, ValueError, OverflowError):
        return float("-inf")


def _capture_memory() -> tuple[int, int] | None:
    if sys.platform == "win32":
        class MemoryStatus(ctypes.Structure):
            _fields_ = [
                ("dwLength", ctypes.c_uint32),
                ("dwMemoryLoad", ctypes.c_uint32),
                ("ullTotalPhys", ctypes.c_uint64),
                ("ullAvailPhys", ctypes.c_uint64),
                ("ullTotalPageFile", ctypes.c_uint64),
                ("ullAvailPageFile", ctypes.c_uint64),
                ("ullTotalVirtual", ctypes.c_uint64),
                ("ullAvailVirtual", ctypes.c_uint64),
                ("ullAvailExtendedVirtual", ctypes.c_uint64),
            ]

        status = MemoryStatus()
        status.dwLength = ctypes.sizeof(status)
        if ctypes.WinDLL("kernel32", use_last_error=True).GlobalMemoryStatusEx(
            ctypes.byref(status)
        ):
            return int(status.ullTotalPhys), int(status.ullAvailPhys)
        return None

    if sys.platform.startswith("linux"):
        try:
            values: dict[str, int] = {}
            with Path("/proc/meminfo").open(encoding="ascii") as info:
                for line in info:
                    key, separator, raw_value = line.partition(":")
                    if separator and key in {"MemTotal", "MemAvailable"}:
                        values[key] = int(raw_value.split()[0]) * 1024
            if "MemTotal" in values and "MemAvailable" in values:
                return values["MemTotal"], values["MemAvailable"]
        except (OSError, ValueError, IndexError):
            return None
    return None


def _capture_process_count() -> int | None:
    if sys.platform.startswith("linux"):
        try:
            return sum(1 for entry in Path("/proc").iterdir() if entry.name.isdecimal())
        except OSError:
            return None
    return None


def _capture_volumes(warnings: list[str]) -> list[dict[str, Any]]:
    roots: set[Path] = set()
    if sys.platform == "win32":
        kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
        drive_mask = kernel32.GetLogicalDrives()
        for index in range(26):
            if drive_mask & (1 << index):
                roots.add(Path(f"{chr(ord('A') + index)}:\\"))
    else:
        roots.add(Path("/"))
        if sys.platform.startswith("linux"):
            try:
                with Path("/proc/mounts").open(encoding="utf-8") as mounts:
                    for line in mounts:
                        fields = line.split()
                        if len(fields) >= 2:
                            roots.add(Path(fields[1].replace("\\040", " ")))
            except OSError as exc:
                warnings.append(f"Laufwerksliste konnte nicht gelesen werden: {exc}")

    volumes: list[dict[str, Any]] = []
    seen_devices: set[int] = set()
    for root in sorted(roots, key=str):
        try:
            stat = root.stat()
            if stat.st_dev in seen_devices:
                continue
            seen_devices.add(stat.st_dev)
            usage = shutil.disk_usage(root)
            volumes.append(
                {
                    "name": str(root),
                    "ready": True,
                    "driveFormat": None,
                    "totalBytes": usage.total,
                    "availableBytes": usage.free,
                }
            )
        except OSError as exc:
            warnings.append(f"Laufwerk {root} konnte nicht gelesen werden: {exc}")
    return volumes


def _format_uptime(monotonic_seconds: float) -> str:
    days, remaining = divmod(int(monotonic_seconds), 86_400)
    hours, remaining = divmod(remaining, 3_600)
    minutes, seconds = divmod(remaining, 60)
    return f"{days}.{hours:02}:{minutes:02}:{seconds:02}"
