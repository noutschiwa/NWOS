from __future__ import annotations

import argparse
import ctypes
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import time
from typing import Sequence
import http.client


INSTALL_MARKER = "nwos-portable.install.json"
INSTALL_NAME = "NWOS Portable"
STARTUP_VALUE_NAME = "NWOSPortable"
MINIMUM_PYTHON = (3, 10)


def default_install_directory() -> Path:
    if os.name == "nt":
        local_app_data = os.environ.get("LOCALAPPDATA")
        if not local_app_data:
            raise RuntimeError("LOCALAPPDATA is not set; cannot choose the per-user install location")
        return Path(local_app_data) / "Programs" / "NWOS-Portable"
    return Path.home() / ".local" / "opt" / "nwos-portable"


def _validate_python() -> None:
    if sys.version_info < MINIMUM_PYTHON:
        raise RuntimeError(
            "NWOS Portable requires Python 3.10 or newer; "
            f"found {sys.version.split()[0]}."
        )


def _write_start_scripts(install_dir: Path) -> None:
    if getattr(sys, "frozen", False):
        executable = install_dir / "NWOS-Portable.exe"
        desktop_executable = install_dir / "NWOS-Portable-Desktop.exe"
        command = f'"{desktop_executable}" --run-ui'
        batch = install_dir / "Start-NWOS.bat"
        batch.write_text(
            "@echo off\r\n"
            "setlocal\r\n"
            f'set "NWOS_PORTABLE_INSTALL_DIR={install_dir}"\r\n'
            f"{command}\r\n"
            "exit /b %errorlevel%\r\n",
            encoding="ascii",
        )
        if os.name == "nt":
            service_command = f'"{executable}" --run-service'.replace('"', '""')
            vbs = install_dir / "Start-NWOS-Hidden.vbs"
            vbs.write_text(
                'Set shell = CreateObject("WScript.Shell")\r\n'
                'shell.Environment("PROCESS")("NWOS_OPEN_WEB_UI") = "0"\r\n'
                f'shell.Environment("PROCESS")("NWOS_PORTABLE_INSTALL_DIR") = "{str(install_dir).replace(chr(34), chr(34) * 2)}"\r\n'
                f'shell.Run "{service_command}", 0, False\r\n',
                encoding="utf-16",
            )
        return

    batch = install_dir / "Start-NWOS.bat"
    batch.write_text(
        "@echo off\r\n"
        "setlocal\r\n"
        'set "PYTHONPATH=%~dp0"\r\n'
        'set "NWOS_PORTABLE_INSTALL_DIR=%~dp0"\r\n'
        "python -m nwos_portable.desktop\r\n"
        "exit /b %errorlevel%\r\n",
        encoding="ascii",
    )

    if os.name == "nt":
        python_exe = Path(sys.executable).resolve()
        command_line = f'"{python_exe}" -m nwos_portable'
        escaped_command = command_line.replace('"', '""')
        vbs = install_dir / "Start-NWOS-Hidden.vbs"
        vbs.write_text(
            'Set shell = CreateObject("WScript.Shell")\r\n'
            f'shell.Environment("PROCESS")("PYTHONPATH") = "{str(install_dir).replace(chr(34), chr(34) * 2)}"\r\n'
            'shell.Environment("PROCESS")("NWOS_OPEN_WEB_UI") = "0"\r\n'
            f'shell.Environment("PROCESS")("NWOS_PORTABLE_INSTALL_DIR") = "{str(install_dir).replace(chr(34), chr(34) * 2)}"\r\n'
            f'shell.Run "{escaped_command}", 0, False\r\n',
            encoding="utf-16",
        )


