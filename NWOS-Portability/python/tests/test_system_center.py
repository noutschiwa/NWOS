import json
import os
from pathlib import Path
import tempfile
import unittest

from nwos_portable import (
    CardinalIpcClient,
    ModuleMessage,
    ModuleMessageOutcome,
    ModuleMessageResult,
    PermissionScope,
    SystemCenterModule,
    create_host,
)
from nwos_portable.system_center import ProcessInfo


class FakeProcessLister:
    def __init__(self, processes: list[ProcessInfo]) -> None:
        self.processes = processes

    def list_processes(self) -> list[ProcessInfo]:
        return list(self.processes)


class FakeAutostartManager:
    def __init__(self) -> None:
        self.entries = [{"name": "NWOS", "commandLine": "nwos.exe", "isEnabled": True}]
        self.changes: list[tuple[str, bool]] = []

    async def list_entries(self) -> list[dict[str, object]]:
        return self.entries

    async def set_enabled(self, name: str, enabled: bool) -> None:
        self.changes.append((name, enabled))


class PortableSystemCenterTests(unittest.IsolatedAsyncioTestCase):
    async def test_process_listing_uses_real_process_api(self) -> None:
        module = SystemCenterModule()
        response = await module.handle_message(
            self._message("systemcenter.listProcesses", {})
        )
        processes = json.loads(response.payload_json)

        self.assertTrue(processes)
        self.assertTrue(any(item["processId"] == os.getpid() for item in processes))
        self.assertTrue(all(item["workingSetBytes"] >= 0 for item in processes))

    async def test_clean_temp_only_removes_old_top_level_files(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            old_file = root / "old.tmp"
            old_file.write_bytes(b"old")
            os.utime(old_file, (1, 1))
            new_file = root / "new.tmp"
            new_file.write_bytes(b"new")
            nested = root / "nested"
            nested.mkdir()
            nested_file = nested / "old.tmp"
            nested_file.write_bytes(b"nested")
            os.utime(nested_file, (1, 1))
            module = SystemCenterModule(temp_directory=root)

            response = await module.handle_message(
                self._message("systemcenter.cleanTemp", {"minAgeHours": 24})
            )
            result = json.loads(response.payload_json)

            self.assertEqual(
                {"filesDeleted": 1, "bytesFreed": 3, "skippedFiles": []},
                result,
            )
            self.assertFalse(old_file.exists())
            self.assertTrue(new_file.exists())
            self.assertTrue(nested_file.exists())

    async def test_clean_temp_rejects_negative_age(self) -> None:
        module = SystemCenterModule()
        with self.assertRaises(ValueError):
            await module.handle_message(
                self._message("systemcenter.cleanTemp", {"minAgeHours": -1})
            )

    async def test_protected_process_is_never_delegated_to_marc(self) -> None:
        calls = []

        async def send(message):
            calls.append(message)
            return ModuleMessageResult(ModuleMessageOutcome.DELIVERED, None, None)

        module = SystemCenterModule(
            messenger=send,
            process_lister=FakeProcessLister(
                [ProcessInfo(42, "explorer.exe", 1024, True)]
            ),
        )
        response = await module.handle_message(
            self._message("systemcenter.closeProcess", {"processId": 42})
        )

        self.assertEqual([], calls)
        self.assertFalse(json.loads(response.payload_json)["closed"])

    async def test_unprotected_process_close_is_delegated_to_marc(self) -> None:
        calls = []

        async def send(message):
            calls.append(message)
            return ModuleMessageResult(
                ModuleMessageOutcome.PENDING_USER_CONFIRMATION,
                None,
                "confirmation required",
            )

        module = SystemCenterModule(
            messenger=send,
            process_lister=FakeProcessLister(
                [ProcessInfo(42, "example.exe", 1024, False)]
            ),
        )
        response = await module.handle_message(
            self._message("systemcenter.closeProcess", {"processId": 42})
        )

        self.assertEqual(1, len(calls))
        self.assertEqual("marc.closeApp", calls[0].message_type)
        self.assertEqual(PermissionScope.PROCESS_CONTROL, calls[0].required_scope)
        self.assertEqual("PENDING_USER_CONFIRMATION", json.loads(response.payload_json)["outcome"])

    async def test_autostart_manager_is_reversible_through_module_contract(self) -> None:
        manager = FakeAutostartManager()
        module = SystemCenterModule(autostart_manager=manager)
        await module.handle_message(
            self._message(
                "systemcenter.setAutostartEnabled",
                {"name": "NWOS", "isEnabled": False},
            )
        )
        response = await module.handle_message(
            self._message("systemcenter.listAutostart", {})
        )

        self.assertEqual([("NWOS", False)], manager.changes)
        self.assertEqual(manager.entries, json.loads(response.payload_json))

    async def test_host_exposes_read_only_system_center_messages_over_ipc(self) -> None:
        secret = b"s" * 32
        server = create_host(auth_secret=secret)
        await server.start(port=0)
        try:
            host, port = server.address
            client = CardinalIpcClient(host, port, secret, connect_timeout=1, request_timeout=5)
            status = await client.send(
                ModuleMessage.create(
                    "untrusted.caller",
                    "nwos.systemcenter",
                    "systemcenter.getStatus",
                    "{}",
                    PermissionScope.NONE,
                )
            )
            autostart_change = await client.send(
                ModuleMessage.create(
                    "untrusted.caller",
                    "nwos.systemcenter",
                    "systemcenter.setAutostartEnabled",
                    '{"name":"NWOS","isEnabled":false}',
                    PermissionScope.NONE,
                )
            )
            close_request = await client.send(
                ModuleMessage.create(
                    "untrusted.caller",
                    "nwos.systemcenter",
                    "systemcenter.closeProcess",
                    json.dumps({"processId": os.getpid()}),
                    PermissionScope.NONE,
                )
            )

            self.assertEqual(ModuleMessageOutcome.DELIVERED, status.outcome)
            status_data = json.loads(status.response.payload_json)
            self.assertGreater(status_data["activeProcessCount"], 0)
            if status_data["cpuUsagePercent"] is not None:
                self.assertGreaterEqual(status_data["cpuUsagePercent"], 0)
                self.assertLessEqual(status_data["cpuUsagePercent"], 100)
            self.assertTrue(status_data["disks"])
            self.assertEqual(ModuleMessageOutcome.DENIED, autostart_change.outcome)
            self.assertIn("SYSTEM_CHANGE", autostart_change.reason)
            self.assertEqual(ModuleMessageOutcome.DELIVERED, close_request.outcome)
            close_result = json.loads(close_request.response.payload_json)
            self.assertFalse(close_result["closed"])
            self.assertIn("NWOS selbst gestartet", close_result["reason"])
        finally:
            await server.close()

    @staticmethod
    def _message(message_type: str, payload: dict[str, object]) -> ModuleMessage:
        return ModuleMessage.create(
            "nwos.cardinal",
            "nwos.systemcenter",
            message_type,
            json.dumps(payload),
        )


if __name__ == "__main__":
    unittest.main()
