import asyncio
import hashlib
import hmac
import json
import logging
import os
import secrets
import tempfile
import unittest

from nwos_portable import (
    CardinalIpcClient,
    CardinalIpcServer,
    EXTERNAL_CALLER_IDENTITY,
    ModuleMessage,
    ModuleMessageOutcome,
    ModuleRegistry,
    PermissionScope,
    TaskRouter,
    external_caller_scopes,
)
from nwos_portable.contracts import decode_frame, encode_frame, ModuleMessageResult
from nwos_portable.desktop_shell import MODULE_ID as DESKTOP_SHELL_MODULE_ID, DesktopShellModule
from nwos_portable.windows_pipe import DEFAULT_PIPE_NAME
from nwos_portable.widgets import MODULE_ID as WIDGETS_MODULE_ID, WidgetsModule


class CardinalIpcTests(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self) -> None:
        self.registry = ModuleRegistry()
        self.registry.grant_external_scope(
            EXTERNAL_CALLER_IDENTITY,
            external_caller_scopes(api_key_configured=False),
        )
        self.received_source: str | None = None

        async def handler(message: ModuleMessage) -> ModuleMessage:
            self.received_source = message.source_module_id
            return ModuleMessage.create(
                message.target_module_id,
                message.source_module_id,
                "test.response",
                '{"ok":true}',
            )

        self.registry.register("test.echo", handler)
        logger = logging.getLogger(f"{__name__}.silent")
        logger.addHandler(logging.NullHandler())
        logger.propagate = False
        self.auth_secret = secrets.token_bytes(32)
        self.server = CardinalIpcServer(
            TaskRouter(self.registry, logger),
            self.auth_secret,
            logger,
            auth_timeout=0.05,
        )
        await self.server.start(port=0)
        host, port = self.server.address
        self.client = CardinalIpcClient(
            host,
            port,
            self.auth_secret,
            connect_timeout=1,
            request_timeout=1,
        )

    async def asyncTearDown(self) -> None:
        await self.server.close()

    async def test_client_server_round_trip_uses_existing_json_contract(self) -> None:
        request = ModuleMessage.create(
            "forged.privileged.module",
            "test.echo",
            "test.echo",
            '{"message":"hello"}',
        )

        result = await self.client.send(request)

        self.assertEqual(ModuleMessageOutcome.DELIVERED, result.outcome)
        self.assertEqual(EXTERNAL_CALLER_IDENTITY, self.received_source)
        self.assertEqual("test.response", result.response.message_type)

    async def test_external_scopes_do_not_include_privileged_operations(self) -> None:
        self.registry.grant_external_scope(EXTERNAL_CALLER_IDENTITY, PermissionScope.NONE)
        request = ModuleMessage.create(
            "untrusted",
            "test.echo",
            "alice.systemCheck",
            "{}",
        )

        result = await self.client.send(request)

        self.assertEqual(ModuleMessageOutcome.DENIED, result.outcome)
        self.assertIn("FILE_SYSTEM_READ", result.reason)

    async def test_api_key_only_adds_network_scope(self) -> None:
        without_key = external_caller_scopes(api_key_configured=False)
        with_key = external_caller_scopes(api_key_configured=True)

        self.assertFalse(without_key & PermissionScope.NETWORK_GENERAL)
        self.assertTrue(with_key & PermissionScope.NETWORK_GENERAL)
        self.assertFalse(with_key & PermissionScope.PROCESS_CONTROL)
        self.assertFalse(with_key & PermissionScope.SYSTEM_CHANGE)

    async def test_server_rejects_non_loopback_bind(self) -> None:
        with self.assertRaises(ValueError):
            await self.server.start(host="0.0.0.0", port=0)

    async def test_named_pipe_rejects_empty_name(self) -> None:
        with self.assertRaisesRegex(ValueError, "local Windows named pipe"):
            await self.server.start_named_pipe("")

    async def test_server_rejects_client_with_wrong_secret(self) -> None:
        host, port = self.server.address
        client = CardinalIpcClient(
            host,
            port,
            secrets.token_bytes(32),
            connect_timeout=1,
            request_timeout=1,
        )

        result = await client.send(
            ModuleMessage.create("untrusted", "test.echo", "test.echo", "{}")
        )

        self.assertEqual(ModuleMessageOutcome.MODULE_FAILURE, result.outcome)

    async def test_rejects_weak_authentication_secret(self) -> None:
        with self.assertRaises(ValueError):
            CardinalIpcClient("127.0.0.1", 47631, b"weak")

    async def test_invalid_frame_is_closed_without_a_success_response(self) -> None:
        host, port = self.server.address
        reader, writer = await asyncio.open_connection(host, port)
        challenge = await asyncio.wait_for(reader.readexactly(32), timeout=1)
        writer.write(hmac.new(self.auth_secret, challenge, hashlib.sha256).digest())
        writer.write((-1).to_bytes(4, "little", signed=True))
        await writer.drain()

        self.assertEqual(b"", await asyncio.wait_for(reader.read(), timeout=1))
        writer.close()
        await writer.wait_closed()

    async def test_idle_unauthenticated_client_is_closed(self) -> None:
        host, port = self.server.address
        reader, writer = await asyncio.open_connection(host, port)
        await asyncio.wait_for(reader.readexactly(32), timeout=1)

        self.assertEqual(b"", await asyncio.wait_for(reader.read(), timeout=1))
        writer.close()
        await writer.wait_closed()


