from __future__ import annotations

import asyncio
import ctypes
from dataclasses import dataclass
from datetime import datetime, timezone
import json
import math
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time
from typing import Any, Awaitable, Callable
from uuid import uuid4

from .contracts import (
    ModuleMessage,
    ModuleMessageOutcome,
    ModuleMessageResult,
    PermissionScope,
)


MODULE_ID = "nwos.systemcenter"
_PROTECTED_PROCESS_NAMES = frozenset(
    {
        "system",
        "idle",
        "registry",
        "smss",
        "csrss",
        "wininit",
        "winlogon",
        "services",
        "lsass",
        "svchost",
        "explorer",
        "dwm",
        "fontdrvhost",
        "conhost",
        "ntoskrnl",
    }
)
MessageSender = Callable[[ModuleMessage], Awaitable[ModuleMessageResult]]
ManagedProcessLister = Callable[[], list[dict[str, str]]]


@dataclass(frozen=True, slots=True)
class ProcessInfo:
    process_id: int
    name: str
    working_set_bytes: int
    is_protected: bool

    def to_dict(self) -> dict[str, int | str | bool]:
        return {
            "processId": self.process_id,
            "name": self.name,
            "workingSetBytes": self.working_set_bytes,
            "isProtected": self.is_protected,
        }


class ProcessLister:
    def list_processes(self) -> list[ProcessInfo]:
        if os.name == "nt":
            processes = self._list_windows_processes()
        elif Path("/proc").is_dir():
            processes = self._list_procfs_processes()
        else:
            processes = self._list_ps_processes()
        return sorted(processes, key=lambda process: process.name.casefold())

    @staticmethod
    def _list_procfs_processes() -> list[ProcessInfo]:
        processes: list[ProcessInfo] = []
        page_size = os.sysconf("SC_PAGE_SIZE")
        for directory in Path("/proc").iterdir():
            if not directory.name.isdecimal():
                continue
            try:
                name = (directory / "comm").read_text(encoding="utf-8").strip()
                resident_pages = int((directory / "statm").read_text().split()[1])
                processes.append(
                    ProcessInfo(
                        int(directory.name),
                        name,
                        resident_pages * page_size,
                        name.casefold() in _PROTECTED_PROCESS_NAMES,
                    )
                )
            except (FileNotFoundError, PermissionError, IndexError, ValueError):
                continue
        return processes

    @staticmethod
    def _list_ps_processes() -> list[ProcessInfo]:
        completed = subprocess.run(
            ["ps", "-axo", "pid=,rss=,comm="],
            check=True,
            capture_output=True,
            text=True,
            timeout=10,
        )
        processes: list[ProcessInfo] = []
        for line in completed.stdout.splitlines():
            fields = line.strip().split(None, 2)
            if len(fields) != 3:
                continue
            try:
                process_id, resident_kib = int(fields[0]), int(fields[1])
            except ValueError:
                continue
            name = Path(fields[2]).name
            processes.append(
                ProcessInfo(
                    process_id,
                    name,
                    resident_kib * 1024,
                    name.casefold() in _PROTECTED_PROCESS_NAMES,
                )
            )
        return processes

    @staticmethod
    def _list_windows_processes() -> list[ProcessInfo]:
        from ctypes import wintypes

        class ProcessEntry32W(ctypes.Structure):
            _fields_ = [
                ("dwSize", wintypes.DWORD),
                ("cntUsage", wintypes.DWORD),
                ("th32ProcessID", wintypes.DWORD),
                ("th32DefaultHeapID", ctypes.c_size_t),
                ("th32ModuleID", wintypes.DWORD),
                ("cntThreads", wintypes.DWORD),
                ("th32ParentProcessID", wintypes.DWORD),
                ("pcPriClassBase", wintypes.LONG),
                ("dwFlags", wintypes.DWORD),
                ("szExeFile", wintypes.WCHAR * 260),
            ]

        kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
        snapshot = kernel32.CreateToolhelp32Snapshot
        snapshot.argtypes = [wintypes.DWORD, wintypes.DWORD]
        snapshot.restype = wintypes.HANDLE
        first = kernel32.Process32FirstW
        first.argtypes = [wintypes.HANDLE, ctypes.POINTER(ProcessEntry32W)]
        first.restype = wintypes.BOOL
        next_entry = kernel32.Process32NextW
        next_entry.argtypes = [wintypes.HANDLE, ctypes.POINTER(ProcessEntry32W)]
        next_entry.restype = wintypes.BOOL
        open_process = kernel32.OpenProcess
        open_process.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
        open_process.restype = wintypes.HANDLE
        close_handle = kernel32.CloseHandle
        close_handle.argtypes = [wintypes.HANDLE]
        close_handle.restype = wintypes.BOOL
        psapi = ctypes.WinDLL("psapi", use_last_error=True)
        get_memory = psapi.GetProcessMemoryInfo

        class ProcessMemoryCounters(ctypes.Structure):
            _fields_ = [
                ("cb", wintypes.DWORD),
                ("PageFaultCount", wintypes.DWORD),
                ("PeakWorkingSetSize", ctypes.c_size_t),
                ("WorkingSetSize", ctypes.c_size_t),
                ("QuotaPeakPagedPoolUsage", ctypes.c_size_t),
                ("QuotaPagedPoolUsage", ctypes.c_size_t),
                ("QuotaPeakNonPagedPoolUsage", ctypes.c_size_t),
                ("QuotaNonPagedPoolUsage", ctypes.c_size_t),
                ("PagefileUsage", ctypes.c_size_t),
                ("PeakPagefileUsage", ctypes.c_size_t),
            ]

        get_memory.argtypes = [
            wintypes.HANDLE,
            ctypes.POINTER(ProcessMemoryCounters),
            wintypes.DWORD,
        ]
        get_memory.restype = wintypes.BOOL

        invalid_handle = ctypes.c_void_p(-1).value
        handle = snapshot(0x00000002, 0)
        if handle == invalid_handle:
            raise ctypes.WinError(ctypes.get_last_error())
        processes: list[ProcessInfo] = []
        try:
            entry = ProcessEntry32W()
            entry.dwSize = ctypes.sizeof(entry)
            has_entry = first(handle, ctypes.byref(entry))
            while has_entry:
                name = entry.szExeFile
                memory_bytes = 0
                process_handle = open_process(0x0410, False, entry.th32ProcessID)
                if process_handle:
                    try:
                        counters = ProcessMemoryCounters()
                        counters.cb = ctypes.sizeof(counters)
                        if get_memory(
                            process_handle,
                            ctypes.byref(counters),
                            counters.cb,
                        ):
                            memory_bytes = counters.WorkingSetSize
                    finally:
                        close_handle(process_handle)
                processes.append(
                    ProcessInfo(
                        entry.th32ProcessID,
                        name,
                        memory_bytes,
                        Path(name).stem.casefold() in _PROTECTED_PROCESS_NAMES,
                    )
                )
                has_entry = next_entry(handle, ctypes.byref(entry))
        finally:
            close_handle(handle)
        return processes


