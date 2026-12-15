from __future__ import annotations

import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import time
from typing import Any
from urllib.error import URLError
from urllib.request import Request, ProxyHandler, build_opener, urlopen


API_BASE = "http://127.0.0.1:11434"
RELEASE_BASE = "https://github.com/ollama/ollama/releases/latest/download"
INSTALLER_NAME = "OllamaSetup.exe"
MIN_FREE_BYTES = 8 * 1024**3


def _get(url: str, *, timeout: int = 60) -> bytes:
    request = Request(url, headers={"User-Agent": "NWOS-Setup"})
    with urlopen(request, timeout=timeout) as response:
        return response.read()


def _download(url: str, target: Path) -> None:
    request = Request(url, headers={"User-Agent": "NWOS-Setup"})
    temporary = target.with_suffix(target.suffix + ".download")
    try:
        with urlopen(request, timeout=60) as response, temporary.open("wb") as output:
            total = int(response.headers.get("Content-Length", "0") or "0")
            downloaded = 0
            last_reported = -1
            while chunk := response.read(1024 * 1024):
                output.write(chunk)
                downloaded += len(chunk)
                if total:
                    percent = downloaded * 100 // total
                    if percent >= last_reported + 5:
                        print(f"Ollama download: {percent}%")
                        last_reported = percent
            if total and downloaded != total:
                raise RuntimeError(
                    f"Incomplete Ollama download (expected {total} bytes, got {downloaded})"
                )
        temporary.replace(target)
    finally:
        temporary.unlink(missing_ok=True)


def _expected_hash(checksums: str) -> str:
    for line in checksums.splitlines():
        match = re.match(
            r"^\s*([0-9a-fA-F]{64})\s+\*?OllamaSetup\.exe\s*$",
            line,
        )
        if match:
            return match.group(1).lower()
    raise RuntimeError("Official release checksum does not contain OllamaSetup.exe")


def find_installed_ollama() -> str | None:
    """Return an existing ollama.exe, or None when Ollama is not installed."""
    return _find_ollama()


def _find_ollama() -> str | None:
    executable = shutil.which("ollama")
    if executable:
        return executable

    install_roots = (
        Path(os.environ["LOCALAPPDATA"]) / "Programs" / "Ollama"
        if os.environ.get("LOCALAPPDATA")
        else None,
        Path(os.environ["ProgramFiles"]) / "Ollama"
        if os.environ.get("ProgramFiles")
        else None,
        Path(os.environ["ProgramFiles(x86)"]) / "Ollama"
        if os.environ.get("ProgramFiles(x86)")
        else None,
    )
    for root in install_roots:
        if root is not None:
            installed = root / "ollama.exe"
            if installed.is_file():
                return str(installed)
    return None


def _companion_installer() -> Path | None:
    if getattr(sys, "frozen", False):
        setup_dir = Path(sys.executable).resolve().parent
    else:
        setup_dir = Path(__file__).resolve().parent
    companion = setup_dir / INSTALLER_NAME
    return companion if companion.is_file() else None


def _verify_authenticode(path: Path) -> None:
    quoted_path = "'" + str(path).replace("'", "''") + "'"
    script = (
        f"$signature = Get-AuthenticodeSignature -LiteralPath {quoted_path}; "
        "if ($signature.Status -notin @('Valid', 'NotSigned')) { "
        "Write-Error \"Invalid Ollama installer signature: $($signature.Status)\"; exit 1 }"
    )
    result = subprocess.run(
        ["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", script],
        capture_output=True,
        text=True,
        check=False,
    )
    if result.returncode:
        detail = result.stderr.strip() or result.stdout.strip()
        raise RuntimeError(detail or "Ollama installer Authenticode signature is invalid")


def _verify_installer(path: Path, expected_hash: str) -> None:
    digest = hashlib.sha256()
    with path.open("rb") as installer:
        for chunk in iter(lambda: installer.read(1024 * 1024), b""):
            digest.update(chunk)
    actual_hash = digest.hexdigest()
    if actual_hash.lower() != expected_hash.lower():
        raise RuntimeError(
            f"Ollama installer SHA-256 mismatch (expected {expected_hash}, found {actual_hash})"
        )
    _verify_authenticode(path)


def _api_json(path: str, *, timeout: int = 10) -> dict[str, Any]:
    with _local_urlopen(f"{API_BASE}{path}", timeout=timeout) as response:
        return json.load(response)


def _local_urlopen(request: Request | str, *, timeout: int) -> Any:
    opener = build_opener(ProxyHandler({}))
    return opener.open(request, timeout=timeout)


def _start_server_if_needed(ollama: str) -> None:
    try:
        _api_json("/api/version", timeout=3)
        return
    except (OSError, URLError, TimeoutError):
        pass

    flags = getattr(subprocess, "CREATE_NO_WINDOW", 0) | getattr(
        subprocess, "DETACHED_PROCESS", 0
    )
    subprocess.Popen(
        [ollama, "serve"],
        stdin=subprocess.DEVNULL,
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
        creationflags=flags,
    )
    deadline = time.monotonic() + 60
    while time.monotonic() < deadline:
        try:
            _api_json("/api/version", timeout=3)
            return
        except (OSError, URLError, TimeoutError):
            time.sleep(2)
    raise RuntimeError(f"Ollama server did not start at {API_BASE}")


