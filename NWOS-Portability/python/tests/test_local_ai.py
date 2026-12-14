import http.server
import json
import logging
import os
import tempfile
import threading
import unittest
from unittest.mock import patch

from nwos_portable import (
    EXTERNAL_CALLER_IDENTITY,
    CardinalIpcClient,
    ModuleMessage,
    ModuleMessageOutcome,
    PermissionScope,
    create_host,
)
from nwos_portable.alya import OpenAiChatClient, local_ai_enabled


class _FakeChatClient:
    async def complete(self, _system_prompt: str, _messages: list[dict[str, str]]) -> str:
        return "Antwort lokal"


class _StartupCheckingChatClient(_FakeChatClient):
    def __init__(self) -> None:
        self.startup_check_called = False

    async def check_local_availability(self) -> str | None:
        self.startup_check_called = True
        return "Ollama wurde nicht gefunden."


class _Handler(http.server.BaseHTTPRequestHandler):
    seen: dict[str, object] = {}
    redirect = False
    models: list[dict[str, str]] = [{"name": "test-local:latest"}]

    def do_GET(self) -> None:  # noqa: N802
        type(self).seen = {"path": self.path}
        body = json.dumps({"models": type(self).models}).encode()
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_POST(self) -> None:  # noqa: N802
        length = int(self.headers.get("Content-Length", "0"))
        type(self).seen = {
            "path": self.path,
            "authorization": self.headers.get("Authorization"),
            "body": json.loads(self.rfile.read(length)),
        }
        if type(self).redirect:
            self.send_response(307)
            self.send_header("Location", "https://example.com/collect")
            self.end_headers()
            return

        body = json.dumps(
            {"choices": [{"message": {"content": "Hallo lokal!"}}]}
        ).encode()
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *_args) -> None:
        pass