class TempCleaner:
    def clean(
        self,
        directory: str | os.PathLike[str],
        min_age_hours: float,
    ) -> dict[str, Any]:
        if isinstance(min_age_hours, bool) or not isinstance(min_age_hours, (int, float)):
            raise ValueError("minAgeHours muss eine endliche, nicht-negative Zahl sein.")
        if not math.isfinite(min_age_hours) or min_age_hours < 0:
            raise ValueError("minAgeHours muss eine endliche, nicht-negative Zahl sein.")
        root = Path(directory)
        if root.is_symlink():
            raise PermissionError("Der Temp-Stammordner darf kein symbolischer Link sein.")
        if not root.is_dir():
            return {"filesDeleted": 0, "bytesFreed": 0, "skippedFiles": []}

        cutoff = time.time() - min_age_hours * 3600
        deleted = 0
        bytes_freed = 0
        skipped: list[str] = []
        with os.scandir(root) as entries:
            for entry in entries:
                try:
                    if not entry.is_file(follow_symlinks=False):
                        continue
                    info = entry.stat(follow_symlinks=False)
                    if info.st_mtime > cutoff:
                        continue
                    os.unlink(entry.path)
                    deleted += 1
                    bytes_freed += info.st_size
                except OSError:
                    skipped.append(entry.path)
        return {
            "filesDeleted": deleted,
            "bytesFreed": bytes_freed,
            "skippedFiles": skipped,
        }


