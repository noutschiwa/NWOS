from __future__ import annotations

import ctypes
import os
from pathlib import Path
import secrets
import sys
import tempfile


_SECRET_BYTES = 32
_FILE_HEADER = b"NWOS-IPC-AUTH-1\n"


def default_secret_path() -> Path:
    if sys.platform == "win32":
        local_app_data = os.environ.get("LOCALAPPDATA")
        if not local_app_data:
            raise RuntimeError("LOCALAPPDATA is required for per-user IPC authentication")
        return Path(local_app_data) / "NWOS" / "ipc-auth.bin"

    data_home = os.environ.get("XDG_DATA_HOME")
    if data_home:
        return Path(data_home) / "nwos" / "ipc-auth.bin"
    return Path.home() / ".local" / "share" / "nwos" / "ipc-auth.bin"


def load_or_create_secret(path: str | os.PathLike[str] | None = None) -> bytes:
    """Load a per-user IPC secret, protected by Windows DPAPI or POSIX mode 0600."""
    secret_path = Path(path) if path is not None else default_secret_path()
    secret_path.parent.mkdir(parents=True, exist_ok=True)

    try:
        protected = secret_path.read_bytes()
    except FileNotFoundError:
        secret = secrets.token_bytes(_SECRET_BYTES)
        protected = _protect(secret) if sys.platform == "win32" else secret
        descriptor, temporary_name = tempfile.mkstemp(
            prefix=".ipc-auth-",
            dir=secret_path.parent,
        )
        temporary_path = Path(temporary_name)
        try:
            with os.fdopen(descriptor, "wb") as file:
                file.write(_FILE_HEADER + protected)
                file.flush()
                os.fsync(file.fileno())
            if sys.platform != "win32":
                temporary_path.chmod(0o600)
            try:
                os.link(temporary_path, secret_path)
            except FileExistsError:
                pass
        finally:
            temporary_path.unlink(missing_ok=True)
        protected = secret_path.read_bytes()

    if not protected.startswith(_FILE_HEADER):
        raise ValueError(f"unrecognized IPC authentication file: {secret_path}")
    encoded_secret = protected[len(_FILE_HEADER) :]
    secret = _unprotect(encoded_secret) if sys.platform == "win32" else encoded_secret
    if len(secret) != _SECRET_BYTES:
        raise ValueError(f"invalid IPC authentication secret in {secret_path}")

    if sys.platform != "win32":
        secret_path.chmod(0o600)
        if secret_path.stat().st_mode & 0o077:
            raise PermissionError(f"IPC authentication file is accessible by other users: {secret_path}")
    return secret


class _DataBlob(ctypes.Structure):
    _fields_ = [
        ("cbData", ctypes.c_uint32),
        ("pbData", ctypes.POINTER(ctypes.c_ubyte)),
    ]


def _data_blob(value: bytes) -> tuple[_DataBlob, ctypes.Array[ctypes.c_ubyte] | None]:
    if not value:
        return _DataBlob(0, None), None
    buffer = (ctypes.c_ubyte * len(value)).from_buffer_copy(value)
    return _DataBlob(len(value), ctypes.cast(buffer, ctypes.POINTER(ctypes.c_ubyte))), buffer


def _crypt(data: bytes, unprotect: bool) -> bytes:
    if sys.platform != "win32":
        raise RuntimeError("Windows DPAPI is only available on Windows")

    crypt32 = ctypes.WinDLL("crypt32", use_last_error=True)
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    source, source_buffer = _data_blob(data)
    target = _DataBlob()
    description = ctypes.c_wchar_p()
    if unprotect:
        operation = crypt32.CryptUnprotectData
        operation.argtypes = [
            ctypes.POINTER(_DataBlob),
            ctypes.POINTER(ctypes.c_wchar_p),
            ctypes.POINTER(_DataBlob),
            ctypes.c_void_p,
            ctypes.c_void_p,
            ctypes.c_uint32,
            ctypes.POINTER(_DataBlob),
        ]
    else:
        operation = crypt32.CryptProtectData
        operation.argtypes = [
            ctypes.POINTER(_DataBlob),
            ctypes.c_wchar_p,
            ctypes.POINTER(_DataBlob),
            ctypes.c_void_p,
            ctypes.c_void_p,
            ctypes.c_uint32,
            ctypes.POINTER(_DataBlob),
        ]
    operation.restype = ctypes.c_int

    if unprotect:
        succeeded = operation(
            ctypes.byref(source),
            ctypes.byref(description),
            None,
            None,
            None,
            0x1,
            ctypes.byref(target),
        )
    else:
        succeeded = operation(
            ctypes.byref(source),
            "NWOS per-user IPC authentication",
            None,
            None,
            None,
            0x1,
            ctypes.byref(target),
        )
    if not succeeded:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        return ctypes.string_at(target.pbData, target.cbData)
    finally:
        kernel32.LocalFree.argtypes = [ctypes.c_void_p]
        kernel32.LocalFree.restype = ctypes.c_void_p
        kernel32.LocalFree(target.pbData)
        _ = source_buffer


def _protect(secret: bytes) -> bytes:
    return _crypt(secret, unprotect=False)


def _unprotect(value: bytes) -> bytes:
    return _crypt(value, unprotect=True)