def install(
    install_dir: Path,
    *,
    enable_autostart: bool = False,
    launch: bool = False,
) -> Path:
    _validate_python()
    if enable_autostart and os.name != "nt":
        raise OSError("Automatic Windows sign-in startup is only supported on Windows")
    if getattr(sys, "frozen", False):
        source_root = Path(sys._MEIPASS)
        source_package = source_root / "nwos_portable"
    else:
        source_root = Path(__file__).resolve().parent
        source_package = source_root / "nwos_portable"
    if not (source_package / "__main__.py").is_file():
        raise FileNotFoundError(f"Portable NWOS Python package not found: {source_package}")

    install_dir = install_dir.expanduser().resolve()
    install_dir.mkdir(parents=True, exist_ok=True)
    shutil.copytree(
        source_package,
        install_dir / "nwos_portable",
        dirs_exist_ok=True,
        ignore=shutil.ignore_patterns("__pycache__", "*.pyc"),
    )
    if getattr(sys, "frozen", False):
        shutil.copy2(sys.executable, install_dir / "NWOS-Portable.exe")
        desktop_source = Path(sys._MEIPASS) / "NWOS-Portable-Desktop.exe"
        if not desktop_source.is_file():
            raise FileNotFoundError(f"NWOS portable desktop application not found: {desktop_source}")
        shutil.copy2(desktop_source, install_dir / "NWOS-Portable-Desktop.exe")
    _write_start_scripts(install_dir)
    marker = {
        "name": INSTALL_NAME,
        "version": 1,
        "runtime": "bundled-python" if getattr(sys, "frozen", False) else str(Path(sys.executable).resolve()),
    }
    (install_dir / INSTALL_MARKER).write_text(
        json.dumps(marker, indent=2),
        encoding="utf-8",
    )

    if enable_autostart:
        enable_user_autostart(install_dir)
    if launch:
        if getattr(sys, "frozen", False):
            command = [str(install_dir / "NWOS-Portable-Desktop.exe"), "--run-ui"]
            environment = {**os.environ, "NWOS_PORTABLE_INSTALL_DIR": str(install_dir)}
        else:
            command = [sys.executable, "-m", "nwos_portable.desktop"]
            environment = {
                **os.environ,
                "PYTHONPATH": str(install_dir),
                "NWOS_PORTABLE_INSTALL_DIR": str(install_dir),
            }
        subprocess.Popen(
            command,
            cwd=install_dir,
            env=environment,
            creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0,
            close_fds=os.name != "nt",
        )
    return install_dir


def enable_user_autostart(install_dir: Path) -> None:
    if os.name != "nt":
        raise OSError("Automatic Windows sign-in startup is only supported on Windows")
    import winreg

    script = install_dir / "Start-NWOS-Hidden.vbs"
    if not script.is_file():
        raise FileNotFoundError(f"NWOS startup script not found: {script}")
    value = f'"{Path(os.environ["WINDIR"]) / "System32" / "wscript.exe"}" "{script}"'
    key_path = r"Software\Microsoft\Windows\CurrentVersion\Run"
    with winreg.CreateKeyEx(
        winreg.HKEY_CURRENT_USER,
        key_path,
        0,
        winreg.KEY_SET_VALUE,
    ) as key:
        winreg.SetValueEx(key, STARTUP_VALUE_NAME, 0, winreg.REG_SZ, value)


def uninstall(install_dir: Path) -> None:
    install_dir = install_dir.expanduser().resolve()
    marker_path = install_dir / INSTALL_MARKER
    try:
        marker = json.loads(marker_path.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError) as exc:
        raise RuntimeError(
            f"Refusing to remove directory without a valid NWOS Portable install marker: {install_dir}"
        ) from exc
    if marker.get("name") != INSTALL_NAME or marker.get("version") != 1:
        raise RuntimeError(f"Refusing to remove unrecognized NWOS installation: {install_dir}")
    if os.name == "nt":
        remove_user_autostart(install_dir)
    _request_running_service_shutdown(install_dir, marker)
    deadline = time.monotonic() + 8
    while True:
        try:
            shutil.rmtree(install_dir)
            return
        except PermissionError as exc:
            if time.monotonic() >= deadline:
                raise RuntimeError(
                    "Could not remove the installation. Close NWOS and try again."
                ) from exc
            time.sleep(0.1)


def _request_running_service_shutdown(install_dir: Path, marker: dict[str, object]) -> None:
    pid_file = install_dir / ".nwos-portable.pid"
    try:
        process_id = int(pid_file.read_text(encoding="ascii").strip())
    except FileNotFoundError:
        return
    except (OSError, ValueError) as exc:
        raise RuntimeError("NWOS service process marker is invalid; refusing uninstall.") from exc
    if process_id <= 0:
        raise RuntimeError("NWOS service process ID is invalid; refusing uninstall.")

    expected_executable = (
        install_dir / "NWOS-Portable.exe"
        if marker.get("runtime") == "bundled-python"
        else Path(str(marker.get("runtime", "")))
    )
    process_executable = _process_executable_path(process_id)
    if process_executable is None:
        _remove_stale_pid_file(pid_file)
        return
    if process_executable.casefold() != str(expected_executable.resolve()).casefold():
        raise RuntimeError("NWOS service process marker does not match; refusing to stop another process.")

    connection = http.client.HTTPConnection("127.0.0.1", 47632, timeout=2)
    try:
        connection.request(
            "POST",
            "/api/shutdown",
            body=b"{}",
            headers={
                "Host": "127.0.0.1:47632",
                "Origin": "http://127.0.0.1:47632",
                "Content-Type": "application/json",
            },
        )
        response = connection.getresponse()
        response.read()
        if response.status != 200:
            raise RuntimeError(
                f"NWOS service refused to stop before uninstall (HTTP {response.status})."
            )
    except OSError as exc:
        raise RuntimeError(f"Could not request a safe NWOS shutdown: {exc}") from exc
    finally:
        connection.close()

    deadline = time.monotonic() + 8
    while time.monotonic() < deadline:
        try:
            process_executable = _process_executable_path(process_id)
        except OSError as exc:
            if exc.errno != 31 and getattr(exc, "winerror", None) != 31:
                raise
        else:
            if process_executable is None:
                _remove_stale_pid_file(pid_file)
                return
        time.sleep(0.1)
    raise RuntimeError("NWOS did not stop in time; close it and retry uninstall.")


