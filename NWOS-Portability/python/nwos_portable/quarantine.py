from __future__ import annotations

import json
import logging
import os
from pathlib import Path
import re
import shutil
import threading
import uuid


_QUARANTINE_ID = re.compile(r"[0-9a-f]{32}\Z")


class QuarantineService:
    """Reversibly moves explicitly selected files within Alice's watched directory."""

    def __init__(
        self,
        state_directory: str | os.PathLike[str],
        allowed_directory: str | os.PathLike[str],
        logger: logging.Logger | None = None,
    ) -> None:
        self._directory = Path(state_directory).expanduser() / "quarantine"
        self._allowed_directory = Path(allowed_directory).expanduser().resolve()
        self._manifest_path = self._directory / "manifest.json"
        self._logger = logger or logging.getLogger(__name__)
        self._lock = threading.RLock()

    def list_quarantined(self) -> dict[str, str]:
        with self._lock:
            manifest = self._load_manifest()
            return {
                quarantine_id: original_path
                for quarantine_id, original_path in manifest.items()
                if self._find_quarantined_file(quarantine_id) is not None
            }

    def quarantine(self, file_path: str | os.PathLike[str]) -> str:
        source = Path(file_path).expanduser()
        self._require_watched_path(source)
        if source.is_symlink() or not source.is_file():
            raise FileNotFoundError(f"File is missing or is a symbolic link: {source}")
        source = source.resolve()

        with self._lock:
            if source.is_symlink() or not source.is_file():
                raise FileNotFoundError(f"File is missing or is a symbolic link: {source}")
            self._directory.mkdir(parents=True, exist_ok=True)
            manifest = self._load_manifest()
            quarantine_id = uuid.uuid4().hex
            destination = self._directory / (
                f"{quarantine_id}{source.suffix}.quarantined"
            )
            shutil.move(str(source), str(destination))
            manifest[quarantine_id] = str(source)
            try:
                self._save_manifest(manifest)
            except OSError:
                try:
                    shutil.move(str(destination), str(source))
                except OSError:
                    self._logger.exception(
                        "Could not roll back Alice quarantine after manifest update failed."
                    )
                raise
            return quarantine_id

    def restore(self, quarantine_id: str) -> None:
        if not isinstance(quarantine_id, str) or _QUARANTINE_ID.fullmatch(quarantine_id) is None:
            raise ValueError("quarantineId must be a 32-character hexadecimal ID")

        with self._lock:
            manifest = self._load_manifest()
            original_path = manifest.get(quarantine_id)
            if original_path is None:
                raise ValueError(f"No quarantine entry exists for ID {quarantine_id!r}")

            destination = Path(original_path)
            self._require_watched_path(destination)
            quarantined_file = self._find_quarantined_file(quarantine_id)
            if quarantined_file is None:
                raise FileNotFoundError("The quarantined file is missing.")
            if destination.exists() or destination.is_symlink():
                raise FileExistsError(f"Refusing to overwrite existing file: {destination}")

            destination.parent.mkdir(parents=True, exist_ok=True)
            shutil.move(str(quarantined_file), str(destination))
            del manifest[quarantine_id]
            try:
                self._save_manifest(manifest)
            except OSError:
                try:
                    shutil.move(str(destination), str(quarantined_file))
                except OSError:
                    self._logger.exception(
                        "Could not roll back Alice restore after manifest update failed."
                    )
                raise

    def _require_watched_path(self, path: Path) -> None:
        resolved = path.resolve()
        try:
            resolved.relative_to(self._allowed_directory)
        except ValueError as exc:
            raise ValueError("Alice may only quarantine or restore files in its watched directory") from exc

    def _load_manifest(self) -> dict[str, str]:
        try:
            value = json.loads(self._manifest_path.read_text(encoding="utf-8"))
        except FileNotFoundError:
            return {}
        except (OSError, json.JSONDecodeError) as exc:
            raise RuntimeError(f"Could not read Alice quarantine manifest: {exc}") from exc
        if not isinstance(value, dict):
            raise RuntimeError("Alice quarantine manifest must be a JSON object")
        manifest: dict[str, str] = {}
        for quarantine_id, original_path in value.items():
            if (
                isinstance(quarantine_id, str)
                and _QUARANTINE_ID.fullmatch(quarantine_id)
                and isinstance(original_path, str)
            ):
                manifest[quarantine_id] = original_path
            else:
                self._logger.warning("Ignoring invalid Alice quarantine manifest entry.")
        return manifest

    def _find_quarantined_file(self, quarantine_id: str) -> Path | None:
        if _QUARANTINE_ID.fullmatch(quarantine_id) is None or not self._directory.is_dir():
            return None
        matches = [
            path
            for path in self._directory.glob(f"{quarantine_id}*.quarantined")
            if path.is_file() and not path.is_symlink()
        ]
        if len(matches) > 1:
            raise RuntimeError(f"Multiple quarantine files exist for ID {quarantine_id!r}")
        return matches[0] if matches else None

    def _save_manifest(self, manifest: dict[str, str]) -> None:
        self._directory.mkdir(parents=True, exist_ok=True)
        temporary_path = self._directory / f".manifest-{uuid.uuid4().hex}.tmp"
        try:
            with temporary_path.open("x", encoding="utf-8", newline="\n") as manifest_file:
                json.dump(manifest, manifest_file, ensure_ascii=False, indent=2)
                manifest_file.write("\n")
                manifest_file.flush()
                os.fsync(manifest_file.fileno())
            os.replace(temporary_path, self._manifest_path)
        finally:
            try:
                temporary_path.unlink()
            except FileNotFoundError:
                pass