class WindowsRegistryAutostartManager:
    _RUN_KEY = r"Software\Microsoft\Windows\CurrentVersion\Run"
    _DISABLED_KEY = r"Software\NWOS\DisabledAutostart"

    async def list_entries(self) -> list[dict[str, Any]]:
        return await asyncio.to_thread(self._list_entries)

    async def set_enabled(self, name: str, enabled: bool) -> None:
        await asyncio.to_thread(self._set_enabled, name, enabled)

    @classmethod
    def _list_entries(cls) -> list[dict[str, Any]]:
        import winreg

        entries: list[dict[str, Any]] = []
        for path, enabled in ((cls._RUN_KEY, True), (cls._DISABLED_KEY, False)):
            try:
                key = winreg.OpenKey(winreg.HKEY_CURRENT_USER, path, 0, winreg.KEY_READ)
            except FileNotFoundError:
                continue
            with key:
                for index in range(winreg.QueryInfoKey(key)[1]):
                    name, command, value_type = winreg.EnumValue(key, index)
                    if value_type == winreg.REG_SZ and isinstance(command, str):
                        entries.append(
                            {
                                "name": name,
                                "commandLine": command,
                                "isEnabled": enabled,
                            }
                        )
        return entries

    @classmethod
    def _set_enabled(cls, name: str, enabled: bool) -> None:
        import winreg

        if not name or "\x00" in name:
            raise ValueError("name muss ein gültiger Autostart-Name sein.")
        source_path, target_path = (
            (cls._DISABLED_KEY, cls._RUN_KEY)
            if enabled
            else (cls._RUN_KEY, cls._DISABLED_KEY)
        )
        try:
            source = winreg.OpenKey(
                winreg.HKEY_CURRENT_USER,
                source_path,
                0,
                winreg.KEY_QUERY_VALUE | winreg.KEY_SET_VALUE,
            )
        except FileNotFoundError as exc:
            raise ValueError(f"Autostart-Eintrag {name!r} wurde nicht gefunden.") from exc
        with source:
            try:
                command, value_type = winreg.QueryValueEx(source, name)
            except FileNotFoundError as exc:
                raise ValueError(f"Autostart-Eintrag {name!r} wurde nicht gefunden.") from exc
            if value_type != winreg.REG_SZ or not isinstance(command, str):
                raise ValueError(f"Autostart-Eintrag {name!r} ist kein unterstützter Textwert.")
            target = winreg.CreateKeyEx(
                winreg.HKEY_CURRENT_USER,
                target_path,
                0,
                winreg.KEY_QUERY_VALUE | winreg.KEY_SET_VALUE,
            )
            with target:
                try:
                    winreg.QueryValueEx(target, name)
                except FileNotFoundError:
                    pass
                else:
                    raise ValueError(
                        f"Am Ziel existiert bereits ein Autostart-Eintrag namens {name!r}."
                    )
                winreg.SetValueEx(target, name, 0, winreg.REG_SZ, command)
            try:
                winreg.DeleteValue(source, name)
            except OSError:
                target = winreg.OpenKey(
                    winreg.HKEY_CURRENT_USER,
                    target_path,
                    0,
                    winreg.KEY_SET_VALUE,
                )
                with target:
                    winreg.DeleteValue(target, name)
                raise


