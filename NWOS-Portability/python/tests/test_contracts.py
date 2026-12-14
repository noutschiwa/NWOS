from datetime import datetime, timezone
import unittest

from nwos_portable import (
    MAX_MESSAGE_BYTES,
    ModuleMessage,
    ModuleMessageOutcome,
    ModuleMessageResult,
    PermissionScope,
    decode_frame,
    encode_frame,
)


class ModuleMessageTests(unittest.TestCase):
    def test_message_round_trips_with_dotnet_property_names(self) -> None:
        message = ModuleMessage.create(
            "NWOS.ExternalCaller",
            "nwos.alice",
            "alice.systemCheck",
            '{"scope":"local"}',
            PermissionScope.FILE_SYSTEM_READ,
        )

        decoded = ModuleMessage.from_json(message.to_json())

        self.assertEqual(message, decoded)
        self.assertIn(b'"MessageId"', message.to_json())
        self.assertEqual(1, decoded.schema_version)

    def test_message_accepts_dotnet_utc_timestamp(self) -> None:
        fixture = {
            "MessageId": "abc123",
            "SourceModuleId": "NWOS.ExternalCaller",
            "TargetModuleId": "nwos.alice",
            "MessageType": "alice.status",
            "PayloadJson": "{}",
            "RequiredScope": 0,
            "CreatedAt": "2026-11-28T12:30:00+00:00",
            "SchemaVersion": 1,
        }

        message = ModuleMessage.from_dict(fixture)

        self.assertEqual(datetime(2026, 11, 28, 12, 30, tzinfo=timezone.utc), message.created_at)

    def test_rejects_unknown_schema_and_fields(self) -> None:
        message = ModuleMessage.create("caller", "target", "test", "{}").to_dict()
        message["SchemaVersion"] = 2
        with self.assertRaises(ValueError):
            ModuleMessage.from_dict(message)

        message["SchemaVersion"] = 1
        message["Unrecognized"] = True
        with self.assertRaises(ValueError):
            ModuleMessage.from_dict(message)

    def test_message_result_uses_dotnet_enum_numbers(self) -> None:
        result = ModuleMessageResult(ModuleMessageOutcome.DENIED, None, "not allowed")

        self.assertEqual(
            {"Outcome": 1, "Response": None, "Reason": "not allowed"},
            result.to_dict(),
        )
        self.assertEqual(result, ModuleMessageResult.from_dict(result.to_dict()))

    def test_little_endian_length_prefix_round_trips(self) -> None:
        payload = '{"MessageId":"test"}'.encode("utf-8")

        frame = encode_frame(payload)

        self.assertEqual(len(payload).to_bytes(4, "little", signed=True), frame[:4])
        self.assertEqual(payload, decode_frame(frame))

    def test_frame_rejects_mismatched_and_oversized_lengths(self) -> None:
        with self.assertRaises(ValueError):
            decode_frame(b"\x05\x00\x00\x00{}")
        with self.assertRaises(ValueError):
            encode_frame(b"x" * (MAX_MESSAGE_BYTES + 1))
        with self.assertRaises(ValueError):
            decode_frame((MAX_MESSAGE_BYTES + 1).to_bytes(4, "little", signed=True))


if __name__ == "__main__":
    unittest.main()
