from __future__ import annotations

from dataclasses import dataclass
from datetime import datetime, timezone
from enum import IntEnum, IntFlag
import json
import struct
from typing import Any
from uuid import uuid4


MAX_MESSAGE_BYTES = 16 * 1024 * 1024
_FRAME_HEADER = struct.Struct("<i")


class PermissionScope(IntFlag):
    NONE = 0
    FILE_SYSTEM_READ = 1
    FILE_SYSTEM_WRITE = 2
    PROCESS_CONTROL = 4
    NETWORK_RESEARCH = 8
    NETWORK_GENERAL = 16
    SYSTEM_CHANGE = 32
    DEVICE_COMMUNICATION = 64


class ModuleMessageOutcome(IntEnum):
    DELIVERED = 0
    DENIED = 1
    PENDING_USER_CONFIRMATION = 2
    MODULE_FAILURE = 3


@dataclass(frozen=True, slots=True)
class ModuleMessage:
    message_id: str
    source_module_id: str
    target_module_id: str
    message_type: str
    payload_json: str
    required_scope: PermissionScope
    created_at: datetime
    schema_version: int = 1

    @classmethod
    def create(
        cls,
        source_module_id: str,
        target_module_id: str,
        message_type: str,
        payload_json: str,
        required_scope: PermissionScope = PermissionScope.NONE,
    ) -> ModuleMessage:
        return cls(
            message_id=uuid4().hex,
            source_module_id=source_module_id,
            target_module_id=target_module_id,
            message_type=message_type,
            payload_json=payload_json,
            required_scope=required_scope,
            created_at=datetime.now(timezone.utc),
        )

    def __post_init__(self) -> None:
        for field_name in (
            "message_id",
            "source_module_id",
            "target_module_id",
            "message_type",
        ):
            field_value = getattr(self, field_name)
            if not isinstance(field_value, str):
                raise TypeError(f"{field_name} must be a string")
            if not field_value.strip():
                raise ValueError(f"{field_name} must not be empty")
        if not isinstance(self.payload_json, str):
            raise TypeError("payload_json must be a string")
        if type(self.schema_version) is not int or self.schema_version != 1:
            raise ValueError(f"unsupported schema version: {self.schema_version}")
        if not isinstance(self.created_at, datetime) or self.created_at.utcoffset() is None:
            raise ValueError("created_at must be a timezone-aware datetime")
        if not isinstance(self.required_scope, PermissionScope):
            raise TypeError("required_scope must be a PermissionScope")
        if int(self.required_scope) < 0 or int(self.required_scope) > 127:
            raise ValueError("required_scope contains unknown permission bits")

    def to_dict(self) -> dict[str, Any]:
        return {
            "MessageId": self.message_id,
            "SourceModuleId": self.source_module_id,
            "TargetModuleId": self.target_module_id,
            "MessageType": self.message_type,
            "PayloadJson": self.payload_json,
            "RequiredScope": int(self.required_scope),
            "CreatedAt": self.created_at.isoformat(),
            "SchemaVersion": self.schema_version,
        }

    @classmethod
    def from_dict(cls, value: dict[str, Any]) -> ModuleMessage:
        expected = {
            "MessageId",
            "SourceModuleId",
            "TargetModuleId",
            "MessageType",
            "PayloadJson",
            "RequiredScope",
            "CreatedAt",
            "SchemaVersion",
        }
        if set(value) != expected:
            raise ValueError("message fields do not match schema version 1")
        timestamp = value["CreatedAt"]
        if not isinstance(timestamp, str):
            raise ValueError("CreatedAt must be an ISO-8601 string")
        try:
            created_at = datetime.fromisoformat(timestamp.replace("Z", "+00:00"))
        except ValueError as exc:
            raise ValueError("CreatedAt must be a valid ISO-8601 timestamp") from exc
        raw_scope = value["RequiredScope"]
        if type(raw_scope) is not int or not 0 <= raw_scope <= 127:
            raise ValueError("RequiredScope must be a valid permission bitmask")
        try:
            scope = PermissionScope(raw_scope)
        except (TypeError, ValueError) as exc:
            raise ValueError("RequiredScope must be a valid permission bitmask") from exc
        return cls(
            message_id=value["MessageId"],
            source_module_id=value["SourceModuleId"],
            target_module_id=value["TargetModuleId"],
            message_type=value["MessageType"],
            payload_json=value["PayloadJson"],
            required_scope=scope,
            created_at=created_at,
            schema_version=value["SchemaVersion"],
        )

    def to_json(self) -> bytes:
        return json.dumps(self.to_dict(), separators=(",", ":"), ensure_ascii=False).encode("utf-8")

    @classmethod
    def from_json(cls, payload: bytes) -> ModuleMessage:
        value = json.loads(payload.decode("utf-8"))
        if not isinstance(value, dict):
            raise ValueError("message JSON must be an object")
        return cls.from_dict(value)


@dataclass(frozen=True, slots=True)
class ModuleMessageResult:
    outcome: ModuleMessageOutcome
    response: ModuleMessage | None
    reason: str | None

    def to_dict(self) -> dict[str, Any]:
        return {
            "Outcome": int(self.outcome),
            "Response": self.response.to_dict() if self.response else None,
            "Reason": self.reason,
        }

    @classmethod
    def from_dict(cls, value: dict[str, Any]) -> ModuleMessageResult:
        if set(value) != {"Outcome", "Response", "Reason"}:
            raise ValueError("result fields do not match the NWOS result contract")
        response = value["Response"]
        raw_outcome = value["Outcome"]
        if type(raw_outcome) is not int:
            raise ValueError("Outcome must be a numeric NWOS result value")
        reason = value["Reason"]
        if reason is not None and not isinstance(reason, str):
            raise ValueError("Reason must be a string or null")
        return cls(
            outcome=ModuleMessageOutcome(raw_outcome),
            response=ModuleMessage.from_dict(response) if response is not None else None,
            reason=reason,
        )


def encode_frame(payload: bytes) -> bytes:
    if len(payload) > MAX_MESSAGE_BYTES:
        raise ValueError(f"message exceeds {MAX_MESSAGE_BYTES} byte limit")
    return _FRAME_HEADER.pack(len(payload)) + payload


def decode_frame(frame: bytes) -> bytes:
    if len(frame) < _FRAME_HEADER.size:
        raise ValueError("frame is missing its four-byte length prefix")
    (length,) = _FRAME_HEADER.unpack_from(frame)
    if length < 0 or length > MAX_MESSAGE_BYTES:
        raise ValueError(f"invalid IPC message length: {length}")
    if len(frame) != _FRAME_HEADER.size + length:
        raise ValueError("frame length does not match its payload")
    return frame[_FRAME_HEADER.size :]
