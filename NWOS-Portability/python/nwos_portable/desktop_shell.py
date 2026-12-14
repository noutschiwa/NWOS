from __future__ import annotations

import asyncio
import base64
from dataclasses import dataclass, field
from datetime import datetime, timedelta, timezone
import hashlib
import hmac
import json
import math
import os
from pathlib import Path
import re
import secrets
from typing import Any
from uuid import uuid4

from .contracts import ModuleMessage, PermissionScope
from .json_storage import write_json_atomic


MODULE_ID = "nwos.desktopshell"

_BOX_DISPLAY_MODES = {"hover": 0, "static": 1}
_BOX_ITEM_KINDS = {"file": 0, "folder": 1, "shortcut": 2, "widget": 3}
DEFAULT_OPACITY = 0.85
MIN_OPACITY = 0.2
MAX_OPACITY = 1.0
DEFAULT_ICON_SIZE = 48
MIN_ICON_SIZE = 16
MAX_ICON_SIZE = 128
MAX_NAME_LENGTH = 100
_TINT_PATTERN = re.compile(r"#[0-9A-Fa-f]{6}")
_PASSWORD_ITERATIONS = 600_000
_PASSWORD_SALT_BYTES = 16
_PASSWORD_HASH_BYTES = 32
_PASSWORD_MIN_LENGTH = 8
_PASSWORD_MAX_LENGTH = 128
_MAX_FAILED_UNLOCKS = 5
_UNLOCK_LOCKOUT_SECONDS = 30


@dataclass(slots=True)
class BoxItem:
    item_id: str
    source_path: str
    kind: int
    added_at: datetime


@dataclass(slots=True)
class SmartBox:
    box_id: str
    name: str
    display_mode: int = _BOX_DISPLAY_MODES["hover"]
    width: int = 320
    height: int = 240
    position_x: int = 0
    position_y: int = 0
    opacity: float = DEFAULT_OPACITY
    is_collapsed: bool = False
    tint_color: str | None = None
    icon_size: int = DEFAULT_ICON_SIZE
    items: list[BoxItem] = field(default_factory=list)
    password_salt: bytes | None = None
    password_hash: bytes | None = None
    failed_password_attempts: int = 0
    password_lockout_until: datetime | None = None

    @property
    def has_password(self) -> bool:
        return self.password_salt is not None and self.password_hash is not None

    def set_password(self, password: str | None) -> None:
        if password is None:
            self.password_salt = None
            self.password_hash = None
            self.failed_password_attempts = 0
            self.password_lockout_until = None
            return
        if not isinstance(password, str) or not _PASSWORD_MIN_LENGTH <= len(password) <= _PASSWORD_MAX_LENGTH:
            raise ValueError(
                f"Das Passwort muss {_PASSWORD_MIN_LENGTH} bis {_PASSWORD_MAX_LENGTH} Zeichen lang sein."
            )
        salt = secrets.token_bytes(_PASSWORD_SALT_BYTES)
        password_hash = hashlib.pbkdf2_hmac(
            "sha256",
            password.encode("utf-8"),
            salt,
            _PASSWORD_ITERATIONS,
            dklen=_PASSWORD_HASH_BYTES,
        )
        self.password_salt = salt
        self.password_hash = password_hash
        self.failed_password_attempts = 0
        self.password_lockout_until = None

    def verify_password(self, password: str) -> bool:
        if not self.has_password:
            return True
        candidate = hashlib.pbkdf2_hmac(
            "sha256",
            password.encode("utf-8"),
            self.password_salt,
            _PASSWORD_ITERATIONS,
            dklen=_PASSWORD_HASH_BYTES,
        )
        return hmac.compare_digest(candidate, self.password_hash)


@dataclass(slots=True)
class SearchResult:
    path: str
    display_name: str
    kind: int


