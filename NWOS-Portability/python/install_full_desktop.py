from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from typing import Sequence
import zipfile

from local_ai_installer import install_local_ai


INSTALL_MARKER = "nwos-full-desktop.install.json"
INSTALL_NAME = "NWOS Full Desktop"


def default_install_directory() -> Path:
    local_app_data = os.environ.get("LOCALAPPDATA")
    if not local_app_data:
        raise RuntimeError("LOCALAPPDATA is not set; cannot choose the per-user install location")
    return Path(local_app_data) / "Programs" / "NWOS"


def _bundled_payload_path() -> Path:
    if getattr(sys, "frozen", False):
        return Path(sys._MEIPASS) / "NWOS-Full-Desktop.zip"
    raise RuntimeError("The complete NWOS desktop payload is available only in the packaged Setup.exe.")


def _powershell_quote(value: str) -> str:
    return "'" + value.replace("'", "''") + "'"


def _run_powershell(script: str) -> None:
    completed = subprocess.run(
        ["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", script],
        capture_output=True,
        text=True,
        check=False,
    )
    if completed.returncode:
        detail = completed.stderr.strip() or completed.stdout.strip()
        raise RuntimeError(f"Could not configure NWOS Windows shortcuts: {detail}")


def _stop_installed_processes(install_dir: Path) -> None:
    root = _powershell_quote(str(install_dir) + os.sep)
    script = (
        "$ErrorActionPreference = 'Stop'; "
        f"$root = [IO.Path]::GetFullPath({root}); "
        "Get-CimInstance Win32_Process | "
        "Where-Object { $_.ExecutablePath -and "
        "$_.ExecutablePath.StartsWith($root, [StringComparison]::OrdinalIgnoreCase) -and "
        "$_.Name -in @('NWOS.Bootstrap.Windows.exe', 'NWOS.DesktopShell.Ui.exe') } | "
        "ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction Stop }"
    )
    completed = subprocess.run(
        ["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", script],
        capture_output=True,
        text=True,
        check=False,
    )
    if completed.returncode:
        detail = completed.stderr.strip() or completed.stdout.strip()
        raise RuntimeError(f"Could not stop the existing NWOS desktop: {detail}")


def _write_launcher(install_dir: Path) -> Path:
    launcher = install_dir / "Start-NWOS.bat"
    launcher.write_text(
        "@echo off\r\n"
        "setlocal\r\n"
        'set "NWOS_ROOT=%~dp0"\r\n'
        'tasklist /fi "imagename eq NWOS.Bootstrap.Windows.exe" | find /i "NWOS.Bootstrap.Windows.exe" >nul\r\n'
        "if errorlevel 1 start \"\" /min \"%NWOS_ROOT%Application\\NWOS.Bootstrap.Windows.exe\"\r\n"
        "timeout /t 3 /nobreak >nul\r\n"
        'start "" "%NWOS_ROOT%Application\\NWOS.DesktopShell.Ui.exe"\r\n',
        encoding="ascii",
    )
    return launcher


def _create_shortcuts(install_dir: Path, launcher: Path) -> None:
    launcher_path = _powershell_quote(str(launcher))
    working_directory = _powershell_quote(str(install_dir))
    script = (
        "$ErrorActionPreference = 'Stop'; "
        "$shell = New-Object -ComObject WScript.Shell; "
        "$desktop = [Environment]::GetFolderPath('Desktop'); "
        "$programs = [Environment]::GetFolderPath('Programs'); "
        f"$target = {launcher_path}; "
        f"$working = {working_directory}; "
        "New-Item -ItemType Directory -Force -Path (Join-Path $programs 'NWOS') | Out-Null; "
        "foreach ($path in @((Join-Path $desktop 'NWOS.lnk'), "
        "(Join-Path (Join-Path $programs 'NWOS') 'NWOS.lnk'))) { "
        "if (Test-Path -LiteralPath $path) { "
        "$existing = $shell.CreateShortcut($path); "
        "if (-not [string]::Equals($existing.TargetPath, $target, "
        "[StringComparison]::OrdinalIgnoreCase)) { "
        "throw \"Refusing to overwrite an unrelated shortcut: $path\" } }; "
        "$shortcut = $shell.CreateShortcut($path); "
        "$shortcut.TargetPath = $target; $shortcut.WorkingDirectory = $working; "
        "$shortcut.Description = 'NWOS mit Taskleiste starten'; $shortcut.Save() }"
    )
    _run_powershell(script)


