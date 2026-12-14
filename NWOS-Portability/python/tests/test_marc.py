import asyncio
import json
import os
import secrets
import shlex
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from nwos_portable import (
    CardinalIpcClient,
    MarcModule,
    ModuleMessage,
    ModuleMessageOutcome,
    ModuleRegistry,
    PermissionScope,
    TaskRouter,
    create_host,
)
from nwos_portable.marc import ManagedApplication


class FakeChatClient:
    async def complete(self, system_prompt: str, messages: list[dict[str, str]]) -> str:
        self.system_prompt = system_prompt
        self.messages = messages
        return "Hallo vom Marc."


class PortableMarcTests(unittest.IsolatedAsyncioTestCase):
    async def test_application_launch_waits_for_same_origin_user_confirmation(self) -> None:
        secret = secrets.token_bytes(32)
        with tempfile.TemporaryDirectory() as directory:
            marker = Path(directory) / "launched.txt"
            script = (
                "from pathlib import Path; "
                "import time; "
                f"Path({str(marker)!r}).write_text('launched', encoding='utf-8'); "
                "time.sleep(30)"
            )
            arguments = (
                subprocess.list2cmdline(["-c", script])
                if os.name == "nt"
                else shlex.join(["-c", script])
            )
            server = create_host(auth_secret=secret, state_directory=directory)
            await server.start(port=0)
            await server.web_ui.start(port=0)
            process = None
            try:
                pending = await self._send(
                    server,
                    secret,
                    "marc.launchApp",
                    {"executablePath": sys.executable, "arguments": arguments},
                )
                self.assertEqual(
                    ModuleMessageOutcome.PENDING_USER_CONFIRMATION,
                    pending.outcome,
                )
                self.assertFalse(marker.exists())
                confirmation_id = pending.reason.rsplit(" ", 1)[-1]

                ui_host, ui_port = server.web_ui.address
                origin = f"http://{ui_host}:{ui_port}"
                status, pending_entries = await self._web_request(
                    server.web_ui,
                    "GET",
                    "/api/confirmations",
                )
                self.assertEqual(200, status)
                self.assertEqual(confirmation_id, pending_entries[0]["confirmationId"])
                self.assertEqual(sys.executable, pending_entries[0]["executablePath"])

                status, _ = await self._web_request(
                    server.web_ui,
                    "POST",
                    "/api/confirmations/resolve",
                    {"confirmationId": confirmation_id, "approved": True},
                    origin="http://attacker.example",
                )
                self.assertEqual(403, status)
                self.assertFalse(marker.exists())

                status, resolution = await self._web_request(
                    server.web_ui,
                    "POST",
                    "/api/confirmations/resolve",
                    {"confirmationId": confirmation_id, "approved": True},
                    origin=origin,
                )
                self.assertEqual(200, status)
                self.assertEqual(0, resolution["outcome"])
                for _ in range(100):
                    if marker.exists():
                        break
                    await asyncio.sleep(0.05)
                self.assertEqual("launched", marker.read_text(encoding="utf-8"))
                marc_handler = server._router._registry.get_handler("nwos.marc")
                process = next(iter(marc_handler.__self__._launched_processes.values())).process

                status, applications = await self._web_request(
                    server.web_ui,
                    "GET",
                    "/api/marc/applications",
                )
                self.assertEqual(200, status)
                self.assertEqual(str(process.pid), applications[0]["processId"])
                self.assertEqual(sys.executable, applications[0]["executablePath"])

                status, close_request = await self._web_request(
                    server.web_ui,
                    "POST",
                    "/api/marc/close",
                    {"processId": process.pid},
                    origin=origin,
                )
                self.assertEqual(200, status)
                self.assertEqual(
                    ModuleMessageOutcome.PENDING_USER_CONFIRMATION,
                    close_request["outcome"],
                )
                close_confirmation_id = close_request["reason"].rsplit(" ", 1)[-1]
                status, close_resolution = await self._web_request(
                    server.web_ui,
                    "POST",
                    "/api/confirmations/resolve",
                    {"confirmationId": close_confirmation_id, "approved": True},
                    origin=origin,
                )
                self.assertEqual(200, status)
                self.assertEqual(0, close_resolution["outcome"])
                self.assertIsNotNone(process.poll())
            finally:
                if process is not None and process.poll() is None:
                    process.terminate()
                    try:
                        await asyncio.to_thread(process.wait, timeout=3)
                    except subprocess.TimeoutExpired:
                        process.kill()
                        await asyncio.to_thread(process.wait, timeout=3)
                await server.web_ui.close()
                await server.close()

    async def test_file_actions_follow_cardinal_contract_over_ipc(self) -> None:
        secret = secrets.token_bytes(32)
        chat_client = FakeChatClient()
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            source = root / "report.txt"
            source.write_text("source", encoding="utf-8")
            documents = root / "Dokumente"
            documents.mkdir()
            existing = documents / "renamed.txt"
            existing.write_text("keep", encoding="utf-8")
            unknown = root / "readme.unknown"
            unknown.write_text("stay", encoding="utf-8")

            with patch.dict(os.environ, {"OPENAI_API_KEY": "test-key"}, clear=False):
                server = create_host(
                    auth_secret=secret,
                    state_directory=directory,
                    chat_client=chat_client,
                )
                await server.start(port=0)
                try:
                    folder = root / "new-folder"
                    created = await self._send(
                        server, secret, "marc.createFolder", {"path": str(folder)}
                    )
                    self.assertEqual(ModuleMessageOutcome.DELIVERED, created.outcome)
                    self.assertTrue(folder.is_dir())
                    self.assertEqual(
                        {"created": str(folder)},
                        json.loads(created.response.payload_json),
                    )

                    renamed = await self._send(
                        server,
                        secret,
                        "marc.renameFile",
                        {"filePath": str(source), "newFileName": "renamed.txt"},
                    )
                    renamed_path = root / "renamed.txt"
                    self.assertEqual(ModuleMessageOutcome.DELIVERED, renamed.outcome)
                    self.assertTrue(renamed_path.is_file())
                    self.assertEqual(
                        {"newPath": str(renamed_path)},
                        json.loads(renamed.response.payload_json),
                    )

                    organized = await self._send(
                        server,
                        secret,
                        "marc.organizeFolder",
                        {"folderPath": str(root)},
                    )
                    result = json.loads(organized.response.payload_json)
                    self.assertEqual(ModuleMessageOutcome.DELIVERED, organized.outcome)
                    self.assertEqual(1, result["filesMoved"])
                    self.assertEqual([], result["errors"])
                    self.assertEqual("keep", existing.read_text(encoding="utf-8"))
                    self.assertEqual(
                        ["source"],
                        [
                            item.read_text(encoding="utf-8")
                            for item in documents.glob("renamed_*.txt")
                        ],
                    )
                    self.assertTrue(unknown.exists())

                    chat = await self._send(
                        server,
                        secret,
                        "marc.chat",
                        {"messages": [{"role": "user", "content": "Hallo Marc"}]},
                    )
                    self.assertEqual(ModuleMessageOutcome.DELIVERED, chat.outcome)
                    self.assertEqual(
                        {"reply": "Hallo vom Marc."},
                        json.loads(chat.response.payload_json),
                    )
                    self.assertIn("keine Datei-", chat_client.system_prompt)
                finally:
                    await server.close()

    async def test_rename_rejects_existing_destination_and_path_components(self) -> None:
        module = MarcModule()
        with tempfile.TemporaryDirectory() as directory:
            source = Path(directory) / "source.txt"
            source.write_text("source", encoding="utf-8")
            (Path(directory) / "target.txt").write_text("target", encoding="utf-8")

            with self.assertRaises(FileExistsError):
                await module.handle_message(
                    self._message(
                        "marc.renameFile",
                        {"filePath": str(source), "newFileName": "target.txt"},
                    )
                )
            with self.assertRaises(ValueError):
                await module.handle_message(
                    self._message(
                        "marc.renameFile",
                        {"filePath": str(source), "newFileName": "..\\outside.txt"},
                    )
                )
            self.assertEqual("source", source.read_text(encoding="utf-8"))

    async def test_cardinal_enforces_file_and_process_scopes(self) -> None:
        registry = ModuleRegistry()
        registry.register("nwos.marc", MarcModule().handle_message)
        registry.grant_external_scope(
            "NWOS.ExternalCaller",
            PermissionScope.FILE_SYSTEM_READ,
        )
        router = TaskRouter(registry)

        file_result = await router.route(
            ModuleMessage.create(
                "NWOS.ExternalCaller",
                "nwos.marc",
                "marc.createFolder",
                '{"path":"unused"}',
            )
        )
        process_result = await router.route(
            ModuleMessage.create(
                "NWOS.ExternalCaller",
                "nwos.marc",
                "marc.launchApp",
                '{"executablePath":"unused"}',
            )
        )
        registry.grant_external_scope(
            "NWOS.ExternalCaller",
            PermissionScope.FILE_SYSTEM_READ | PermissionScope.PROCESS_CONTROL,
        )
        confirmation_result = await router.route(
            ModuleMessage.create(
                "NWOS.ExternalCaller",
                "nwos.marc",
                "marc.launchApp",
                json.dumps({"executablePath": sys.executable}),
            )
        )

        self.assertEqual(ModuleMessageOutcome.DENIED, file_result.outcome)
        self.assertIn("FILE_SYSTEM_WRITE", file_result.reason)
        self.assertEqual(ModuleMessageOutcome.DENIED, process_result.outcome)
        self.assertIn("PROCESS_CONTROL", process_result.reason)
        registry.grant_external_scope(
            "NWOS.ExternalCaller",
            PermissionScope.FILE_SYSTEM_READ | PermissionScope.PROCESS_CONTROL,
        )
        self.assertEqual(
            ModuleMessageOutcome.PENDING_USER_CONFIRMATION,
            confirmation_result.outcome,
        )

    async def test_launch_can_be_denied_and_close_is_limited_to_owned_processes(self) -> None:
        class FakeProcess:
            returncode = None

            def poll(self):
                return self.returncode

            def send_signal(self, _signal):
                self.returncode = 0

            def wait(self, timeout=None):
                self.returncode = 0
                return 0

            def kill(self):
                self.returncode = -9

        registry = ModuleRegistry()
        marc = MarcModule()
        fake_process = FakeProcess()
        marc._launched_processes[24680] = ManagedApplication(fake_process, "fake-app")
        registry.register("nwos.marc", marc.handle_message)
        registry.grant_external_scope(
            "NWOS.ExternalCaller",
            PermissionScope.PROCESS_CONTROL,
        )
        router = TaskRouter(registry)
        pending = await router.route(
            ModuleMessage.create(
                "NWOS.ExternalCaller",
                "nwos.marc",
                "marc.launchApp",
                json.dumps({"executablePath": sys.executable}),
            )
        )
        self.assertEqual(ModuleMessageOutcome.PENDING_USER_CONFIRMATION, pending.outcome)
        confirmation_id = pending.reason.rsplit(" ", 1)[-1]

        rejected = await router.resolve_confirmation(confirmation_id, False)
        close = await router.route(
            ModuleMessage.create(
                "NWOS.ExternalCaller",
                "nwos.marc",
                "marc.closeApp",
                '{"processId":24680}',
            )
        )

        self.assertEqual(ModuleMessageOutcome.DENIED, rejected.outcome)
        self.assertIn("abgelehnt", rejected.reason)
        self.assertEqual(ModuleMessageOutcome.PENDING_USER_CONFIRMATION, close.outcome)
        confirmation_id = close.reason.rsplit(" ", 1)[-1]
        self.assertEqual("marc.closeApp", router.list_pending_confirmations()[0]["action"])
        with patch.object(MarcModule, "_request_windows_close") as request_close:
            result = await router.resolve_confirmation(confirmation_id, True)
        if os.name == "nt":
            request_close.assert_called_once_with(24680)
        self.assertEqual(ModuleMessageOutcome.DELIVERED, result.outcome)
        self.assertEqual({"closed": True}, json.loads(result.response.payload_json))
        self.assertNotIn(24680, marc._launched_processes)
        self.assertEqual([], router.list_pending_confirmations())

    @staticmethod
    async def _send(server, secret: bytes, message_type: str, payload: dict[str, str]):
        host, port = server.address
        client = CardinalIpcClient(host, port, secret, connect_timeout=1, request_timeout=1)
        return await client.send(
            ModuleMessage.create(
                "untrusted.caller",
                "nwos.marc",
                message_type,
                json.dumps(payload),
            )
        )

    @staticmethod
    async def _web_request(
        web_ui,
        method: str,
        path: str,
        payload: dict[str, object] | None = None,
        origin: str | None = None,
    ):
        host, port = web_ui.address
        body = json.dumps(payload or {}).encode("utf-8") if method == "POST" else b""
        origin_header = f"Origin: {origin}\r\n" if origin is not None else ""
        content_headers = (
            f"Content-Type: application/json\r\nContent-Length: {len(body)}\r\n"
            if method == "POST"
            else ""
        )
        request = (
            f"{method} {path} HTTP/1.1\r\nHost: {host}:{port}\r\n"
            f"{origin_header}{content_headers}Connection: close\r\n\r\n"
        ).encode("ascii") + body
        reader, writer = await asyncio.open_connection(host, port)
        writer.write(request)
        await writer.drain()
        response = await asyncio.wait_for(reader.read(), timeout=10)
        writer.close()
        await writer.wait_closed()
        header, response_body = response.split(b"\r\n\r\n", 1)
        status = int(header.decode("latin-1").split(" ", 2)[1])
        return status, json.loads(response_body)

    @staticmethod
    def _message(message_type: str, payload: dict[str, str]) -> ModuleMessage:
        return ModuleMessage.create(
            "nwos.cardinal",
            "nwos.marc",
            message_type,
            json.dumps(payload),
        )


if __name__ == "__main__":
    unittest.main()