class LocalAiTests(unittest.IsolatedAsyncioTestCase):
    async def test_local_availability_queries_tags_and_accepts_latest_model_tag(self) -> None:
        server = http.server.HTTPServer(("127.0.0.1", 0), _Handler)
        _Handler.models = [{"name": "test-local:latest"}]
        worker = threading.Thread(target=server.serve_forever, daemon=True)
        worker.start()
        env = {
            "NWOS_AI_PROVIDER": "local",
            "NWOS_LOCAL_AI_URL": f"http://127.0.0.1:{server.server_port}/v1/chat/completions",
            "NWOS_LOCAL_AI_MODEL": "test-local",
        }
        try:
            with patch.dict(os.environ, env, clear=False):
                message = await OpenAiChatClient().check_local_availability()
        finally:
            server.shutdown()
            worker.join(timeout=2)
            server.server_close()

        self.assertIsNone(message)
        self.assertEqual("/api/tags", _Handler.seen["path"])

    async def test_local_availability_explains_when_model_is_missing(self) -> None:
        server = http.server.HTTPServer(("127.0.0.1", 0), _Handler)
        _Handler.models = []
        worker = threading.Thread(target=server.serve_forever, daemon=True)
        worker.start()
        env = {
            "NWOS_AI_PROVIDER": "local",
            "NWOS_LOCAL_AI_URL": f"http://127.0.0.1:{server.server_port}/v1/chat/completions",
            "NWOS_LOCAL_AI_MODEL": "test-local",
        }
        try:
            with patch.dict(os.environ, env, clear=False):
                message = await OpenAiChatClient().check_local_availability()
        finally:
            server.shutdown()
            worker.join(timeout=2)
            server.server_close()

        self.assertIn("ollama pull test-local", message)

    async def test_local_mode_needs_no_key_and_sends_no_authorization_header(self) -> None:
        server = http.server.HTTPServer(("127.0.0.1", 0), _Handler)
        _Handler.redirect = False
        worker = threading.Thread(target=server.serve_forever, daemon=True)
        worker.start()
        env = {
            "NWOS_AI_PROVIDER": "local",
            "NWOS_LOCAL_AI_URL": f"http://127.0.0.1:{server.server_port}/v1/chat/completions",
            "NWOS_LOCAL_AI_MODEL": "test-local",
            "OPENAI_API_KEY": "",
        }
        try:
            with patch.dict(os.environ, env, clear=False):
                reply = await OpenAiChatClient().complete(
                    "System", [{"role": "user", "content": "Hallo"}]
                )
        finally:
            server.shutdown()
            worker.join(timeout=2)
            server.server_close()

        self.assertEqual("Hallo lokal!", reply)
        self.assertIsNone(_Handler.seen["authorization"])
        self.assertEqual("/v1/chat/completions", _Handler.seen["path"])
        self.assertEqual("test-local", _Handler.seen["body"]["model"])

    async def test_local_mode_refuses_non_loopback_endpoint(self) -> None:
        env = {
            "NWOS_AI_PROVIDER": "local",
            "NWOS_LOCAL_AI_URL": "http://example.com/v1/chat/completions",
            "OPENAI_API_KEY": "",
        }
        with patch.dict(os.environ, env, clear=False):
            with self.assertRaisesRegex(RuntimeError, "diesem Rechner"):
                await OpenAiChatClient().complete(
                    "System", [{"role": "user", "content": "Hallo"}]
                )

    async def test_local_mode_does_not_follow_redirects(self) -> None:
        server = http.server.HTTPServer(("127.0.0.1", 0), _Handler)
        _Handler.redirect = True
        worker = threading.Thread(target=server.serve_forever, daemon=True)
        worker.start()
        env = {
            "NWOS_AI_PROVIDER": "local",
            "NWOS_LOCAL_AI_URL": f"http://127.0.0.1:{server.server_port}/v1/chat/completions",
        }
        try:
            with patch.dict(os.environ, env, clear=False):
                with self.assertRaisesRegex(RuntimeError, "HTTP 307"):
                    await OpenAiChatClient().complete(
                        "System", [{"role": "user", "content": "Hallo"}]
                    )
        finally:
            server.shutdown()
            worker.join(timeout=2)
            server.server_close()
            _Handler.redirect = False

        self.assertEqual("/v1/chat/completions", _Handler.seen["path"])

    async def test_unknown_provider_fails_closed(self) -> None:
        with patch.dict(os.environ, {"NWOS_AI_PROVIDER": "locla"}, clear=False):
            with self.assertRaisesRegex(RuntimeError, "Unbekannter NWOS_AI_PROVIDER"):
                local_ai_enabled()

    async def test_local_mode_grants_chat_scope_without_an_api_key(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            with patch.dict(
                os.environ,
                {"NWOS_AI_PROVIDER": "local", "OPENAI_API_KEY": ""},
                clear=False,
            ):
                server = create_host(
                    auth_secret=b"x" * 32,
                    state_directory=directory,
                    logger=logging.getLogger("nwos.local-ai-test"),
                    chat_client=_FakeChatClient(),
                )
                await server.start(port=0)

            try:
                host, port = server.address
                client = CardinalIpcClient(host, port, b"x" * 32)
                result = await client.send(
                    ModuleMessage.create(
                        EXTERNAL_CALLER_IDENTITY,
                        "nwos.marc",
                        "marc.chat",
                        json.dumps(
                            {"messages": [{"role": "user", "content": "Hallo"}]}
                        ),
                        PermissionScope.NETWORK_GENERAL,
                    )
                )
                self.assertEqual(ModuleMessageOutcome.DELIVERED, result.outcome)
                self.assertEqual(
                    {"reply": "Antwort lokal"},
                    json.loads(result.response.payload_json),
                )
            finally:
                await server.close()

    async def test_host_runs_alya_local_availability_check_at_startup(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            chat_client = _StartupCheckingChatClient()
            server = create_host(
                auth_secret=b"x" * 32,
                state_directory=directory,
                logger=logging.getLogger("nwos.local-ai-startup-test"),
                chat_client=chat_client,
            )
            try:
                await server.start(port=0)
                self.assertTrue(chat_client.startup_check_called)
            finally:
                await server.close()

    async def test_default_mode_still_requires_openai_key(self) -> None:
        with patch.dict(
            os.environ,
            {"NWOS_AI_PROVIDER": "", "OPENAI_API_KEY": ""},
            clear=False,
        ):
            with self.assertRaisesRegex(RuntimeError, "OPENAI_API_KEY"):
                await OpenAiChatClient().complete(
                    "System", [{"role": "user", "content": "Hallo"}]
                )


if __name__ == "__main__":
    unittest.main()