def _remove_shortcuts(install_dir: Path) -> None:
    launcher_path = _powershell_quote(str(install_dir / "Start-NWOS.bat"))
    script = (
        "$ErrorActionPreference = 'Stop'; "
        "$shell = New-Object -ComObject WScript.Shell; "
        "$desktop = [Environment]::GetFolderPath('Desktop'); "
        "$programs = [Environment]::GetFolderPath('Programs'); "
        f"$target = {launcher_path}; "
        "foreach ($path in @((Join-Path $desktop 'NWOS.lnk'), "
        "(Join-Path (Join-Path $programs 'NWOS') 'NWOS.lnk'))) { "
        "if (Test-Path -LiteralPath $path) { "
        "$shortcut = $shell.CreateShortcut($path); "
        "if ([string]::Equals($shortcut.TargetPath, $target, "
        "[StringComparison]::OrdinalIgnoreCase)) { Remove-Item -LiteralPath $path -Force } } }"
    )
    _run_powershell(script)


def _extract_payload(payload: Path, install_dir: Path) -> None:
    with tempfile.TemporaryDirectory(prefix=".nwos-stage-", dir=install_dir) as temporary:
        staging = Path(temporary).resolve()
        with zipfile.ZipFile(payload) as archive:
            for entry in archive.infolist():
                target = (staging / entry.filename).resolve()
                if target != staging and staging not in target.parents:
                    raise RuntimeError(f"Invalid path in NWOS desktop package: {entry.filename}")
                if entry.is_dir():
                    target.mkdir(parents=True, exist_ok=True)
                    continue
                target.parent.mkdir(parents=True, exist_ok=True)
                with archive.open(entry) as source, target.open("wb") as destination:
                    shutil.copyfileobj(source, destination)

        application = staging / "Application"
        if not (application / "NWOS.Bootstrap.Windows.exe").is_file():
            raise RuntimeError("The NWOS package is missing its Cardinal desktop core.")
        if not (application / "NWOS.DesktopShell.Ui.exe").is_file():
            raise RuntimeError("The NWOS package is missing its full taskbar interface.")
        shutil.copytree(application, install_dir / "Application", dirs_exist_ok=True)


def _is_recognized_install(install_dir: Path) -> bool:
    application = install_dir / "Application"
    if (
        (application / "NWOS.Bootstrap.Windows.exe").is_file()
        and (application / "NWOS.DesktopShell.Ui.exe").is_file()
    ):
        return True

    legacy_cardinal = install_dir / "Cardinal" / "NWOS.Bootstrap.Windows.exe"
    legacy_ui = install_dir / "Ui" / "NWOS.DesktopShell.Ui.exe"
    return legacy_cardinal.is_file() and legacy_ui.is_file()


