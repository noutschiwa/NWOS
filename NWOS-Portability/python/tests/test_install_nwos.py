import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import Mock, patch

import install_nwos


class PortableInstallerTests(unittest.TestCase):
    def test_installs_python_core_and_writes_standalone_launcher(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            install_dir = Path(directory) / "NWOS-Portable"

            installed = install_nwos.install(install_dir)

            self.assertEqual(install_dir.resolve(), installed)
            self.assertTrue((installed / "nwos_portable" / "__main__.py").is_file())
            self.assertTrue((installed / install_nwos.INSTALL_MARKER).is_file())
            self.assertFalse(list(installed.rglob("*.dll")))
            self.assertFalse(list(installed.rglob("*.exe")))
            launcher = (installed / "Start-NWOS.bat").read_text(encoding="ascii")
            self.assertIn("python -m nwos_portable.desktop", launcher)
            self.assertNotIn("dotnet", launcher.lower())

    def test_interactive_launch_starts_nwos_desktop_without_opening_a_browser(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            install_dir = Path(directory) / "NWOS-Portable"
            with patch.object(install_nwos.subprocess, "Popen") as start:
                install_nwos.install(install_dir, launch=True)
            self.assertIn("nwos_portable.desktop", start.call_args.args[0])
            self.assertEqual(
                str(install_dir.resolve()),
                start.call_args.kwargs["env"]["NWOS_PORTABLE_INSTALL_DIR"],
            )

            if install_nwos.os.name == "nt":
                hidden_launcher = (install_dir / "Start-NWOS-Hidden.vbs").read_text(
                    encoding="utf-16"
                )
                self.assertIn('("NWOS_OPEN_WEB_UI") = "0"', hidden_launcher)

    def test_uninstaller_only_removes_a_marked_portable_install(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            install_dir = Path(directory) / "NWOS-Portable"
            install_nwos.install(install_dir)
            user_data = Path(directory) / "user-data"
            user_data.write_text("keep", encoding="utf-8")

            install_nwos.uninstall(install_dir)

            self.assertFalse(install_dir.exists())
            self.assertEqual("keep", user_data.read_text(encoding="utf-8"))

    def test_uninstaller_refuses_unmarked_directory(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            install_dir = Path(directory)
            protected_file = install_dir / "important.txt"
            protected_file.write_text("keep", encoding="utf-8")

            with self.assertRaises(RuntimeError):
                install_nwos.uninstall(install_dir)

            self.assertTrue(protected_file.exists())

    def test_uninstaller_retries_transient_process_query_failure_during_shutdown(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            install_dir = Path(directory)
            pid_file = install_dir / ".nwos-portable.pid"
            pid_file.write_text("12345", encoding="ascii")
            executable = str(Path(install_nwos.sys.executable).resolve())
            connection = Mock()
            connection.getresponse.return_value.status = 200
            transient_failure = OSError(
                31,
                "A device attached to the system is not functioning.",
            )
            with (
                patch.object(
                    install_nwos,
                    "_process_executable_path",
                    side_effect=[executable, transient_failure, None],
                ),
                patch.object(install_nwos.http.client, "HTTPConnection", return_value=connection),
                patch.object(install_nwos.time, "sleep"),
            ):
                install_nwos._request_running_service_shutdown(
                    install_dir,
                    {"runtime": executable},
                )

            self.assertFalse(pid_file.exists())

    def test_install_requires_python_310_or_newer(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            with patch.object(install_nwos.sys, "version_info", (3, 9, 0)):
                with self.assertRaisesRegex(RuntimeError, "Python 3.10"):
                    install_nwos.install(Path(directory) / "install")

    def test_default_setup_routes_to_the_dotnet_free_installer(self) -> None:
        repository_root = Path(__file__).resolve().parents[3]
        setup = (repository_root / "NWOS-Setup.bat").read_text(encoding="ascii")

        self.assertIn("Setup.exe", setup)
        self.assertNotIn("powershell", setup.lower())
        self.assertNotIn("dotnet", setup.lower())

    def test_frozen_install_copies_self_contained_service_and_launches_it(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            bundle = root / "bundle"
            package = bundle / "nwos_portable"
            package.mkdir(parents=True)
            (package / "__main__.py").write_text("raise SystemExit(0)", encoding="utf-8")
            (bundle / "NWOS-Portable-Desktop.exe").write_bytes(b"desktop-executable")
            executable = root / "Setup.exe"
            executable.write_bytes(b"portable-executable")
            install_dir = root / "NWOS-Portable"

            with (
                patch.object(install_nwos.sys, "frozen", True, create=True),
                patch.object(install_nwos.sys, "_MEIPASS", str(bundle), create=True),
                patch.object(install_nwos.sys, "executable", str(executable)),
                patch.object(install_nwos.subprocess, "Popen") as start,
            ):
                install_nwos.install(install_dir, launch=True)

            installed_executable = install_dir / "NWOS-Portable.exe"
            self.assertEqual(executable.read_bytes(), installed_executable.read_bytes())
            self.assertEqual(
                (bundle / "NWOS-Portable-Desktop.exe").read_bytes(),
                (install_dir / "NWOS-Portable-Desktop.exe").read_bytes(),
            )
            self.assertIn("--run-ui", (install_dir / "Start-NWOS.bat").read_text())
            self.assertEqual(
                [str(install_dir / "NWOS-Portable-Desktop.exe"), "--run-ui"],
                start.call_args.args[0],
            )


if __name__ == "__main__":
    unittest.main()
