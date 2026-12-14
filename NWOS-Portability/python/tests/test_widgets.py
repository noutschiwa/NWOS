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
    create_host,
)


class PortableWidgetsTests(unittest.IsolatedAsyncioTestCase):
    async def test_desktop_widget_contract_persists_and_reloads_instances(self) -> None:
        logger = logging.getLogger(f"{__name__}.silent")
        logger.addHandler(logging.NullHandler())
        logger.propagate = False

        with tempfile.TemporaryDirectory() as directory:
            secret = secrets.token_bytes(32)
            server = create_host(auth_secret=secret, logger=logger, state_directory=directory)
            await server.start(port=0)
            try:
                client = self._client(server, secret)
                types = await self._send(client, "widget.listTypes")
                self.assertEqual(ModuleMessageOutcome.DELIVERED, types.outcome)
                self.assertEqual(
                    [{"widgetTypeId": "nwos.widget.clock", "displayName": "Uhr",
                      "defaultWidth": 160, "defaultHeight": 80}],
                    json.loads(types.response.payload_json),
                )

                created = await self._send(
                    client,
                    "widget.create",
                    {"widgetTypeId": "nwos.widget.clock"},
                )
                self.assertEqual(ModuleMessageOutcome.DELIVERED, created.outcome)
                instance = json.loads(created.response.payload_json)
                instance_id = instance["instanceId"]
                self.assertEqual(160, instance["width"])
                self.assertEqual(80, instance["height"])

                moved = await self._send(
                    client,
                    "widget.move",
                    {"instanceId": instance_id, "x": 42, "y": 84},
                )
                self.assertEqual(42, json.loads(moved.response.payload_json)["positionX"])

                resized = await self._send(
                    client,
                    "widget.resize",
                    {"instanceId": instance_id, "width": 240, "height": 120},
                )
                self.assertEqual(240, json.loads(resized.response.payload_json)["width"])

                disabled = await self._send(
                    client,
                    "widget.setEnabled",
                    {"instanceId": instance_id, "isEnabled": False},
                )
                self.assertFalse(json.loads(disabled.response.payload_json)["isEnabled"])

                rendered = await self._send(
                    client,
                    "widget.render",
                    {"instanceId": instance_id},
                )
                self.assertEqual("null", rendered.response.payload_json)

                saved = json.loads((Path(directory) / "widgets.json").read_text(encoding="utf-8"))
                self.assertEqual(instance_id, saved[0]["InstanceId"])
                self.assertEqual(42, saved[0]["PositionX"])
                self.assertEqual(84, saved[0]["PositionY"])
                self.assertEqual(240, saved[0]["Width"])
                self.assertFalse(saved[0]["IsEnabled"])
            finally:
                await server.close()

            reloaded_server = create_host(
                auth_secret=secret,
                logger=logger,
                state_directory=directory,
            )
            await reloaded_server.start(port=0)
            try:
                client = self._client(reloaded_server, secret)
                listed = await self._send(client, "widget.list")
                self.assertEqual(ModuleMessageOutcome.DELIVERED, listed.outcome)
                reloaded = json.loads(listed.response.payload_json)
                self.assertEqual(instance_id, reloaded[0]["instanceId"])
                self.assertEqual(42, reloaded[0]["positionX"])
                self.assertFalse(reloaded[0]["isEnabled"])

                removed = await self._send(
                    client,
                    "widget.remove",
                    {"instanceId": instance_id},
                )
                self.assertEqual(
                    {"removed": True},
                    json.loads(removed.response.payload_json),
                )
                self.assertEqual(
                    [],
                    json.loads((Path(directory) / "widgets.json").read_text(encoding="utf-8")),
                )
            finally:
                await reloaded_server.close()

    async def test_rejects_unregistered_widget_types_and_invalid_dimensions(self) -> None:
        logger = logging.getLogger(f"{__name__}.silent")
        logger.addHandler(logging.NullHandler())
        logger.propagate = False
        with tempfile.TemporaryDirectory() as directory:
            secret = secrets.token_bytes(32)
            server = create_host(auth_secret=secret, logger=logger, state_directory=directory)
            await server.start(port=0)
            try:
                client = self._client(server, secret)
                unknown = await self._send(
                    client,
                    "widget.create",
                    {"widgetTypeId": "nwos.widget.not-installed"},
                )
                self.assertEqual(ModuleMessageOutcome.MODULE_FAILURE, unknown.outcome)

                created = await self._send(
                    client,
                    "widget.create",
                    {"widgetTypeId": "nwos.widget.clock"},
                )
                instance_id = json.loads(created.response.payload_json)["instanceId"]
                invalid_size = await self._send(
                    client,
                    "widget.resize",
                    {"instanceId": instance_id, "width": 0, "height": 80},
                )
                self.assertEqual(ModuleMessageOutcome.MODULE_FAILURE, invalid_size.outcome)
            finally:
                await server.close()

    async def test_corrupt_widget_state_fails_explicitly_without_overwriting_it(self) -> None:
        logger = logging.getLogger(f"{__name__}.silent")
        logger.addHandler(logging.NullHandler())
        logger.propagate = False
        with tempfile.TemporaryDirectory() as directory:
            state_path = Path(directory) / "widgets.json"
            original = "{not valid json"
            state_path.write_text(original, encoding="utf-8")
            secret = secrets.token_bytes(32)
            server = create_host(auth_secret=secret, logger=logger, state_directory=directory)
            await server.start(port=0)
            try:
                result = await self._send(self._client(server, secret), "widget.list")
                self.assertEqual(ModuleMessageOutcome.MODULE_FAILURE, result.outcome)
                self.assertEqual(original, state_path.read_text(encoding="utf-8"))
            finally:
                await server.close()

    @staticmethod
    def _client(server, secret: bytes) -> CardinalIpcClient:
        host, port = server.address
        return CardinalIpcClient(host, port, secret, connect_timeout=1, request_timeout=1)

    @staticmethod
    async def _send(
        client: CardinalIpcClient,
        message_type: str,
        payload: dict[str, object] | None = None,
    ):
        request = ModuleMessage.create(
            "untrusted.caller",
            "nwos.widgets",
            message_type,
            json.dumps(payload or {}),
        )
        return await client.send(request)


if __name__ == "__main__":
    unittest.main()