def install(
    install_dir: Path,
    *,
    payload: Path | None = None,
    launch: bool = True,
    with_local_ai: bool = False,
    local_ai_model: str = "llama3.2",
    ollama_installer: Path | None = None,
) -> Path:
    if os.name != "nt":
        raise OSError("The full NWOS desktop shell can only be installed on Windows")
    install_dir = install_dir.expanduser().resolve()
    if install_dir.exists() and any(install_dir.iterdir()):
        marker_path = install_dir / INSTALL_MARKER
        if marker_path.is_file():
            try:
                marker = json.loads(marker_path.read_text(encoding="utf-8"))
            except (OSError, json.JSONDecodeError) as error:
                raise RuntimeError(f"NWOS install marker is invalid: {marker_path}") from error
            if marker.get("name") != INSTALL_NAME or marker.get("version") != 1:
                raise RuntimeError(f"Refusing to overwrite an unrecognized directory: {install_dir}")
        else:
            if not _is_recognized_install(install_dir):
                raise RuntimeError(
                    f"Refusing to overwrite an unrecognized directory: {install_dir}"
                )

    install_dir.mkdir(parents=True, exist_ok=True)
    _stop_installed_processes(install_dir)
    _extract_payload(payload or _bundled_payload_path(), install_dir)
    launcher = _write_launcher(install_dir)
    _create_shortcuts(install_dir, launcher)
    (install_dir / INSTALL_MARKER).write_text(
        json.dumps({"name": INSTALL_NAME, "version": 1}, indent=2),
        encoding="utf-8",
    )
    if with_local_ai:
        try:
            install_local_ai(local_ai_model, ollama_installer)
        except (OSError, RuntimeError, ValueError) as error:
            raise RuntimeError(
                f"NWOS was installed, but local AI setup failed: {error}"
            ) from error
    if launch:
        subprocess.Popen(
            ["cmd.exe", "/c", str(launcher)],
            cwd=install_dir,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        )
    return install_dir


def uninstall(install_dir: Path) -> None:
    install_dir = install_dir.expanduser().resolve()
    marker_path = install_dir / INSTALL_MARKER
    try:
        marker = json.loads(marker_path.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError) as error:
        raise RuntimeError(f"Refusing to remove unmarked NWOS directory: {install_dir}") from error
    if marker.get("name") != INSTALL_NAME or marker.get("version") != 1:
        raise RuntimeError(f"Refusing to remove unrecognized NWOS directory: {install_dir}")
    _stop_installed_processes(install_dir)
    _remove_shortcuts(install_dir)
    shutil.rmtree(install_dir)


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Install the full NWOS Windows desktop.")
    parser.add_argument("--install-dir", type=Path, default=None)
    parser.add_argument("--uninstall", action="store_true")
    parser.add_argument("--launch", action="store_true")
    parser.add_argument("--no-launch", action="store_true")
    local_ai_options = parser.add_mutually_exclusive_group()
    local_ai_options.add_argument(
        "--with-local-ai",
        action="store_true",
        help="Install Ollama, download a local model, and enable local AI (large download)",
    )
    local_ai_options.add_argument(
        "--without-local-ai",
        action="store_true",
        help="Skip the local AI setup prompt",
    )
    parser.add_argument("--local-ai-model", default="llama3.2")
    parser.add_argument(
        "--ollama-installer",
        type=Path,
        default=None,
        help="Use a local OllamaSetup.exe instead of downloading it",
    )
    args = parser.parse_args(argv)
    with_local_ai = args.with_local_ai
    if (
        not args.uninstall
        and not args.with_local_ai
        and not args.without_local_ai
        and sys.stdin.isatty()
    ):
        print("Local AI downloads the Ollama installer and a model (several GB).")
        answer = input("Install Ollama and enable local AI now? [y/N] ").strip().lower()
        with_local_ai = answer in {"y", "yes", "j", "ja"}
    try:
        install_dir = args.install_dir or default_install_directory()
        if args.uninstall:
            uninstall(install_dir)
            print(f"NWOS was removed from {install_dir}")
        else:
            installed = install(
                install_dir,
                launch=not args.no_launch,
                with_local_ai=with_local_ai,
                local_ai_model=args.local_ai_model,
                ollama_installer=args.ollama_installer,
            )
            print(f"NWOS with its full taskbar was installed to {installed}")
            print("Its bundled Windows runtime avoids requiring .NET to be preinstalled.")
    except (OSError, RuntimeError, zipfile.BadZipFile) as error:
        print(f"NWOS setup failed: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