@unittest.skipUnless(os.name == "nt", "Windows named pipes are only available on Windows")
class CardinalNamedPipeTests(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self) -> None:
        self.registry = ModuleRegistry()
        self.registry.grant_external_scope(
            EXTERNAL_CALLER_IDENTITY,
            external_caller_scopes(api_key_configured=False),
        )
        self.received_source: str | None = None

        async def handler(message: ModuleMessage) -> ModuleMessage:
            self.received_source = message.source_module_id
            return ModuleMessage.create(
                message.target_module_id,
                message.source_module_id,
                "test.response",
                '{"ok":true}',
            )

        self.registry.register("test.echo", handler)
        self.state_directory = tempfile.TemporaryDirectory()
        widgets = WidgetsModule(self.state_directory.name)
        self.registry.register(WIDGETS_MODULE_ID, widgets.handle_message)
        desktop_shell = DesktopShellModule(self.state_directory.name)
        self.registry.register(DESKTOP_SHELL_MODULE_ID, desktop_shell.handle_message)
        logger = logging.getLogger(f"{__name__}.pipe")
        logger.addHandler(logging.NullHandler())
        logger.propagate = False
        self.server = CardinalIpcServer(
            TaskRouter(self.registry, logger),
            secrets.token_bytes(32),
            logger,
        )
        await self.server.start_named_pipe()

    async def asyncTearDown(self) -> None:
        await self.server.close()
        self.state_directory.cleanup()

    async def test_round_trip_matches_dotnet_pipe_frame_and_replaces_source(self) -> None:
        loop = asyncio.get_running_loop()
        reader = asyncio.StreamReader()
        protocol = asyncio.StreamReaderProtocol(reader)
        transport, _ = await loop.create_pipe_connection(
            lambda: protocol,
            DEFAULT_PIPE_NAME,
        )
        writer = asyncio.StreamWriter(transport, protocol, reader, loop)
        try:
            request = ModuleMessage.create(
                "forged.privileged.module",
                "test.echo",
                "test.echo",
                '{"message":"hello"}',
            )
            writer.write(encode_frame(request.to_json()))
            await writer.drain()

            header = await asyncio.wait_for(reader.readexactly(4), timeout=1)
            length = int.from_bytes(header, "little", signed=True)
            payload = await asyncio.wait_for(reader.readexactly(length), timeout=1)
            result = ModuleMessageResult.from_dict(json.loads(decode_frame(header + payload)))

            self.assertEqual(ModuleMessageOutcome.DELIVERED, result.outcome)
            self.assertEqual(EXTERNAL_CALLER_IDENTITY, self.received_source)
            self.assertEqual("test.response", result.response.message_type)
        finally:
            writer.close()
            await writer.wait_closed()

    async def test_named_pipe_server_rejects_duplicate_start(self) -> None:
        with self.assertRaisesRegex(RuntimeError, "already running"):
            await self.server.start_named_pipe()

    async def test_ported_widgets_module_is_reachable_over_the_dotnet_pipe_contract(self) -> None:
        loop = asyncio.get_running_loop()
        reader = asyncio.StreamReader()
        protocol = asyncio.StreamReaderProtocol(reader)
        transport, _ = await loop.create_pipe_connection(
            lambda: protocol,
            DEFAULT_PIPE_NAME,
        )
        writer = asyncio.StreamWriter(transport, protocol, reader, loop)
        try:
            request = ModuleMessage.create(
                "untrusted.caller",
                WIDGETS_MODULE_ID,
                "widget.listTypes",
                "{}",
            )
            writer.write(encode_frame(request.to_json()))
            await writer.drain()

            header = await asyncio.wait_for(reader.readexactly(4), timeout=1)
            length = int.from_bytes(header, "little", signed=True)
            payload = await asyncio.wait_for(reader.readexactly(length), timeout=1)
            result = ModuleMessageResult.from_dict(json.loads(decode_frame(header + payload)))

            self.assertEqual(ModuleMessageOutcome.DELIVERED, result.outcome)
            self.assertEqual(WIDGETS_MODULE_ID, result.response.source_module_id)
            self.assertEqual(
                "nwos.widget.clock",
                json.loads(result.response.payload_json)[0]["widgetTypeId"],
            )
        finally:
            writer.close()
            await writer.wait_closed()

    async def test_ported_desktop_shell_module_is_reachable_over_the_dotnet_pipe_contract(
        self,
    ) -> None:
        loop = asyncio.get_running_loop()
        reader = asyncio.StreamReader()
        protocol = asyncio.StreamReaderProtocol(reader)
        transport, _ = await loop.create_pipe_connection(
            lambda: protocol,
            DEFAULT_PIPE_NAME,
        )
        writer = asyncio.StreamWriter(transport, protocol, reader, loop)
        try:
            request = ModuleMessage.create(
                "untrusted.caller",
                DESKTOP_SHELL_MODULE_ID,
                "icon.listStates",
                "{}",
            )
            writer.write(encode_frame(request.to_json()))
            await writer.drain()

            header = await asyncio.wait_for(reader.readexactly(4), timeout=1)
            length = int.from_bytes(header, "little", signed=True)
            payload = await asyncio.wait_for(reader.readexactly(length), timeout=1)
            result = ModuleMessageResult.from_dict(json.loads(decode_frame(header + payload)))

            self.assertEqual(ModuleMessageOutcome.DELIVERED, result.outcome)
            self.assertEqual(DESKTOP_SHELL_MODULE_ID, result.response.source_module_id)
            self.assertEqual({}, json.loads(result.response.payload_json))
        finally:
            writer.close()
            await writer.wait_closed()


if __name__ == "__main__":
    unittest.main()
