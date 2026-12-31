import json
import logging
import secrets
import tempfile
import unittest
from pathlib import Path

from nwos_portable import (
    CardinalIpcClient,
    ModuleMessage,
    ModuleMessageOutcome,
    PermissionScope,
    create_host,
)
from nwos_portable.os_core import (
    MODULE_ID,
    OsCoreModule,
    build_application_command,
    parse_nmcli_networks,
)


class NmcliParsingTests(unittest.TestCase):
    def test_parses_escaped_colons_open_networks_and_dedupes(self) -> None:
        output = "Mein\\:WLAN:WPA2\nOpenNet:\nOther:WPA1 WPA2\nMein\\:WLAN:WPA2\n\n"
        self.assertEqual(
            [
                ("Mein:WLAN", "WPA2"),
                ("OpenNet", ""),
                ("Other", "WPA1 WPA2"),
            ],
            parse_nmcli_networks(output),
        )


class OsCoreModuleTests(unittest.IsolatedAsyncioTestCase):
    async def test_status_reports_cardinal_core_and_network(self) -> None:
        calls: list[list[str]] = []

        def runner(args, timeout):
            calls.append(list(args))
            if "STATE" in args:
                return 0, "connected\n", ""
            if "connection" in args and "show" in args:
                return 0, "WLAN Zuhause\nlo\n", ""
            raise AssertionError(f"unexpected command: {args}")

        module = OsCoreModule(runner=runner)
        response = await module.handle_message(
            ModuleMessage.create(
                "nwos.oslauncher",
                MODULE_ID,
                "os.getStatus",
                "{}",
                PermissionScope.NONE,
            )
        )
        self.assertEqual("os.getStatus.result", response.message_type)
        self.assertEqual("nwos.oslauncher", response.target_module_id)
        payload = json.loads(response.payload_json)
        self.assertEqual("NWOS Cardinal", payload["core"])
        self.assertEqual("nwos.os", payload["moduleId"])
        self.assertEqual("VPT4 1.4.1.1", payload["version"])
        self.assertTrue(payload["network"]["connected"])
        self.assertEqual("WLAN Zuhause", payload["network"]["connection"])
        self.assertEqual(2, len(calls))

    async def test_wifi_scan_uses_terse_nmcli_output(self) -> None:
        def runner(args, timeout):
            self.assertIn("SSID,SECURITY", args)
            return 0, "Home\\:Net:WPA2\nOpen:\n", ""

        module = OsCoreModule(runner=runner)
        response = await module.handle_message(
            ModuleMessage.create("nwos.oslauncher", MODULE_ID, "os.wifiScan", "{}")
        )
        payload = json.loads(response.payload_json)
        self.assertEqual(
            [
                {"ssid": "Home:Net", "security": "WPA2"},
                {"ssid": "Open", "security": ""},
            ],
            payload["networks"],
        )

    async def test_wifi_connect_passes_password_and_reports_detail(self) -> None:
        captured: list[list[str]] = []

        def runner(args, timeout):
            captured.append(list(args))
            return 10, "", "Error: Connection activation failed: (7) Secrets were required.\n"

        module = OsCoreModule(runner=runner)
        response = await module.handle_message(
            ModuleMessage.create(
                "nwos.oslauncher",
                MODULE_ID,
                "os.wifiConnect",
                json.dumps({"ssid": "Home Net", "password": "geheim"}),
            )
        )
        payload = json.loads(response.payload_json)
        self.assertFalse(payload["connected"])
        self.assertEqual("Home Net", payload["ssid"])
        self.assertIn("Secrets were required", payload["detail"])
        self.assertEqual(1, len(captured))
        self.assertIn("Home Net", captured[0])
        self.assertEqual("password", captured[0][-2])
        self.assertEqual("geheim", captured[0][-1])

    async def test_launch_uses_spawner_and_validates_requests(self) -> None:
        spawned: list[list[str]] = []

        def spawner(args):
            spawned.append(list(args))
            return 4321

        module = OsCoreModule(spawner=spawner)
        response = await module.handle_message(
            ModuleMessage.create(
                "nwos.oslauncher",
                MODULE_ID,
                "os.launch",
                json.dumps({"application": "minecraft"}),
            )
        )
        payload = json.loads(response.payload_json)
        self.assertEqual(4321, payload["pid"])
        self.assertEqual("minecraft", payload["application"])
        self.assertTrue(spawned[0][0].endswith("nwos-prism"))

        with self.assertRaises(ValueError):
            await module.handle_message(
                ModuleMessage.create(
                    "nwos.oslauncher",
                    MODULE_ID,
                    "os.launch",
                    json.dumps({"application": "unbekannt"}),
                )
            )
        with self.assertRaises(FileNotFoundError):
            build_application_command("windows-exe", str(Path(tempfile.gettempdir()) / "missing.exe"))

    async def test_power_shutdown_calls_runner_and_rejects_invalid_action(self) -> None:
        captured: list[list[str]] = []

        def runner(args, timeout):
            captured.append(list(args))
            return 0, "", ""

        module = OsCoreModule(runner=runner)
        response = await module.handle_message(
            ModuleMessage.create(
                "nwos.oslauncher",
                MODULE_ID,
                "os.power",
                json.dumps({"action": "shutdown"}),
            )
        )
        payload = json.loads(response.payload_json)
        self.assertTrue(payload["accepted"])
        self.assertEqual("shutdown", payload["action"])
        self.assertTrue(
            captured[0][-1] == "poweroff" or captured[0][-2:] == ["systemctl", "poweroff"],
            captured[0],
        )

        with self.assertRaises(ValueError):
            await module.handle_message(
                ModuleMessage.create(
                    "nwos.oslauncher",
                    MODULE_ID,
                    "os.power",
                    json.dumps({"action": "format-disk"}),
                )
            )

    async def test_drivers_status_reads_saved_status_file(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            status_path = Path(directory) / "drivers.json"
            status_path.write_text(
                json.dumps(
                    {
                        "kernel": "6.1.0-test",
                        "summary": {"total": 3, "bound": 3, "missing": 0},
                        "devices": [],
                        "missing": [],
                    }
                ),
                encoding="utf-8",
            )
            module = OsCoreModule(driver_status_path=status_path)
            response = await module.handle_message(
                ModuleMessage.create(
                    "nwos.oslauncher",
                    MODULE_ID,
                    "os.driversStatus",
                    "{}",
                )
            )
            payload = json.loads(response.payload_json)
            self.assertTrue(payload["available"])
            self.assertEqual(3, payload["summary"]["bound"])
            self.assertEqual("6.1.0-test", payload["kernel"])

    async def test_host_exposes_os_core_over_authenticated_ipc(self) -> None:
        logger = logging.getLogger(f"{__name__}.silent")
        logger.addHandler(logging.NullHandler())
        logger.propagate = False
        secret = secrets.token_bytes(32)
        with tempfile.TemporaryDirectory() as directory:
            server = create_host(
                auth_secret=secret,
                logger=logger,
                state_directory=Path(directory),
            )
            await server.start(port=0)
            try:
                host, port = server.address
                client = CardinalIpcClient(
                    host,
                    port,
                    secret,
                    connect_timeout=1,
                    request_timeout=10,
                )
                result = await client.send(
                    ModuleMessage.create(
                        "nwos.oslauncher",
                        "nwos.os",
                        "os.getStatus",
                        "{}",
                    )
                )
                self.assertEqual(ModuleMessageOutcome.DELIVERED, result.outcome)
                payload = json.loads(result.response.payload_json)
                self.assertEqual("NWOS Cardinal", payload["core"])
                self.assertIn("launch", payload["capabilities"])
            finally:
                await server.close()


if __name__ == "__main__":
    unittest.main()