class DesktopShellModule:
    """Portable implementation of NWOS's Cardinal desktop-shell contract."""

    def __init__(self, state_directory: str | os.PathLike[str]) -> None:
        directory = Path(state_directory)
        self._icon_state_path = directory / "icon-visibility.json"
        self._box_state_path = directory / "smartboxes.json"
        self._visibility_by_icon_id: dict[str, bool] = {}
        self._boxes: dict[str, SmartBox] = {}
        self._unlocked_box_ids: set[str] = set()
        self._search_entries: list[SearchResult] = []
        self._lock = asyncio.Lock()
        self._loaded = False

    async def handle_message(self, message: ModuleMessage) -> ModuleMessage:
        await self._ensure_loaded()
        async with self._lock:
            payload = json.loads(message.payload_json)
            if not isinstance(payload, dict):
                raise ValueError("Desktop-Shell-Nachricht muss ein JSON-Objekt enthalten.")

            if message.message_type == "icon.toggleVisibility":
                icon_id = self._string(payload, "iconId")
                is_visible = not self._visibility_by_icon_id.get(icon_id, True)
                self._visibility_by_icon_id[icon_id] = is_visible
                result: Any = {"iconId": icon_id, "isVisible": is_visible}
                self._save_icons()
            elif message.message_type == "icon.listStates":
                result = dict(self._visibility_by_icon_id)
            elif message.message_type == "box.create":
                name = self._string(payload, "name").strip()
                if len(name) > 100:
                    raise ValueError("name darf höchstens 100 Zeichen haben.")
                box = SmartBox(uuid4().hex, name)
                self._boxes[box.box_id] = box
                result = self._describe_box(box)
                self._save_boxes()
            elif message.message_type == "box.update":
                box = self._get_box(payload)
                password_present = "password" in payload
                password = payload.get("password")
                if password_present:
                    if password is not None and (
                        not isinstance(password, str)
                        or not _PASSWORD_MIN_LENGTH <= len(password) <= _PASSWORD_MAX_LENGTH
                    ):
                        raise ValueError(
                            f"Das Passwort muss {_PASSWORD_MIN_LENGTH} bis {_PASSWORD_MAX_LENGTH} Zeichen lang sein."
                        )
                    if box.has_password and box.box_id not in self._unlocked_box_ids:
                        raise ValueError("Die Box ist gesperrt. Entsperre sie zuerst.")
                self._apply_box_update(box, payload)
                if password_present:
                    box.set_password(password)
                    self._unlocked_box_ids.discard(box.box_id)
                result = self._describe_box(box)
                self._save_boxes()
            elif message.message_type == "box.delete":
                box = self._get_box(payload)
                del self._boxes[box.box_id]
                self._unlocked_box_ids.discard(box.box_id)
                result = {"boxId": box.box_id, "deleted": True}
                self._save_boxes()
            elif message.message_type == "box.unlock":
                box = self._get_box(payload)
                password = payload.get("password")
                if not isinstance(password, str) or len(password) > _PASSWORD_MAX_LENGTH:
                    raise ValueError(
                        f"password muss eine Zeichenkette mit höchstens {_PASSWORD_MAX_LENGTH} Zeichen sein."
                    )
                now = datetime.now(timezone.utc)
                if box.password_lockout_until is not None and box.password_lockout_until > now:
                    raise ValueError("Zu viele Fehlversuche. Bitte warte 30 Sekunden.")
                if not box.has_password or box.verify_password(password):
                    self._unlocked_box_ids.add(box.box_id)
                    box.failed_password_attempts = 0
                    box.password_lockout_until = None
                    self._save_boxes()
                    result = {"boxId": box.box_id, "unlocked": True}
                else:
                    box.failed_password_attempts += 1
                    if box.failed_password_attempts >= _MAX_FAILED_UNLOCKS:
                        box.failed_password_attempts = 0
                        box.password_lockout_until = now + timedelta(
                            seconds=_UNLOCK_LOCKOUT_SECONDS
                        )
                        self._save_boxes()
                        raise ValueError("Zu viele Fehlversuche. Bitte warte 30 Sekunden.")
                    self._save_boxes()
                    raise ValueError("Das Passwort ist falsch.")
            elif message.message_type == "box.lock":
                box = self._get_box(payload)
                self._unlocked_box_ids.discard(box.box_id)
                result = {"boxId": box.box_id, "locked": box.has_password}
            elif message.message_type == "box.removeItem":
                box = self._get_box(payload)
                self._ensure_box_unlocked(box)
                item_id = self._string(payload, "itemId")
                remaining = [item for item in box.items if item.item_id != item_id]
                if len(remaining) == len(box.items):
                    raise ValueError(
                        f"Eintrag {item_id!r} existiert nicht in Box {box.box_id!r}."
                    )
                box.items[:] = remaining
                result = {"boxId": box.box_id, "itemId": item_id, "removed": True}
                self._save_boxes()
            elif message.message_type == "box.list":
                result = [
                    self._describe_box(
                        box,
                        include_items=True,
                        is_locked=box.has_password and box.box_id not in self._unlocked_box_ids,
                    )
                    for box in self._boxes.values()
                ]
            elif message.message_type == "box.addItem":
                box = self._get_box(payload)
                self._ensure_box_unlocked(box)
                source_path = self._string(payload, "sourcePath")
                kind = self._item_kind(payload.get("kind"))
                item = BoxItem(uuid4().hex, source_path, kind, datetime.now(timezone.utc))
                box.items.append(item)
                result = self._describe_item(item)
                self._save_boxes()
            elif message.message_type == "box.search":
                box = self._get_box(payload)
                query = payload.get("query", "")
                if query is None:
                    query = ""
                if not isinstance(query, str):
                    raise ValueError("query muss eine Zeichenkette sein.")
                result = [
                    self._describe_item(item)
                    for item in box.items
                    if (not box.has_password or box.box_id in self._unlocked_box_ids)
                    and (
                        not query.strip()
                        or query.casefold() in Path(item.source_path).name.casefold()
                    )
                ]
            elif message.message_type == "search.global":
                query = payload.get("query", "")
                if query is None:
                    query = ""
                if not isinstance(query, str):
                    raise ValueError("query muss eine Zeichenkette sein.")
                result = self._search(query)
            elif message.message_type == "search.rebuildIndex":
                root_directory = self._string(payload, "rootDirectory")
                self._search_entries = self._collect_search_entries(root_directory)
                result = {"entryCount": len(self._search_entries)}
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
            created_at=datetime.now().astimezone(),
        )

    async def _ensure_loaded(self) -> None:
        if self._loaded:
            return
        async with self._lock:
            if self._loaded:
                return
            self._visibility_by_icon_id = self._load_visibility()
            self._boxes = self._load_boxes()
            self._loaded = True

    def _load_visibility(self) -> dict[str, bool]:
        if not self._icon_state_path.exists():
            return {}
        loaded = json.loads(self._icon_state_path.read_text(encoding="utf-8"))
        if not isinstance(loaded, dict) or any(
            not isinstance(key, str) or type(value) is not bool
            for key, value in loaded.items()
        ):
            raise ValueError(f"Ungültiger Icon-Sichtbarkeitsspeicher: {self._icon_state_path}")
        return loaded

    def _load_boxes(self) -> dict[str, SmartBox]:
        if not self._box_state_path.exists():
            return {}
        records = json.loads(self._box_state_path.read_text(encoding="utf-8"))
        if not isinstance(records, list):
            raise ValueError(f"Box-Speicher muss eine JSON-Liste sein: {self._box_state_path}")

        boxes: dict[str, SmartBox] = {}
        for record in records:
            if not isinstance(record, dict):
                raise ValueError(f"Ungültiger Box-Eintrag in {self._box_state_path}")
            box_id = self._record_string(record, "BoxId")
            if not box_id or box_id in boxes:
                raise ValueError("Box-IDs im persistenten Speicher müssen eindeutig und nicht leer sein.")
            mode = self._record_enum(record, "DisplayMode", _BOX_DISPLAY_MODES)
            items_data = record.get("Items")
            if not isinstance(items_data, list):
                raise ValueError("Items muss eine JSON-Liste sein.")

            box = SmartBox(
                box_id=box_id,
                name=self._record_string(record, "Name"),
                display_mode=mode,
                width=self._record_integer(record, "Width"),
                height=self._record_integer(record, "Height"),
                position_x=self._record_integer(record, "PositionX"),
                position_y=self._record_integer(record, "PositionY"),
                opacity=record.get("Opacity", DEFAULT_OPACITY),
                is_collapsed=record.get("IsCollapsed", False),
                tint_color=record.get("TintColor"),
                icon_size=record.get("IconSize", DEFAULT_ICON_SIZE),
                password_salt=self._decode_password_part(record, "PasswordSalt", _PASSWORD_SALT_BYTES),
                password_hash=self._decode_password_part(record, "PasswordHash", _PASSWORD_HASH_BYTES),
                failed_password_attempts=self._record_password_failures(record),
                password_lockout_until=self._record_lockout(record),
            )
            has_salt = box.password_salt is not None
            has_hash = box.password_hash is not None
            if has_salt != has_hash:
                raise ValueError("PasswordSalt und PasswordHash müssen gemeinsam vorhanden sein.")
            if has_salt and record.get("PasswordIterations") != _PASSWORD_ITERATIONS:
                raise ValueError("PasswordIterations enthält einen ungültigen Wert.")
            for item_data in items_data:
                if not isinstance(item_data, dict):
                    raise ValueError("Ungültiger Box-Eintrag in Items.")
                item_kind = self._record_enum(item_data, "Kind", _BOX_ITEM_KINDS)
                added_at = item_data.get("AddedAt")
                if not isinstance(added_at, str):
                    raise ValueError("AddedAt muss eine Datumszeichenkette sein.")
                box.items.append(
                    BoxItem(
                        item_id=self._record_string(item_data, "ItemId"),
                        source_path=self._record_string(item_data, "SourcePath"),
                        kind=item_kind,
                        added_at=self._parse_datetime(added_at),
                    )
                )
            boxes[box_id] = box
        return boxes

    def _save_icons(self) -> None:
        write_json_atomic(self._icon_state_path, self._visibility_by_icon_id)

    def _save_boxes(self) -> None:
        records = [
            {
                "BoxId": box.box_id,
                "Name": box.name,
                "DisplayMode": box.display_mode,
                "Width": box.width,
                "Height": box.height,
                "PositionX": box.position_x,
                "PositionY": box.position_y,
                "Opacity": box.opacity,
                "IsCollapsed": box.is_collapsed,
                "TintColor": box.tint_color,
                "IconSize": box.icon_size,
                "PasswordSalt": base64.b64encode(box.password_salt).decode("ascii")
                if box.password_salt is not None
                else None,
                "PasswordHash": base64.b64encode(box.password_hash).decode("ascii")
                if box.password_hash is not None
                else None,
                "PasswordIterations": _PASSWORD_ITERATIONS if box.has_password else 0,
                "FailedPasswordAttempts": box.failed_password_attempts,
                "PasswordLockoutUntilUtc": box.password_lockout_until.isoformat()
                if box.password_lockout_until is not None
                else None,
                "Items": [
                    {
                        "ItemId": item.item_id,
                        "SourcePath": item.source_path,
                        "Kind": item.kind,
                        "AddedAt": item.added_at.isoformat(),
                    }
                    for item in box.items
                ],
            }
            for box in self._boxes.values()
        ]
        write_json_atomic(self._box_state_path, records)

    def _get_box(self, payload: dict[str, Any]) -> SmartBox:
        box_id = self._string(payload, "boxId")
        try:
            return self._boxes[box_id]
        except KeyError as error:
            raise ValueError(f"Box {box_id!r} existiert nicht.") from error

    def _ensure_box_unlocked(self, box: SmartBox) -> None:
        if box.has_password and box.box_id not in self._unlocked_box_ids:
            raise PermissionError("Die Box ist gesperrt. Entsperre sie zuerst.")

    def _search(self, query: str) -> list[dict[str, Any]]:
        if not query.strip():
            return []
        folded_query = query.casefold()
        return [
            self._describe_search_result(entry)
            for entry in self._search_entries
            if folded_query in entry.display_name.casefold()
        ][:50]

    @classmethod
    def _collect_search_entries(cls, root_directory: str) -> list[SearchResult]:
        entries: list[SearchResult] = []
        visited: set[tuple[int, int]] = set()

        def walk(directory: str) -> None:
            try:
                stat = os.stat(directory, follow_symlinks=False)
                identity = (stat.st_dev, stat.st_ino)
                if identity in visited:
                    return
                visited.add(identity)
                with os.scandir(directory) as children:
                    items = list(children)
            except OSError:
                return

            files: list[SearchResult] = []
            directories: list[str] = []
            for child in items:
                try:
                    if child.is_symlink():
                        continue
                    if child.is_dir(follow_symlinks=False):
                        directories.append(child.path)
                    elif child.is_file(follow_symlinks=False):
                        files.append(SearchResult(child.path, child.name, 0))
                except OSError:
                    continue
            entries.extend(files)
            for child_directory in directories:
                entries.append(
                    SearchResult(child_directory, os.path.basename(child_directory), 1)
                )
                walk(child_directory)

        walk(root_directory)
        return entries

    def _describe_box(
        self,
        box: SmartBox,
        *,
        include_items: bool = False,
        is_locked: bool | None = None,
    ) -> dict[str, Any]:
        if is_locked is None:
            is_locked = box.has_password and box.box_id not in self._unlocked_box_ids
        result: dict[str, Any] = {
            "boxId": box.box_id,
            "name": box.name,
            "displayMode": box.display_mode,
            "width": box.width,
            "height": box.height,
            "opacity": box.opacity,
            "isCollapsed": box.is_collapsed,
            "tintColor": box.tint_color,
            "iconSize": box.icon_size,
            "hasPassword": box.has_password,
            "isLocked": is_locked,
        }
        if include_items:
            result["items"] = [
                {
                    "itemId": item.item_id,
                    "sourcePath": item.source_path,
                    "kind": item.kind,
                }
                for item in (() if is_locked else box.items)
            ]
        return result

    @staticmethod
    def _describe_item(item: BoxItem) -> dict[str, Any]:
        return {
            "itemId": item.item_id,
            "sourcePath": item.source_path,
            "kind": item.kind,
            "addedAt": item.added_at.isoformat(),
        }

    @staticmethod
    def _describe_search_result(result: SearchResult) -> dict[str, Any]:
        return {
            "path": result.path,
            "displayName": result.display_name,
            "kind": result.kind,
        }

    @staticmethod
    def _valid_opacity(value: Any) -> bool:
        return (
            type(value) in (int, float)
            and math.isfinite(value)
            and MIN_OPACITY <= value <= MAX_OPACITY
        )

    @staticmethod
    def _valid_icon_size(value: Any) -> bool:
        return type(value) is int and MIN_ICON_SIZE <= value <= MAX_ICON_SIZE

    @staticmethod
    def _normalize_tint(value: Any) -> str | None:
        if value is None:
            return None
        if not isinstance(value, str):
            raise ValueError('tintColor muss "#RRGGBB" oder null sein.')
        text = value.strip()
        if not text:
            return None
        if not _TINT_PATTERN.fullmatch(text):
            raise ValueError('tintColor muss "#RRGGBB" oder null sein.')
        return text.upper()

    @classmethod
    def _apply_box_update(cls, box: SmartBox, payload: dict[str, Any]) -> None:
        changes: dict[str, Any] = {}

        if "name" in payload:
            name = cls._string(payload, "name").strip()
            if len(name) > MAX_NAME_LENGTH:
                raise ValueError(f"name darf höchstens {MAX_NAME_LENGTH} Zeichen haben.")
            changes["name"] = name

        if "displayMode" in payload:
            mode = payload["displayMode"]
            if not isinstance(mode, str) or mode.casefold() not in _BOX_DISPLAY_MODES:
                raise ValueError('displayMode muss "hover" oder "static" sein.')
            changes["display_mode"] = _BOX_DISPLAY_MODES[mode.casefold()]

        if "opacity" in payload:
            opacity = payload["opacity"]
            if not cls._valid_opacity(opacity):
                raise ValueError(
                    f"opacity muss eine Zahl von {MIN_OPACITY} bis {MAX_OPACITY} sein."
                )
            changes["opacity"] = float(opacity)

        if "isCollapsed" in payload:
            collapsed = payload["isCollapsed"]
            if type(collapsed) is not bool:
                raise ValueError("isCollapsed muss true oder false sein.")
            changes["is_collapsed"] = collapsed

        if "tintColor" in payload:
            changes["tint_color"] = cls._normalize_tint(payload["tintColor"])

        if "iconSize" in payload:
            icon_size = payload["iconSize"]
            if not cls._valid_icon_size(icon_size):
                raise ValueError(
                    f"iconSize muss eine ganze Zahl von {MIN_ICON_SIZE} bis {MAX_ICON_SIZE} sein."
                )
            changes["icon_size"] = icon_size

        if not changes and "password" not in payload:
            raise ValueError(
                "box.update braucht mindestens eines der Felder name, displayMode, "
                "opacity, isCollapsed, tintColor, iconSize oder password."
            )
        for attribute, value in changes.items():
            setattr(box, attribute, value)

    @staticmethod
    def _item_kind(value: Any) -> int:
        if not isinstance(value, str):
            raise ValueError("kind muss eine Zeichenkette sein.")
        try:
            return _BOX_ITEM_KINDS[value.casefold()]
        except KeyError as error:
            raise ValueError(f"Unbekannter Box-Elementtyp {value!r}.") from error

    @staticmethod
    def _record_enum(record: dict[str, Any], name: str, values: dict[str, int]) -> int:
        value = record.get(name)
        if type(value) is int and value in values.values():
            return value
        if isinstance(value, str):
            for label, number in values.items():
                if value.casefold() == label:
                    return number
        raise ValueError(f"{name} enthält einen ungültigen Enum-Wert.")

    @staticmethod
    def _record_string(record: dict[str, Any], name: str) -> str:
        value = record.get(name)
        if not isinstance(value, str):
            raise ValueError(f"{name} muss eine Zeichenkette sein.")
        return value

    @staticmethod
    def _record_integer(record: dict[str, Any], name: str) -> int:
        value = record.get(name)
        if type(value) is not int:
            raise ValueError(f"{name} muss eine Ganzzahl sein.")
        return value

    @staticmethod
    def _decode_password_part(
        record: dict[str, Any], name: str, expected_bytes: int
    ) -> bytes | None:
        value = record.get(name)
        if value is None:
            return None
        if not isinstance(value, str):
            raise ValueError(f"{name} muss Base64-kodiert sein.")
        try:
            decoded = base64.b64decode(value, validate=True)
        except ValueError as error:
            raise ValueError(f"{name} enthält ungültiges Base64.") from error
        if len(decoded) != expected_bytes:
            raise ValueError(f"{name} hat eine ungültige Länge.")
        return decoded

    @staticmethod
    def _record_password_failures(record: dict[str, Any]) -> int:
        value = record.get("FailedPasswordAttempts", 0)
        if type(value) is not int or value < 0 or value >= _MAX_FAILED_UNLOCKS:
            raise ValueError("FailedPasswordAttempts enthält einen ungültigen Wert.")
        return value

    @staticmethod
    def _record_lockout(record: dict[str, Any]) -> datetime | None:
        value = record.get("PasswordLockoutUntilUtc")
        if value is None:
            return None
        if not isinstance(value, str):
            raise ValueError("PasswordLockoutUntilUtc muss ein Datum oder null sein.")
        try:
            parsed = datetime.fromisoformat(value.replace("Z", "+00:00"))
        except ValueError as error:
            raise ValueError("PasswordLockoutUntilUtc enthält ein ungültiges Datum.") from error
        if parsed.tzinfo is None:
            raise ValueError("PasswordLockoutUntilUtc muss eine Zeitzone enthalten.")
        return parsed.astimezone(timezone.utc)

    @staticmethod
    def _parse_datetime(value: str) -> datetime:
        try:
            return datetime.fromisoformat(value.replace("Z", "+00:00"))
        except ValueError as error:
            raise ValueError("AddedAt muss ein gültiges Datum enthalten.") from error

    @staticmethod
    def _string(payload: dict[str, Any], name: str) -> str:
        value = payload.get(name)
        if not isinstance(value, str) or not value.strip():
            raise ValueError(f"{name} muss eine nicht-leere Zeichenkette sein.")
        return value
