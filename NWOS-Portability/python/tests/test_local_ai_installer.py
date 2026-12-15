from __future__ import annotations

import hashlib
import io
from pathlib import Path
import tempfile
import unittest
from unittest.mock import Mock, patch
from urllib.request import ProxyHandler

import local_ai_installer


class LocalAiInstallerTests(unittest.TestCase):
    def test_reads_ollama_setup_hash_from_release_checksum(self) -> None:
        expected = "a" * 64
        self.assertEqual(
            expected,
            local_ai_installer._expected_hash(
                f"{expected} *OllamaSetup.exe\n{'b' * 64}  another-file.exe"
            ),
        )

    def test_rejects_missing_ollama_setup_hash(self) -> None:
        with self.assertRaisesRegex(RuntimeError, "does not contain OllamaSetup.exe"):
            local_ai_installer._expected_hash(f"{'a' * 64}  other.exe")

    def test_discovers_companion_ollama_installer_next_to_setup_exe(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            setup = Path(directory) / "Setup.exe"
            installer = Path(directory) / "OllamaSetup.exe"
            setup.touch()
            installer.touch()

            with (
                patch.object(local_ai_installer.sys, "frozen", True, create=True),
                patch.object(local_ai_installer.sys, "executable", str(setup)),
            ):
                self.assertEqual(installer, local_ai_installer._companion_installer())

    def test_verifies_installer_hash_before_authenticode(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            installer = Path(directory) / "OllamaSetup.exe"
            installer.write_bytes(b"verified-installer")
            expected = hashlib.sha256(installer.read_bytes()).hexdigest()

            with patch.object(local_ai_installer, "_verify_authenticode") as verify_signature:
                local_ai_installer._verify_installer(installer, expected)
            verify_signature.assert_called_once_with(installer)

            with (
                patch.object(local_ai_installer, "_verify_authenticode") as verify_signature,
                self.assertRaisesRegex(RuntimeError, "SHA-256 mismatch"),
            ):
                local_ai_installer._verify_installer(installer, "0" * 64)
            verify_signature.assert_not_called()

    def test_local_api_opener_disables_system_proxies(self) -> None:
        opener = Mock()
        with patch.object(local_ai_installer, "build_opener", return_value=opener) as build:
            local_ai_installer._local_urlopen("http://127.0.0.1:11434/api/version", timeout=3)

        handler = build.call_args.args[0]
        self.assertIsInstance(handler, ProxyHandler)
        self.assertEqual({}, handler.proxies)
        opener.open.assert_called_once_with(
            "http://127.0.0.1:11434/api/version",
            timeout=3,
        )

    def test_activates_local_provider_only_after_model_self_test(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            with (
                patch.object(local_ai_installer.os, "name", "nt"),
                patch.dict(local_ai_installer.os.environ, {"LOCALAPPDATA": directory}, clear=True),
                patch.object(local_ai_installer.shutil, "disk_usage", return_value=type("Usage", (), {"free": 9 * 1024**3})()),
                patch.object(local_ai_installer, "_find_ollama", return_value="ollama.exe"),
                patch.object(local_ai_installer, "_start_server_if_needed"),
                patch.object(local_ai_installer, "_model_installed", return_value=True),
                patch.object(
                    local_ai_installer,
                    "_local_urlopen",
                    return_value=io.BytesIO(
                        b'{"choices":[{"message":{"content":"ready"}}]}'
                    ),
                ),
                patch.object(local_ai_installer, "_set_user_environment") as set_environment,
            ):
                local_ai_installer.install_local_ai("llama3.2")

            set_environment.assert_called_once_with("llama3.2")

    def test_skips_ollama_download_when_already_installed(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            installer = Path(directory) / "OllamaSetup.exe"
            installer.write_bytes(b"do-not-download")
            with (
                patch.object(local_ai_installer.os, "name", "nt"),
                patch.dict(local_ai_installer.os.environ, {"LOCALAPPDATA": directory}, clear=True),
                patch.object(
                    local_ai_installer,
                    "_find_ollama",
                    return_value=str(Path(directory) / "ollama.exe"),
                ),
                patch.object(local_ai_installer, "_download") as download,
                patch.object(local_ai_installer, "_get") as fetch,
                patch.object(local_ai_installer, "_start_server_if_needed"),
                patch.object(local_ai_installer, "_model_installed", return_value=True),
                patch.object(
                    local_ai_installer,
                    "_local_urlopen",
                    return_value=io.BytesIO(
                        b'{"choices":[{"message":{"content":"ready"}}]}'
                    ),
                ),
                patch.object(local_ai_installer, "_set_user_environment"),
            ):
                local_ai_installer.install_local_ai("llama3.2", installer)

            download.assert_not_called()
            fetch.assert_not_called()


if __name__ == "__main__":
    unittest.main()
