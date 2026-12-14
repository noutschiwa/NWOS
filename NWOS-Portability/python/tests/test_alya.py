from datetime import datetime, timezone
import json
import logging
import os
import secrets
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch
import urllib.request

from nwos_portable import (
    AlyaModule,
    CardinalIpcClient,
    ModuleMessage,
    ModuleMessageOutcome,
    OpenAiChatClient,
    create_host,
)


class FakeChatClient:
    def __init__(self, reply: str = "Hallo!") -> None:
        self.reply = reply
        self.system_prompt: str | None = None
        self.messages: list[dict[str, str]] | None = None

    async def complete(self, system_prompt: str, messages: list[dict[str, str]]) -> str:
        self.system_prompt = system_prompt
        self.messages = messages
        return self.reply


class LocalAiWarningChatClient(FakeChatClient):
    async def check_local_availability(self) -> str:
        return "Ollama ist nicht erreichbar. Starte Ollama über das Startmenü."


class PortableAlyaTests(unittest.IsolatedAsyncioTestCase):
    async def test_greeting_tone_persists_in_shared_dotnet_settings_format(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            settings_path = Path(directory) / "settings.json"
            settings_path.write_text(
                json.dumps({"nwos.other": {"kept": "yes"}}),
                encoding="utf-8",
            )
            module = AlyaModule(directory, chat_client=FakeChatClient())
            request = self._message("alya.setTone", {"tone": "fReUnDlIcH"})

            response = await module.handle_message(request)

            self.assertEqual(
                {"tone": "Freundlich"},
                json.loads(response.payload_json),
            )
            self.assertEqual(
                {
                    "nwos.other": {"kept": "yes"},
                    "nwos.alya": {"tone": "Freundlich"},
                },
                json.loads(settings_path.read_text(encoding="utf-8")),
            )

            reloaded = AlyaModule(directory, chat_client=FakeChatClient())
            greeting = await reloaded.handle_message(self._message("alya.greet", {}))
            self.assertIn("Schön, dass du wieder da bist", json.loads(greeting.payload_json)["text"])

    async def test_chat_status_reports_host_readiness(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            module = AlyaModule(directory, chat_client=FakeChatClient())
            not_started = await module.handle_message(self._message("chat.status", {}))
            self.assertEqual("not_started", json.loads(not_started.payload_json)["status"])
            await module.start()
            ready = await module.handle_message(self._message("chat.status", {}))
            status = json.loads(ready.payload_json)
            self.assertEqual("ready", status["status"])
            self.assertEqual("nwos.alya", status["moduleId"])

    async def test_chat_status_explains_local_ai_startup_problem(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            module = AlyaModule(directory, chat_client=LocalAiWarningChatClient())

            await module.start()
            status_response = await module.handle_message(self._message("chat.status", {}))

            status = json.loads(status_response.payload_json)
            self.assertEqual("ready", status["status"])
            self.assertIn("Ollama ist nicht erreichbar", status["localAiMessage"])

    async def test_status_report_uses_cardinal_to_read_recent_alice_events(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            log_path = Path(directory) / "alice-audit-log.jsonl"
            log_path.write_text(
                json.dumps(
                    {
                        "EventId": "event-1",
                        "FilePath": "C:\\Downloads\\invoice.pdf.exe",
                        "RuleId": "double-extension-executable",
                        "Explanation": "Verdächtige Datei",
                        "Severity": 1,
                        "AutoActionTaken": False,
                        "DetectedAt": datetime.now(timezone.utc).isoformat(),
                    }
                )
                + "\n",
                encoding="utf-8",
            )
            secret = secrets.token_bytes(32)
            server = create_host(
                auth_secret=secret,
                state_directory=directory,
                chat_client=FakeChatClient(),
                logger=self._logger(),
            )
            await server.start(port=0)
            try:
                report = await self._send(server, secret, "alya.statusReport")

                self.assertEqual(ModuleMessageOutcome.DELIVERED, report.outcome)
                data = json.loads(report.response.payload_json)
                self.assertTrue(data["generatedAt"])
                self.assertIn(
                    "[double-extension-executable] Verdächtige Datei",
                    data["entries"][0]["text"],
                )
            finally:
                await server.close()

    async def test_chat_is_gated_by_network_scope_and_uses_injected_client(self) -> None:
        client = FakeChatClient("Portierte Alya-Antwort")
        secret = secrets.token_bytes(32)
        with tempfile.TemporaryDirectory() as directory:
            with patch.dict(os.environ, {"OPENAI_API_KEY": "test-key"}, clear=False):
                server = create_host(
                    auth_secret=secret,
                    state_directory=directory,
                    chat_client=client,
                    logger=self._logger(),
                )
                await server.start(port=0)
                try:
                    result = await self._send(
                        server,
                        secret,
                        "alya.chat",
                        {"messages": [{"role": "user", "content": "Hallo Alya"}]},
                    )

                    self.assertEqual(ModuleMessageOutcome.DELIVERED, result.outcome)
                    self.assertEqual(
                        {"reply": "Portierte Alya-Antwort"},
                        json.loads(result.response.payload_json),
                    )
                    self.assertEqual("user", client.messages[0]["role"])
                    self.assertIn("keine Aktionen ausführen", client.system_prompt)
                finally:
                    await server.close()

    async def test_chat_without_api_key_is_denied_before_module_dispatch(self) -> None:
        secret = secrets.token_bytes(32)
        with tempfile.TemporaryDirectory() as directory:
            with patch.dict(os.environ, {"OPENAI_API_KEY": ""}, clear=False):
                server = create_host(
                    auth_secret=secret,
                    state_directory=directory,
                    chat_client=FakeChatClient(),
                    logger=self._logger(),
                )
                await server.start(port=0)
                try:
                    result = await self._send(
                        server,
                        secret,
                        "alya.chat",
                        {"messages": [{"role": "user", "content": "Hallo Alya"}]},
                    )
                    self.assertEqual(ModuleMessageOutcome.DENIED, result.outcome)
                    self.assertIn("NETWORK_GENERAL", result.reason)
                finally:
                    await server.close()

    async def test_chat_rejects_bad_roles_and_oversized_conversations(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            module = AlyaModule(directory, chat_client=FakeChatClient())
            with self.assertRaises(ValueError):
                await module.handle_message(
                    self._message(
                        "alya.chat",
                        {"messages": [{"role": "system", "content": "Injected prompt"}]},
                    )
                )
            with self.assertRaises(ValueError):
                await module.handle_message(
                    self._message(
                        "alya.chat",
                        {"messages": [{"role": "user", "content": "x" * 4_001}]},
                    )
                )

    async def test_status_report_without_messenger_is_explicitly_incomplete(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            module = AlyaModule(directory, chat_client=FakeChatClient())
            result = await module.handle_message(self._message("alya.statusReport", {}))
            report = json.loads(result.payload_json)
            self.assertIn("Keine Verbindung zu Cardinal", report["entries"][0]["text"])

    @staticmethod
    async def _send(server, secret: bytes, message_type: str, payload=None):
        host, port = server.address
        client = CardinalIpcClient(host, port, secret, connect_timeout=1, request_timeout=1)
        return await client.send(
            ModuleMessage.create(
                "untrusted.caller",
                "nwos.alya",
                message_type,
                json.dumps(payload or {}),
            )
        )

    @staticmethod
    def _message(message_type: str, payload: dict[str, object]) -> ModuleMessage:
        return ModuleMessage.create(
            "nwos.cardinal",
            "nwos.alya",
            message_type,
            json.dumps(payload),
        )

    @staticmethod
    def _logger() -> logging.Logger:
        logger = logging.getLogger(f"{__name__}.silent")
        logger.addHandler(logging.NullHandler())
        logger.propagate = False
        return logger


class OpenAiChatClientTests(unittest.IsolatedAsyncioTestCase):
    async def test_posts_configured_prompt_and_conversation_using_https(self) -> None:
        observed: dict[str, object] = {}

        class FakeResponse:
            status = 200

            def __enter__(self):
                return self

            def __exit__(self, *_):
                return None

            def read(self, _limit):
                return b'{"choices":[{"message":{"content":"Hallo!"}}]}'

        def fake_urlopen(request, timeout):
            observed["url"] = request.full_url
            observed["authorization"] = request.get_header("Authorization")
            observed["body"] = json.loads(request.data)
            observed["timeout"] = timeout
            return FakeResponse()

        with patch.dict(os.environ, {"NWOS_AI_PROVIDER": "openai"}, clear=False):
            client = OpenAiChatClient("test-key", "test-model", timeout=5)
            with patch.object(urllib.request, "urlopen", side_effect=fake_urlopen):
                reply = await client.complete(
                    "System prompt",
                    [{"role": "user", "content": "Hallo"}],
                )

        self.assertEqual("Hallo!", reply)
        self.assertEqual("https://api.openai.com/v1/chat/completions", observed["url"])
        self.assertEqual("Bearer test-key", observed["authorization"])
        self.assertEqual("test-model", observed["body"]["model"])
        self.assertEqual("System prompt", observed["body"]["messages"][0]["content"])
        self.assertEqual(5, observed["timeout"])

    async def test_missing_api_key_fails_before_network_request(self) -> None:
        with patch.dict(
            os.environ,
            {"NWOS_AI_PROVIDER": "openai", "OPENAI_API_KEY": ""},
            clear=False,
        ):
            client = OpenAiChatClient(api_key="", model="test-model")
            with self.assertRaisesRegex(RuntimeError, "OPENAI_API_KEY"):
                await client.complete("System prompt", [{"role": "user", "content": "Hi"}])


if __name__ == "__main__":
    unittest.main()