def _process_executable_path(process_id: int) -> str | None:
    if os.name == "nt":
        from ctypes import wintypes

        kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel32.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
        kernel32.OpenProcess.restype = wintypes.HANDLE
        kernel32.QueryFullProcessImageNameW.argtypes = [
            wintypes.HANDLE,
            wintypes.DWORD,
            wintypes.LPWSTR,
            ctypes.POINTER(wintypes.DWORD),
        ]
        kernel32.QueryFullProcessImageNameW.restype = wintypes.BOOL
        kernel32.CloseHandle.argtypes = [wintypes.HANDLE]
        kernel32.CloseHandle.restype = wintypes.BOOL
        handle = kernel32.OpenProcess(0x1000, False, process_id)
        if not handle:
            error = ctypes.get_last_error()
            if error == 87 or error == 1168:
                return None
            raise OSError(error, "Could not inspect NWOS service process")
        try:
            buffer = ctypes.create_unicode_buffer(32768)
            length = wintypes.DWORD(len(buffer))
            if not kernel32.QueryFullProcessImageNameW(handle, 0, buffer, ctypes.byref(length)):
                error = ctypes.get_last_error()
                if error == 87 or error == 1168:
                    return None
                raise OSError(error, "Could not read NWOS service executable path")
            return str(Path(buffer.value).resolve())
        finally:
            kernel32.CloseHandle(handle)

    process_path = Path(f"/proc/{process_id}/exe")
    try:
        return str(process_path.resolve(strict=True))
    except FileNotFoundError:
        return None


def _remove_stale_pid_file(pid_file: Path) -> None:
    try:
        pid_file.unlink()
    except FileNotFoundError:
        pass


def remove_user_autostart(install_dir: Path) -> None:
    if os.name != "nt":
        return
    import winreg

    key_path = r"Software\Microsoft\Windows\CurrentVersion\Run"
    try:
        with winreg.OpenKey(
            winreg.HKEY_CURRENT_USER,
            key_path,
            0,
            winreg.KEY_QUERY_VALUE | winreg.KEY_SET_VALUE,
        ) as key:
            current_value, _ = winreg.QueryValueEx(key, STARTUP_VALUE_NAME)
            expected_script = str((install_dir / "Start-NWOS-Hidden.vbs").resolve())
            if expected_script.casefold() not in current_value.casefold():
                raise RuntimeError(
                    "The NWOS startup registry entry was changed; refusing to remove it."
                )
            winreg.DeleteValue(key, STARTUP_VALUE_NAME)
    except FileNotFoundError:
        return


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Install or uninstall NWOS without .NET."
    )
    parser.add_argument(
        "--install-dir",
        type=Path,
        default=None,
        help="Per-user install directory (default: platform-specific NWOS Portable folder).",
    )
    parser.add_argument(
        "--autostart",
        action="store_true",
        help="Start the Python core hidden at the next Windows sign-in.",
    )
    parser.add_argument(
        "--launch",
        action="store_true",
        help="Install and start the native NWOS desktop application.",
    )
    parser.add_argument(
        "--uninstall",
        action="store_true",
        help="Remove this marked NWOS Portable install without deleting user data.",
    )
    args = parser.parse_args(argv)
    install_dir = args.install_dir or default_install_directory()

    try:
        if args.uninstall:
            uninstall(install_dir)
            print(f"NWOS Portable removed from {install_dir}")
        else:
            installed = install(
                install_dir,
                enable_autostart=args.autostart,
                launch=args.launch,
            )
            print(f"NWOS installed to {installed}")
            print(f"Start it with: {installed / 'Start-NWOS.bat'}")
            print("No .NET runtime or SDK is used by this installer or portable core.")
    except (OSError, RuntimeError, FileNotFoundError) as exc:
        print(f"NWOS Portable setup failed: {exc}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