def _model_installed(model: str) -> bool:
    try:
        models = _api_json("/api/tags").get("models", [])
    except (OSError, URLError, TimeoutError, ValueError):
        return False
    return any(
        isinstance(entry, dict)
        and isinstance(entry.get("name"), str)
        and (entry["name"] == model or entry["name"].startswith(model + ":"))
        for entry in models
    )


def _set_user_environment(model: str) -> None:
    import winreg

    with winreg.CreateKeyEx(
        winreg.HKEY_CURRENT_USER, "Environment", 0, winreg.KEY_SET_VALUE
    ) as key:
        winreg.SetValueEx(key, "NWOS_AI_PROVIDER", 0, winreg.REG_SZ, "local")
        winreg.SetValueEx(key, "NWOS_LOCAL_AI_MODEL", 0, winreg.REG_SZ, model)
    os.environ["NWOS_AI_PROVIDER"] = "local"
    os.environ["NWOS_LOCAL_AI_MODEL"] = model


def install_local_ai(model: str = "llama3.2", installer_path: Path | None = None) -> None:
    if os.name != "nt":
        raise OSError("Ollama local AI setup is supported on Windows only")
    if not model or model != model.strip():
        raise ValueError("The local AI model name must not be empty or padded with spaces")

    local_app_data = os.environ.get("LOCALAPPDATA")
    if not local_app_data:
        raise RuntimeError("LOCALAPPDATA is not set; cannot install local AI")
    work_dir = Path(local_app_data) / "NWOS" / "local-ai-setup"

    ollama = _find_ollama()
    downloaded_installer: Path | None = None
    if ollama:
        print(
            "Ollama ist bereits installiert "
            f"({ollama}). Der Download von OllamaSetup.exe wird übersprungen."
        )
    else:
        work_dir.mkdir(parents=True, exist_ok=True)
        if shutil.disk_usage(work_dir).free < MIN_FREE_BYTES:
            raise RuntimeError("At least 8 GB of free space is required to download Ollama and a model")
        installer_path = installer_path or _companion_installer()
        if installer_path is not None:
            installer = installer_path.expanduser().resolve()
            if not installer.is_file():
                raise FileNotFoundError(f"Ollama installer not found: {installer}")
            local_checksums = installer.parent / "sha256sum.txt"
            if local_checksums.is_file():
                checksum_text = local_checksums.read_text(encoding="utf-8")
            else:
                checksum_text = _get(f"{RELEASE_BASE}/sha256sum.txt").decode("utf-8")
        else:
            print("Downloading the official Ollama installer and release checksum...")
            checksum_text = _get(f"{RELEASE_BASE}/sha256sum.txt").decode("utf-8")
            installer = work_dir / INSTALLER_NAME
            print("Downloading OllamaSetup.exe (large download)...")
            _download(f"{RELEASE_BASE}/{INSTALLER_NAME}", installer)
            downloaded_installer = installer

        try:
            _verify_installer(installer, _expected_hash(checksum_text))
            print("Installing Ollama for the current Windows user...")
            completed = subprocess.run(
                [
                    str(installer),
                    "/VERYSILENT",
                    "/SUPPRESSMSGBOXES",
                    "/NORESTART",
                    "/SP-",
                ],
                check=False,
            )
            if completed.returncode:
                raise RuntimeError(
                    f"Ollama installer exited with code {completed.returncode}"
                )
            ollama = _find_ollama()
            if not ollama:
                raise RuntimeError("Ollama installer finished but ollama.exe was not found")
        finally:
            if downloaded_installer is not None:
                downloaded_installer.unlink(missing_ok=True)

    print("Starting the local Ollama service...")
    _start_server_if_needed(ollama)
    if not _model_installed(model):
        work_dir.mkdir(parents=True, exist_ok=True)
        if shutil.disk_usage(work_dir).free < MIN_FREE_BYTES:
            raise RuntimeError(f"At least 8 GB of free space is required to download model {model}")
        print(f"Downloading model {model} (model size depends on the selected model)...")
        completed = subprocess.run([ollama, "pull", model], check=False)
        if completed.returncode:
            raise RuntimeError(f"ollama pull {model} failed with code {completed.returncode}")

    payload = json.dumps(
        {
            "model": model,
            "max_tokens": 24,
            "messages": [{"role": "user", "content": "Reply with: ready"}],
        }
    ).encode("utf-8")
    request = Request(
        f"{API_BASE}/v1/chat/completions",
        data=payload,
        headers={"Content-Type": "application/json; charset=utf-8"},
        method="POST",
    )
    try:
        with _local_urlopen(request, timeout=300) as response:
            result = json.load(response)
    except (OSError, URLError, TimeoutError, ValueError) as error:
        raise RuntimeError(f"Local model self-test failed: {error}") from error
    choices = result.get("choices", [])
    if not choices or not choices[0].get("message", {}).get("content", "").strip():
        raise RuntimeError("Local model self-test returned an empty response")

    _set_user_environment(model)
    print(f"Local AI is ready with {model}. Restart NWOS to use it.")


def main() -> int:
    import argparse

    parser = argparse.ArgumentParser(description="Install Ollama and enable NWOS local AI.")
    parser.add_argument("--model", default="llama3.2")
    parser.add_argument("--ollama-installer", type=Path, default=None)
    args = parser.parse_args()
    try:
        install_local_ai(args.model, args.ollama_installer)
    except (OSError, RuntimeError, ValueError) as error:
        print(f"Local AI setup failed: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
