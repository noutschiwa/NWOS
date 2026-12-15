from pathlib import Path
import json
import tempfile
import unittest
import zipfile
from unittest.mock import patch

import install_full_desktop
import install_nwos
import setup_exe


class FullWindowsInstallerTests(unittest.TestCase):
    def _create_payload(self, root: Path, version: str | None = "VPT3 3.5.1.2") -> Path:
        payload = root / "NWOS-Full-Desktop.zip"
        with zipfile.ZipFile(payload, "w") as archive:
            archive.writestr("Application/NWOS.Bootstrap.Windows.exe", b"cardinal")
            archive.writestr("Application/NWOS.DesktopShell.Ui.exe", b"taskbar")
            archive.writestr("Application/NWOS.DesktopShell.Ui.dll", b"runtime")
            if version is not None:
                archive.writestr("version.txt", version)
        return payload

    def test_installs_the_full_taskbar_desktop_and_launches_its_launcher(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            install_dir = root / "NWOS"
            payload = self._create_payload(root)

            with (
                patch.object(install_full_desktop.os, "name", "nt"),
                patch.object(install_full_desktop, "_stop_installed_processes"),
                patch.object(install_full_desktop, "_create_shortcuts"),
                patch.object(install_full_desktop.subprocess, "Popen") as start,
            ):
                installed = install_full_desktop.install(
                    install_dir,
                    payload=payload,
                )

            self.assertEqual(install_dir.resolve(), installed)
            self.assertTrue((installed / "Application" / "NWOS.Bootstrap.Windows.exe").is_file())
            self.assertTrue((installed / "Application" / "NWOS.DesktopShell.Ui.exe").is_file())
            self.assertEqual(
                "VPT3 3.5.1.2",
                (installed / install_full_desktop.VERSION_FILENAME).read_text(encoding="utf-8").strip(),
            )
            self.assertEqual(
                "VPT3 3.5.1.2",
                (installed / "Application" / install_full_desktop.VERSION_FILENAME).read_text(encoding="utf-8").strip(),
            )
            self.assertTrue((installed / install_full_desktop.INSTALL_MARKER).is_file())
            marker = json.loads((installed / install_full_desktop.INSTALL_MARKER).read_text(encoding="utf-8"))
            self.assertEqual("VPT3 3.5.1.2", marker["nwosVersion"])
            launcher = (installed / "Start-NWOS.bat").read_text(encoding="ascii")
            self.assertIn("Application\\NWOS.Bootstrap.Windows.exe", launcher)
            self.assertIn("Application\\NWOS.DesktopShell.Ui.exe", launcher)
            self.assertNotIn("NWOS_AI_PROVIDER", launcher)
            self.assertNotIn("NWOS-Portable-Desktop.exe", launcher)
            self.assertEqual(
                ["cmd.exe", "/c", str(installed / "Start-NWOS.bat")],
                start.call_args.args[0],
            )

    def test_refuses_to_overwrite_an_unrecognized_directory(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            install_dir = Path(directory) / "existing"
            install_dir.mkdir()
            protected_file = install_dir / "keep.txt"
            protected_file.write_text("keep", encoding="utf-8")
            payload = self._create_payload(Path(directory))
            with (
                patch.object(install_full_desktop.os, "name", "nt"),
                self.assertRaisesRegex(RuntimeError, "unrecognized directory"),
            ):
                install_full_desktop.install(install_dir, payload=payload)
            self.assertTrue(protected_file.is_file())

    def test_upgrades_existing_legacy_install_without_deleting_other_files(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            install_dir = root / "NWOS"
            (install_dir / "Cardinal").mkdir(parents=True)
            (install_dir / "Ui").mkdir()
            (install_dir / "Cardinal" / "NWOS.Bootstrap.Windows.exe").write_bytes(b"old core")
            (install_dir / "Ui" / "NWOS.DesktopShell.Ui.exe").write_bytes(b"old taskbar")
            user_file = install_dir / "my-settings.json"
            user_file.write_text('{"keep":true}', encoding="utf-8")
            payload = self._create_payload(root)

            with (
                patch.object(install_full_desktop.os, "name", "nt"),
                patch.object(install_full_desktop, "_stop_installed_processes") as stop,
                patch.object(install_full_desktop, "_create_shortcuts"),
                patch.object(install_full_desktop.subprocess, "Popen"),
            ):
                install_full_desktop.install(install_dir, payload=payload, launch=False)

            stop.assert_called_once_with(install_dir.resolve())
            self.assertTrue((install_dir / "Application" / "NWOS.DesktopShell.Ui.exe").is_file())
            self.assertTrue((install_dir / "Cardinal" / "NWOS.Bootstrap.Windows.exe").is_file())
            self.assertEqual('{"keep":true}', user_file.read_text(encoding="utf-8"))
            self.assertTrue((install_dir / install_full_desktop.INSTALL_MARKER).is_file())

    def test_uninstaller_removes_only_a_marked_install(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            install_dir = root / "NWOS"
            install_dir.mkdir()
            (install_dir / install_full_desktop.INSTALL_MARKER).write_text(
                '{"name":"NWOS Full Desktop","version":1}',
                encoding="utf-8",
            )
            with (
                patch.object(install_full_desktop.os, "name", "nt"),
                patch.object(install_full_desktop, "_stop_installed_processes"),
                patch.object(install_full_desktop, "_remove_shortcuts"),
            ):
                install_full_desktop.uninstall(install_dir)
            self.assertFalse(install_dir.exists())

    def test_uninstaller_refuses_unmarked_directory(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            install_dir = Path(directory)
            protected_file = install_dir / "keep.txt"
            protected_file.write_text("keep", encoding="utf-8")
            with self.assertRaisesRegex(RuntimeError, "unmarked"):
                install_full_desktop.uninstall(install_dir)
            self.assertTrue(protected_file.is_file())

    def test_setup_defaults_to_full_windows_desktop(self) -> None:
        with (
            patch.object(setup_exe.sys, "argv", ["Setup.exe"]),
            patch.object(install_full_desktop, "main", return_value=0) as install,
        ):
            self.assertEqual(0, setup_exe.main())
        install.assert_called_once_with()

    def test_setup_can_install_ollama_and_a_local_model(self) -> None:
        with patch.object(install_full_desktop, "install") as install:
            self.assertEqual(
                0,
                install_full_desktop.main(
                    ["--with-local-ai", "--local-ai-model", "qwen2.5-coder:7b", "--no-launch"]
                ),
            )
        self.assertTrue(install.call_args.kwargs["with_local_ai"])
        self.assertEqual("qwen2.5-coder:7b", install.call_args.kwargs["local_ai_model"])
        self.assertFalse(install.call_args.kwargs["launch"])

    def test_interactive_setup_offers_local_ai_installation(self) -> None:
        with (
            patch.object(install_full_desktop, "find_installed_ollama", return_value=None),
            patch.object(install_full_desktop.sys.stdin, "isatty", return_value=True),
            patch("builtins.input", return_value="j"),
            patch.object(install_full_desktop, "install") as install,
        ):
            self.assertEqual(0, install_full_desktop.main(["--no-launch"]))

        self.assertTrue(install.call_args.kwargs["with_local_ai"])

    def test_existing_ollama_skips_download_prompt_and_activates_instance(self) -> None:
        with (
            patch.object(
                install_full_desktop,
                "find_installed_ollama",
                return_value=r"C:\Ollama\ollama.exe",
            ),
            patch("builtins.input") as prompt,
            patch.object(install_full_desktop, "install") as install,
        ):
            self.assertEqual(0, install_full_desktop.main(["--no-launch"]))

        prompt.assert_not_called()
        self.assertTrue(install.call_args.kwargs["with_local_ai"])

    def test_without_local_ai_leaves_existing_ollama_unchanged(self) -> None:
        with (
            patch.object(
                install_full_desktop,
                "find_installed_ollama",
                return_value=r"C:\Ollama\ollama.exe",
            ),
            patch.object(install_full_desktop, "install") as install,
        ):
            self.assertEqual(
                0,
                install_full_desktop.main(["--without-local-ai", "--no-launch"]),
            )

        self.assertFalse(install.call_args.kwargs["with_local_ai"])

    def test_setup_can_skip_the_local_ai_prompt(self) -> None:
        with (
            patch.object(install_full_desktop.sys.stdin, "isatty", return_value=True),
            patch("builtins.input") as prompt,
            patch.object(install_full_desktop, "install") as install,
        ):
            self.assertEqual(
                0,
                install_full_desktop.main(["--without-local-ai", "--no-launch"]),
            )

        prompt.assert_not_called()
        self.assertFalse(install.call_args.kwargs["with_local_ai"])

    def test_installs_local_ai_only_when_explicitly_requested(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            payload = self._create_payload(root)
            install_dir = root / "NWOS"

            with (
                patch.object(install_full_desktop.os, "name", "nt"),
                patch.object(install_full_desktop, "_stop_installed_processes"),
                patch.object(install_full_desktop, "_create_shortcuts"),
                patch.object(install_full_desktop, "install_local_ai") as local_ai,
            ):
                install_full_desktop.install(
                    install_dir,
                    payload=payload,
                    launch=False,
                    with_local_ai=True,
                    local_ai_model="llama3.2",
                )

            local_ai.assert_called_once_with("llama3.2", None)
            launcher = (install_dir / "Start-NWOS.bat").read_text(encoding="ascii")
            self.assertIn('set "NWOS_AI_PROVIDER=local"', launcher)
            self.assertIn('set "NWOS_LOCAL_AI_MODEL=llama3.2"', launcher)

    def test_refuses_to_activate_an_unsafe_model_name_for_the_instance(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            payload = self._create_payload(root)
            install_dir = root / "NWOS"

            with (
                patch.object(install_full_desktop.os, "name", "nt"),
                patch.object(install_full_desktop, "_stop_installed_processes"),
                patch.object(install_full_desktop, "_create_shortcuts"),
                patch.object(install_full_desktop, "install_local_ai") as local_ai,
                self.assertRaisesRegex(RuntimeError, "cannot be stored"),
            ):
                install_full_desktop.install(
                    install_dir,
                    payload=payload,
                    launch=False,
                    with_local_ai=True,
                    local_ai_model="llama3.2&calc",
                )

            local_ai.assert_not_called()
            launcher = (install_dir / "Start-NWOS.bat").read_text(encoding="ascii")
            self.assertNotIn("NWOS_AI_PROVIDER", launcher)

    def test_setup_keeps_portable_install_available_as_explicit_option(self) -> None:
        with (
            patch.object(setup_exe.sys, "argv", ["Setup.exe", "--portable", "--launch"]),
            patch.object(install_nwos, "main", return_value=0) as install,
        ):
            self.assertEqual(0, setup_exe.main())
        install.assert_called_once_with(["--launch"])


if __name__ == "__main__":
    unittest.main()
