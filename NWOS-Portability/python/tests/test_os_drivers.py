import json
import tempfile
import unittest
from pathlib import Path
from unittest import mock

from nwos_portable.os_drivers import (
    build_status,
    candidate_modules,
    format_status,
    main,
    package_hint,
    read_driver_status,
    write_status,
)


class DriverMappingTests(unittest.TestCase):
    def test_candidates_cover_graphics_network_and_storage(self) -> None:
        self.assertEqual(["i915", "xe"], candidate_modules("pci", "0x030000", "0x8086")[:2])
        self.assertIn("amdgpu", candidate_modules("pci", "0x030000", "0x1002"))
        self.assertIn("nouveau", candidate_modules("pci", "0x030000", "0x10de"))
        self.assertIn("iwlwifi", candidate_modules("pci", "0x028000", "0x8086"))
        self.assertIn("r8169", candidate_modules("pci", "0x020000", "0x10ec"))
        self.assertIn("nvme", candidate_modules("pci", "0x010802", "0x144d"))
        self.assertEqual([], candidate_modules("pci", "0x060000", "0x8086"))

    def test_package_hints_for_missing_firmware(self) -> None:
        self.assertIn("firmware-iwlwifi", package_hint("pci", "0x028000", "0x8086"))
        self.assertIn("firmware-realtek", package_hint("pci", "0x028000", "0x10ec"))
        self.assertIn("nvidia-driver", package_hint("pci", "0x030000", "0x10de"))


class DriverSetupTests(unittest.TestCase):
    def _create_pci_device(self, root: Path, address: str, vendor: str, device: str, class_code: str) -> Path:
        entry = root / "bus" / "pci" / "devices" / address
        entry.mkdir(parents=True)
        (entry / "vendor").write_text(vendor + "\n", encoding="ascii")
        (entry / "device").write_text(device + "\n", encoding="ascii")
        (entry / "class").write_text(class_code + "\n", encoding="ascii")
        return entry

    def test_apply_loads_matching_module_and_reports_missing_nvidia(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            self._create_pci_device(root, "0000.00.02.0", "0x8086", "0x1234", "0x030000")
            self._create_pci_device(root, "0000.01.00.0", "0x10de", "0x5678", "0x030000")
            calls: list[list[str]] = []
            loaded: dict[str, str] = {}

            def runner(args, timeout):
                calls.append(list(args))
                if args == ["modprobe", "i915"]:
                    loaded["0000.00.02.0"] = "i915"
                    return 0, "", ""
                return 1, "", "modprobe: module not found"

            def fake_driver_name(entry: Path) -> str:
                return loaded.get(entry.name, "")

            with mock.patch("nwos_portable.os_drivers._driver_name", side_effect=fake_driver_name):
                payload = build_status(runner=runner, sysfs_root=root, apply=True)
            self.assertTrue(payload["available"])
            self.assertEqual(2, payload["summary"]["total"])
            self.assertEqual(1, payload["summary"]["bound"])
            self.assertEqual(1, payload["summary"]["missing"])
            self.assertEqual("i915", payload["devices"][0]["driver"])
            self.assertEqual("ok", payload["devices"][0]["status"])
            self.assertEqual("i915", payload["attemptedModules"][0]["module"])
            self.assertEqual("missing", payload["missing"][0]["status"])
            self.assertIn("nvidia-driver", payload["missing"][0]["packageHint"])
            self.assertEqual([["modprobe", "i915"], ["modprobe", "nouveau"]], calls)
            self.assertEqual(2, len(payload["attemptedModules"]))

    def test_status_roundtrip_and_cli_json_output(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            self._create_pci_device(root, "0000.00.1f.2", "0x8086", "0x2829", "0x010601")
            status_path = root / "run" / "nwos" / "drivers.json"
            output: list[str] = []
            exit_code = main(
                ["--json", "--write-status"],
                out=output.append,
                runner=lambda args, timeout: (127, "", "modprobe nicht gefunden"),
                sysfs_root=root,
                status_path=status_path,
            )
            self.assertEqual(0, exit_code)
            printed = json.loads(output[0])
            self.assertEqual(1, printed["summary"]["total"])
            self.assertTrue(status_path.is_file())
            stored = read_driver_status(status_path)
            self.assertTrue(stored["available"])
            self.assertEqual(printed["summary"], stored["summary"])
            self.assertIn("NWOS Driver Setup", format_status(stored))

    def test_missing_status_file_is_unavailable(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            missing_path = Path(directory) / "missing.json"
            payload = read_driver_status(missing_path)
            self.assertFalse(payload["available"])
            self.assertEqual(0, payload["summary"]["total"])
            self.assertIn("nicht verfügbar", format_status(payload))
            blocker = Path(directory) / "blocker"
            blocker.write_text("kein Verzeichnis", encoding="utf-8")
            self.assertFalse(write_status({"available": True}, blocker / "x.json"))

    def test_stored_payload_is_marked_available(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "drivers.json"
            path.write_text(json.dumps({"summary": {"total": 1, "bound": 1, "missing": 0}}), encoding="utf-8")
            payload = read_driver_status(path)
            self.assertTrue(payload["available"])
            self.assertEqual(1, payload["summary"]["bound"])


if __name__ == "__main__":
    unittest.main()