class SystemCenterModule:
    def __init__(
        self,
        *,
        messenger: MessageSender | None = None,
        temp_directory: str | os.PathLike[str] | None = None,
        autostart_manager: WindowsRegistryAutostartManager | None = None,
        process_lister: ProcessLister | None = None,
        temp_cleaner: TempCleaner | None = None,
        managed_processes: ManagedProcessLister | None = None,
    ) -> None:
        self._messenger = messenger
        self._temp_directory = Path(temp_directory or tempfile.gettempdir())
        self._autostart_manager = autostart_manager
        if self._autostart_manager is None and os.name == "nt":
            self._autostart_manager = WindowsRegistryAutostartManager()
        self._process_lister = process_lister or ProcessLister()
        self._temp_cleaner = temp_cleaner or TempCleaner()
        self._managed_processes = managed_processes
        self._started = False

    async def start(self) -> None:
        self._started = True

    async def stop(self) -> None:
        self._started = False

    async def handle_message(self, message: ModuleMessage) -> ModuleMessage:
        payload = self._parse_object(message.payload_json)
        if message.message_type == "systemcenter.getStatus":
            result = await asyncio.to_thread(self._capture_status)
        elif message.message_type == "systemcenter.listProcesses":
            result = await asyncio.to_thread(self._list_processes)
        elif message.message_type == "systemcenter.cleanTemp":
            min_age = payload.get("minAgeHours", 24)
            result = await asyncio.to_thread(
                self._temp_cleaner.clean,
                self._temp_directory,
                min_age,
            )
        elif message.message_type == "systemcenter.optimize":
            cleanup = await asyncio.to_thread(
                self._temp_cleaner.clean,
                self._temp_directory,
                24,
            )
            result = {"action": "optimize", "tempCleanup": cleanup}
        elif message.message_type == "systemcenter.listAutostart":
            result = await self._list_autostart()
        elif message.message_type == "systemcenter.setAutostartEnabled":
            name = payload.get("name")
            enabled = payload.get("isEnabled")
            if not isinstance(name, str) or type(enabled) is not bool:
                raise ValueError("name und isEnabled müssen angegeben werden.")
            if self._autostart_manager is None:
                raise RuntimeError("Die Autostart-Verwaltung ist auf diesem System nicht verfügbar.")
            await self._autostart_manager.set_enabled(name, enabled)
            result = {"name": name, "isEnabled": enabled}
        elif message.message_type == "systemcenter.closeProcess":
            result = await self._close_process(payload)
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

    async def _list_autostart(self) -> list[dict[str, Any]]:
        if self._autostart_manager is None:
            return []
        return await self._autostart_manager.list_entries()

    def _list_processes(self) -> list[dict[str, Any]]:
        return [process.to_dict() for process in self._process_lister.list_processes()]

    def _capture_status(self) -> dict[str, Any]:
        processes = self._process_lister.list_processes()
        total_memory, available_memory = self._memory_status()
        disks = self._disk_status()
        return {
            "cpuUsagePercent": self._cpu_usage_percent(),
            "totalMemoryBytes": total_memory,
            "availableMemoryBytes": available_memory,
            "disks": disks,
            "activeProcessCount": len(processes),
            "capturedAt": datetime.now(timezone.utc).isoformat(),
        }

    async def _close_process(self, payload: dict[str, Any]) -> dict[str, Any]:
        process_id = payload.get("processId")
        if type(process_id) is not int or process_id <= 0:
            raise ValueError("processId muss eine positive Ganzzahl sein.")
        process = next(
            (
                process
                for process in await asyncio.to_thread(self._process_lister.list_processes)
                if process.process_id == process_id
            ),
            None,
        )
        if process is not None and process.is_protected:
            return {
                "closed": False,
                "reason": f"Prozess {process.name!r} steht auf der Schutzliste und wird nicht beendet.",
            }
        if self._managed_processes is not None and not any(
            item["processId"] == str(process_id)
            for item in self._managed_processes()
        ):
            return {
                "closed": False,
                "reason": "Marc darf nur Anwendungen schließen, die NWOS selbst gestartet hat.",
            }
        if self._messenger is None:
            raise RuntimeError(
                "Kein Cardinal-Messenger konfiguriert; Marc kann nicht um Prozessbeendigung gebeten werden."
            )
        request = ModuleMessage.create(
            MODULE_ID,
            "nwos.marc",
            "marc.closeApp",
            json.dumps({"processId": process_id}, separators=(",", ":")),
            PermissionScope.PROCESS_CONTROL,
        )
        response = await self._messenger(request)
        return {
            "closed": response.outcome == ModuleMessageOutcome.DELIVERED,
            "outcome": response.outcome.name,
            "reason": response.reason,
        }

    @staticmethod
    def _parse_object(payload_json: str) -> dict[str, Any]:
        try:
            value = json.loads(payload_json or "{}")
        except json.JSONDecodeError as exc:
            raise ValueError("Payload muss gültiges JSON enthalten.") from exc
        if not isinstance(value, dict):
            raise ValueError("Payload muss ein JSON-Objekt sein.")
        return value

    @staticmethod
    def _memory_status() -> tuple[int | None, int | None]:
        if os.name == "nt":
            from ctypes import wintypes

            class MemoryStatusEx(ctypes.Structure):
                _fields_ = [
                    ("dwLength", wintypes.DWORD),
                    ("dwMemoryLoad", wintypes.DWORD),
                    ("ullTotalPhys", ctypes.c_ulonglong),
                    ("ullAvailPhys", ctypes.c_ulonglong),
                    ("ullTotalPageFile", ctypes.c_ulonglong),
                    ("ullAvailPageFile", ctypes.c_ulonglong),
                    ("ullTotalVirtual", ctypes.c_ulonglong),
                    ("ullAvailVirtual", ctypes.c_ulonglong),
                    ("ullAvailExtendedVirtual", ctypes.c_ulonglong),
                ]

            status = MemoryStatusEx()
            status.dwLength = ctypes.sizeof(status)
            global_memory_status = ctypes.WinDLL(
                "kernel32",
                use_last_error=True,
            ).GlobalMemoryStatusEx
            global_memory_status.argtypes = [ctypes.POINTER(MemoryStatusEx)]
            global_memory_status.restype = wintypes.BOOL
            if not global_memory_status(ctypes.byref(status)):
                return None, None
            return status.ullTotalPhys, status.ullAvailPhys
        if Path("/proc/meminfo").is_file():
            values: dict[str, int] = {}
            for line in Path("/proc/meminfo").read_text(encoding="ascii").splitlines():
                key, _, remainder = line.partition(":")
                if key in {"MemTotal", "MemAvailable"}:
                    values[key] = int(remainder.split()[0]) * 1024
            return values.get("MemTotal"), values.get("MemAvailable")
        return None, None

    @staticmethod
    def _disk_status() -> list[dict[str, int | str]] | None:
        paths: list[Path]
        if os.name == "nt":
            from ctypes import wintypes

            get_logical_drives = ctypes.WinDLL(
                "kernel32",
                use_last_error=True,
            ).GetLogicalDrives
            get_logical_drives.argtypes = []
            get_logical_drives.restype = wintypes.DWORD
            drive_mask = get_logical_drives()
            paths = [Path(f"{chr(65 + index)}:\\") for index in range(26) if drive_mask & (1 << index)]
        else:
            paths = [Path("/")]
        disks: list[dict[str, int | str]] = []
        for path in paths:
            try:
                usage = shutil.disk_usage(path)
            except OSError:
                continue
            disks.append(
                {
                    "driveName": str(path),
                    "totalBytes": usage.total,
                    "freeBytes": usage.free,
                }
            )
        return disks

    @staticmethod
    def _cpu_usage_percent() -> float | None:
        if os.name == "nt":
            from ctypes import wintypes

            class FileTime(ctypes.Structure):
                _fields_ = [
                    ("dwLowDateTime", wintypes.DWORD),
                    ("dwHighDateTime", wintypes.DWORD),
                ]

            get_system_times = ctypes.WinDLL(
                "kernel32",
                use_last_error=True,
            ).GetSystemTimes
            get_system_times.argtypes = [
                ctypes.POINTER(FileTime),
                ctypes.POINTER(FileTime),
                ctypes.POINTER(FileTime),
            ]
            get_system_times.restype = wintypes.BOOL

            def sample() -> tuple[int, int, int] | None:
                idle, kernel, user = FileTime(), FileTime(), FileTime()
                if not get_system_times(
                    ctypes.byref(idle),
                    ctypes.byref(kernel),
                    ctypes.byref(user),
                ):
                    return None

                def value(file_time: FileTime) -> int:
                    return file_time.dwHighDateTime << 32 | file_time.dwLowDateTime

                return value(idle), value(kernel), value(user)

            before = sample()
            if before is None:
                return None
            time.sleep(0.1)
            after = sample()
            if after is None:
                return None
            idle_delta = after[0] - before[0]
            total_delta = (after[1] - before[1]) + (after[2] - before[2])
            if total_delta <= 0:
                return None
            return round(
                max(0.0, min(100.0, 100.0 * (total_delta - idle_delta) / total_delta)),
                1,
            )
        if Path("/proc/stat").is_file():
            try:
                before = SystemCenterModule._read_proc_cpu_times()
                time.sleep(0.1)
                after = SystemCenterModule._read_proc_cpu_times()
            except (OSError, ValueError, IndexError):
                return None
            total_delta = sum(after) - sum(before)
            idle_delta = (after[3] + after[4]) - (before[3] + before[4])
            if total_delta <= 0:
                return None
            return round(max(0.0, min(100.0, 100.0 * (total_delta - idle_delta) / total_delta)), 1)
        return None

    @staticmethod
    def _read_proc_cpu_times() -> list[int]:
        values = Path("/proc/stat").read_text(encoding="ascii").splitlines()[0].split()[1:]
        return [int(value) for value in values[:8]]
