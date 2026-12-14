from __future__ import annotations

import asyncio
from dataclasses import dataclass, field
from datetime import datetime
import json
import os
from pathlib import Path
from typing import Any
from uuid import uuid4

from .contracts import ModuleMessage, PermissionScope
from .json_storage import write_json_atomic


MODULE_ID = "nwos.widgets"
CLOCK_WIDGET_ID = "nwos.widget.clock"


@dataclass(slots=True)
class WidgetInstance:
    instance_id: str
    widget_type_id: str
    position_x: int = 0
    position_y: int = 0
    width: int = 160
    height: int = 80
    is_enabled: bool = True
    settings: dict[str, str] = field(default_factory=dict)


class WidgetsModule:
    """Portable implementation of NWOS's persistent Cardinal widgets module."""

    def __init__(self, state_directory: str | os.PathLike[str]) -> None:
        self._storage_path = Path(state_directory) / "widgets.json"
        self._instances: dict[str, WidgetInstance] = {}
        self._lock = asyncio.Lock()
        self._loaded = False

    async def handle_message(self, message: ModuleMessage) -> ModuleMessage:
        await self._ensure_loaded()
        async with self._lock:
            payload = json.loads(message.payload_json)
            if not isinstance(payload, dict):
                raise ValueError("Widget-Nachricht muss ein JSON-Objekt enthalten.")

            if message.message_type == "widget.listTypes":
                result: Any = [
                    {
                        "widgetTypeId": CLOCK_WIDGET_ID,
                        "displayName": "Uhr",
                        "defaultWidth": 160,
                        "defaultHeight": 80,
                    }
                ]
            elif message.message_type == "widget.list":
                result = [self._describe(instance) for instance in self._instances.values()]
            elif message.message_type == "widget.create":
                result = self._create(payload)
                await self._save_locked()
            elif message.message_type == "widget.move":
                instance = self._get_instance(payload)
                instance.position_x = self._integer(payload, "x")
                instance.position_y = self._integer(payload, "y")
                result = self._describe(instance)
                await self._save_locked()
            elif message.message_type == "widget.resize":
                instance = self._get_instance(payload)
                width = self._integer(payload, "width")
                height = self._integer(payload, "height")
                if width <= 0 or height <= 0:
                    raise ValueError("Breite und Höhe müssen positiv sein.")
                instance.width = width
                instance.height = height
                result = self._describe(instance)
                await self._save_locked()
            elif message.message_type == "widget.setEnabled":
                instance = self._get_instance(payload)
                enabled = payload.get("isEnabled")
                if type(enabled) is not bool:
                    raise ValueError("isEnabled muss ein boolescher Wert sein.")
                instance.is_enabled = enabled
                result = self._describe(instance)
                await self._save_locked()
            elif message.message_type == "widget.remove":
                instance_id = self._string(payload, "instanceId")
                result = {"removed": self._instances.pop(instance_id, None) is not None}
                await self._save_locked()
            elif message.message_type == "widget.render":
                instance = self._get_instance(payload)
                result = self._render(instance)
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
            if self._storage_path.exists():
                records = json.loads(self._storage_path.read_text(encoding="utf-8"))
                if not isinstance(records, list):
                    raise ValueError(f"Widget-Speicher muss eine JSON-Liste sein: {self._storage_path}")
                loaded: dict[str, WidgetInstance] = {}
                for record in records:
                    if not isinstance(record, dict):
                        raise ValueError(f"Ungültiger Widget-Eintrag in {self._storage_path}")
                    instance = WidgetInstance(
                        instance_id=self._record_string(record, "InstanceId"),
                        widget_type_id=self._record_string(record, "WidgetTypeId"),
                        position_x=self._record_integer(record, "PositionX"),
                        position_y=self._record_integer(record, "PositionY"),
                        width=self._record_integer(record, "Width"),
                        height=self._record_integer(record, "Height"),
                        is_enabled=self._record_boolean(record, "IsEnabled"),
                        settings=self._record_settings(record),
                    )
                    if not instance.instance_id or instance.instance_id in loaded:
                        raise ValueError("Widget-IDs im persistenten Speicher müssen eindeutig und nicht leer sein.")
                    loaded[instance.instance_id] = instance
                self._instances = loaded
            self._loaded = True

    async def _save_locked(self) -> None:
        records = [
            {
                "InstanceId": instance.instance_id,
                "WidgetTypeId": instance.widget_type_id,
                "PositionX": instance.position_x,
                "PositionY": instance.position_y,
                "Width": instance.width,
                "Height": instance.height,
                "IsEnabled": instance.is_enabled,
                "Settings": instance.settings,
            }
            for instance in self._instances.values()
        ]
        write_json_atomic(self._storage_path, records)

    def _create(self, payload: dict[str, Any]) -> dict[str, Any]:
        widget_type_id = self._string(payload, "widgetTypeId")
        if widget_type_id != CLOCK_WIDGET_ID:
            raise ValueError(f"Widget-Typ {widget_type_id!r} ist nicht registriert.")
        instance = WidgetInstance(uuid4().hex, widget_type_id)
        self._instances[instance.instance_id] = instance
        return self._describe(instance)

    def _get_instance(self, payload: dict[str, Any]) -> WidgetInstance:
        instance_id = self._string(payload, "instanceId")
        try:
            return self._instances[instance_id]
        except KeyError as error:
            raise ValueError(f"Widget-Instanz {instance_id!r} existiert nicht.") from error

    @staticmethod
    def _describe(instance: WidgetInstance) -> dict[str, Any]:
        return {
            "instanceId": instance.instance_id,
            "widgetTypeId": instance.widget_type_id,
            "positionX": instance.position_x,
            "positionY": instance.position_y,
            "width": instance.width,
            "height": instance.height,
            "isEnabled": instance.is_enabled,
        }

    @staticmethod
    def _render(instance: WidgetInstance) -> dict[str, Any] | None:
        if not instance.is_enabled:
            return None
        now = datetime.now().astimezone()
        return {
            "widgetTypeId": instance.widget_type_id,
            "generatedAt": now.isoformat(),
            "values": {
                "time": now.strftime("%H:%M:%S"),
                "date": now.strftime("%A, %d. %B %Y"),
            },
        }

    @staticmethod
    def _string(payload: dict[str, Any], name: str) -> str:
        value = payload.get(name)
        if not isinstance(value, str) or not value.strip():
            raise ValueError(f"{name} muss eine nicht-leere Zeichenkette sein.")
        return value

    @staticmethod
    def _integer(payload: dict[str, Any], name: str) -> int:
        value = payload.get(name)
        if type(value) is not int:
            raise ValueError(f"{name} muss eine Ganzzahl sein.")
        return value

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
    def _record_boolean(record: dict[str, Any], name: str) -> bool:
        value = record.get(name)
        if type(value) is not bool:
            raise ValueError(f"{name} muss ein boolescher Wert sein.")
        return value

    @staticmethod
    def _record_settings(record: dict[str, Any]) -> dict[str, str]:
        value = record.get("Settings")
        if not isinstance(value, dict) or any(
            not isinstance(key, str) or not isinstance(item, str)
            for key, item in value.items()
        ):
            raise ValueError("Settings muss ein Objekt aus Zeichenketten sein.")
        return value
