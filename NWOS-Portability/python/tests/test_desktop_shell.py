import base64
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


class PortableDesktopShellTests(unittest.IsolatedAsyncioTestCase):
    async def test_icon_visibility_toggle_persists_and_reloads(self) -> None:
        logger = self._logger()
        with tempfile.TemporaryDirectory() as directory:
            secret = secrets.token_bytes(32)
            server = create_host(auth_secret=secret, logger=logger, state_directory=directory)
            await server.start(port=0)
            try:
                toggled = await self._send(
                    server,
                    secret,
                    "icon.toggleVisibility",
                    {"iconId": "desktop-icon-1"},
                )
                self.assertEqual(
                    {"iconId": "desktop-icon-1", "isVisible": False},
                    json.loads(toggled.response.payload_json),
                )
                stored = json.loads(
                    (Path(directory) / "icon-visibility.json").read_text(encoding="utf-8")
                )
                self.assertEqual({"desktop-icon-1": False}, stored)
            finally:
                await server.close()

            reloaded = create_host(auth_secret=secret, logger=logger, state_directory=directory)
            await reloaded.start(port=0)
            try:
                listed = await self._send(reloaded, secret, "icon.listStates")
                self.assertEqual(
                    {"desktop-icon-1": False},
                    json.loads(listed.response.payload_json),
                )
            finally:
                await reloaded.close()

    async def test_boxes_support_create_add_list_search_and_persistence(self) -> None:
        logger = self._logger()
        with tempfile.TemporaryDirectory() as directory:
            secret = secrets.token_bytes(32)
            server = create_host(auth_secret=secret, logger=logger, state_directory=directory)
            await server.start(port=0)
            try:
                created = await self._send(
                    server,
                    secret,
                    "box.create",
                    {"name": "Arbeit"},
                )
                box = json.loads(created.response.payload_json)
                self.assertEqual("Arbeit", box["name"])
                self.assertEqual(0, box["displayMode"])
                self.assertEqual(320, box["width"])
                self.assertEqual(240, box["height"])

                added = await self._send(
                    server,
                    secret,
                    "box.addItem",
                    {
                        "boxId": box["boxId"],
                        "sourcePath": str(Path(directory) / "report.docx"),
                        "kind": "File",
                    },
                )
                item = json.loads(added.response.payload_json)
                self.assertEqual(0, item["kind"])
                self.assertEqual("report.docx", Path(item["sourcePath"]).name)
                self.assertTrue(item["itemId"])
                self.assertTrue(item["addedAt"])

                listed = await self._send(server, secret, "box.list")
                listed_box = json.loads(listed.response.payload_json)[0]
                self.assertEqual(
                    [{"itemId": item["itemId"], "sourcePath": item["sourcePath"], "kind": 0}],
                    listed_box["items"],
                )
                matches = await self._send(
                    server,
                    secret,
                    "box.search",
                    {"boxId": box["boxId"], "query": "REPORT"},
                )
                self.assertEqual(
                    [item["itemId"]],
                    [entry["itemId"] for entry in json.loads(matches.response.payload_json)],
                )
                all_items = await self._send(
                    server,
                    secret,
                    "box.search",
                    {"boxId": box["boxId"], "query": ""},
                )
                self.assertEqual(
                    [item["itemId"]],
                    [entry["itemId"] for entry in json.loads(all_items.response.payload_json)],
                )

                stored = json.loads(
                    (Path(directory) / "smartboxes.json").read_text(encoding="utf-8")
                )
                self.assertEqual(box["boxId"], stored[0]["BoxId"])
                self.assertEqual(item["itemId"], stored[0]["Items"][0]["ItemId"])
                self.assertEqual("report.docx", Path(stored[0]["Items"][0]["SourcePath"]).name)
            finally:
                await server.close()

            reloaded = create_host(auth_secret=secret, logger=logger, state_directory=directory)
            await reloaded.start(port=0)
            try:
                listed = await self._send(reloaded, secret, "box.list")
                reloaded_box = json.loads(listed.response.payload_json)[0]
                self.assertEqual(box["boxId"], reloaded_box["boxId"])
                self.assertEqual(item["itemId"], reloaded_box["items"][0]["itemId"])
            finally:
                await reloaded.close()

    async def test_box_update_delete_and_remove_item_validate_and_persist(self) -> None:
        logger = self._logger()
        with tempfile.TemporaryDirectory() as directory:
            secret = secrets.token_bytes(32)
            server = create_host(auth_secret=secret, logger=logger, state_directory=directory)
            await server.start(port=0)
            try:
                created = await self._send(server, secret, "box.create", {"name": "Arbeit"})
                box = json.loads(created.response.payload_json)
                updated = await self._send(
                    server,
                    secret,
                    "box.update",
                    {
                        "boxId": box["boxId"],
                        "name": "Projekte",
                        "opacity": 0.5,
                        "isCollapsed": True,
                        "tintColor": "#3a7bd5",
                        "iconSize": 64,
                        "displayMode": "static",
                    },
                )
                updated_box = json.loads(updated.response.payload_json)
                self.assertEqual("Projekte", updated_box["name"])
                self.assertEqual(0.5, updated_box["opacity"])
                self.assertIs(True, updated_box["isCollapsed"])
                self.assertEqual("#3A7BD5", updated_box["tintColor"])
                self.assertEqual(64, updated_box["iconSize"])

                added = await self._send(
                    server,
                    secret,
                    "box.addItem",
                    {
                        "boxId": box["boxId"],
                        "sourcePath": str(Path(directory) / "reference.txt"),
                        "kind": "File",
                    },
                )
                item_id = json.loads(added.response.payload_json)["itemId"]
                removed = await self._send(
                    server,
                    secret,
                    "box.removeItem",
                    {"boxId": box["boxId"], "itemId": item_id},
                )
                self.assertIs(True, json.loads(removed.response.payload_json)["removed"])
                stored = json.loads(
                    (Path(directory) / "smartboxes.json").read_text(encoding="utf-8")
                )[0]
                self.assertEqual(0.5, stored["Opacity"])
                self.assertEqual([], stored["Items"])
            finally:
                await server.close()

            reloaded = create_host(auth_secret=secret, logger=logger, state_directory=directory)
            await reloaded.start(port=0)
            try:
                listed = await self._send(reloaded, secret, "box.list")
                self.assertEqual(
                    "Projekte",
                    json.loads(listed.response.payload_json)[0]["name"],
                )
                deleted = await self._send(
                    reloaded, secret, "box.delete", {"boxId": box["boxId"]}
                )
                self.assertIs(True, json.loads(deleted.response.payload_json)["deleted"])
            finally:
                await reloaded.close()

    async def test_box_mutations_reject_unknown_boxes_and_invalid_values(self) -> None:
        logger = self._logger()
        with tempfile.TemporaryDirectory() as directory:
            secret = secrets.token_bytes(32)
            server = create_host(auth_secret=secret, logger=logger, state_directory=directory)
            await server.start(port=0)
            try:
                created = await self._send(server, secret, "box.create", {"name": "Arbeit"})
                box = json.loads(created.response.payload_json)
                unknown = await self._send(
                    server,
                    secret,
                    "box.update",
                    {"boxId": "missing", "opacity": 0.5},
                )
                self.assertEqual(ModuleMessageOutcome.MODULE_FAILURE, unknown.outcome)

                invalid = await self._send(
                    server,
                    secret,
                    "box.update",
                    {"boxId": box["boxId"], "name": "Changed", "opacity": 0.1},
                )
                self.assertEqual(ModuleMessageOutcome.MODULE_FAILURE, invalid.outcome)
                listed = await self._send(server, secret, "box.list")
                current = json.loads(listed.response.payload_json)[0]
                self.assertEqual("Arbeit", current["name"])
                self.assertEqual(0.85, current["opacity"])

                missing_item = await self._send(
                    server,
                    secret,
                    "box.removeItem",
                    {"boxId": box["boxId"], "itemId": "missing"},
                )
                self.assertEqual(ModuleMessageOutcome.MODULE_FAILURE, missing_item.outcome)
            finally:
                await server.close()

    async def test_box_password_hides_contents_until_correct_unlock_and_never_leaks(self) -> None:
        logger = self._logger()
        password = "NWOS-test-password"
        with tempfile.TemporaryDirectory() as directory:
            secret = secrets.token_bytes(32)
            server = create_host(auth_secret=secret, logger=logger, state_directory=directory)
            await server.start(port=0)
            try:
                created = await self._send(server, secret, "box.create", {"name": "Privat"})
                box_id = json.loads(created.response.payload_json)["boxId"]
                await self._send(
                    server,
                    secret,
                    "box.addItem",
                    {"boxId": box_id, "sourcePath": "private.txt", "kind": "File"},
                )
                protected = await self._send(
                    server, secret, "box.update", {"boxId": box_id, "password": password}
                )
                self.assertNotIn(password, protected.response.payload_json)
                self.assertTrue(json.loads(protected.response.payload_json)["isLocked"])

                listed = await self._send(server, secret, "box.list")
                locked_box = json.loads(listed.response.payload_json)[0]
                self.assertTrue(locked_box["hasPassword"])
                self.assertTrue(locked_box["isLocked"])
                self.assertEqual([], locked_box["items"])
                searched = await self._send(
                    server, secret, "box.search", {"boxId": box_id, "query": ""}
                )
                self.assertEqual([], json.loads(searched.response.payload_json))
                denied = await self._send(
                    server,
                    secret,
                    "box.unlock",
                    {"boxId": box_id, "password": "incorrect-password"},
                )
                self.assertEqual(ModuleMessageOutcome.MODULE_FAILURE, denied.outcome)

                unlocked = await self._send(
                    server, secret, "box.unlock", {"boxId": box_id, "password": password}
                )
                self.assertTrue(json.loads(unlocked.response.payload_json)["unlocked"])
                listed = await self._send(server, secret, "box.list")
                open_box = json.loads(listed.response.payload_json)[0]
                self.assertFalse(open_box["isLocked"])
                self.assertEqual(1, len(open_box["items"]))
                self.assertNotIn(password, listed.response.payload_json)
                await self._send(server, secret, "box.lock", {"boxId": box_id})
                locked_again = await self._send(server, secret, "box.list")
                self.assertEqual([], json.loads(locked_again.response.payload_json)[0]["items"])

                saved = json.loads(
                    (Path(directory) / "smartboxes.json").read_text(encoding="utf-8")
                )[0]
                self.assertNotIn(password, json.dumps(saved))
                self.assertEqual(16, len(base64.b64decode(saved["PasswordSalt"])))
                self.assertEqual(32, len(base64.b64decode(saved["PasswordHash"])))
            finally:
                await server.close()

    async def test_box_password_lockout_is_saved_across_restart(self) -> None:
        logger = self._logger()
        with tempfile.TemporaryDirectory() as directory:
            secret = secrets.token_bytes(32)
            server = create_host(auth_secret=secret, logger=logger, state_directory=directory)
            await server.start(port=0)
            try:
                created = await self._send(server, secret, "box.create", {"name": "Privat"})
                box_id = json.loads(created.response.payload_json)["boxId"]
                await self._send(
                    server,
                    secret,
                    "box.update",
                    {"boxId": box_id, "password": "NWOS-test-password"},
                )
                for _ in range(5):
                    denied = await self._send(
                        server,
                        secret,
                        "box.unlock",
                        {"boxId": box_id, "password": "incorrect-password"},
                    )
                    self.assertEqual(ModuleMessageOutcome.MODULE_FAILURE, denied.outcome)
                stored = json.loads(
                    (Path(directory) / "smartboxes.json").read_text(encoding="utf-8")
                )[0]
                self.assertIsNotNone(stored["PasswordLockoutUntilUtc"])
            finally:
                await server.close()

            reloaded = create_host(auth_secret=secret, logger=logger, state_directory=directory)
            await reloaded.start(port=0)
            try:
                blocked = await self._send(
                    reloaded,
                    secret,
                    "box.unlock",
                    {"boxId": box_id, "password": "NWOS-test-password"},
                )
                self.assertEqual(ModuleMessageOutcome.MODULE_FAILURE, blocked.outcome)
            finally:
                await reloaded.close()

    async def test_global_search_requires_explicit_index_rebuild(self) -> None:
        logger = self._logger()
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory) / "search-root"
            nested = root / "Dokumente"
            nested.mkdir(parents=True)
            (root / "report.docx").write_text("data", encoding="utf-8")
            (nested / "budget.xlsx").write_text("data", encoding="utf-8")
            secret = secrets.token_bytes(32)
            server = create_host(auth_secret=secret, logger=logger, state_directory=directory)
            await server.start(port=0)
            try:
                empty = await self._send(
                    server,
                    secret,
                    "search.global",
                    {"query": "report"},
                )
                self.assertEqual([], json.loads(empty.response.payload_json))

                rebuilt = await self._send(
                    server,
                    secret,
                    "search.rebuildIndex",
                    {"rootDirectory": str(root)},
                )
                self.assertEqual(
                    {"entryCount": 3},
                    json.loads(rebuilt.response.payload_json),
                )
                results = await self._send(
                    server,
                    secret,
                    "search.global",
                    {"query": "REPORT"},
                )
                self.assertEqual(
                    [{"path": str(root / "report.docx"), "displayName": "report.docx", "kind": 0}],
                    json.loads(results.response.payload_json),
                )
                folder_results = await self._send(
                    server,
                    secret,
                    "search.global",
                    {"query": "DOKUMENTE"},
                )
                self.assertEqual(
                    [
                        {
                            "path": str(nested),
                            "displayName": "Dokumente",
                            "kind": 1,
                        }
                    ],
                    json.loads(folder_results.response.payload_json),
                )
            finally:
                await server.close()

    async def test_corrupt_desktop_state_fails_without_overwriting_it(self) -> None:
        logger = self._logger()
        with tempfile.TemporaryDirectory() as directory:
            icon_path = Path(directory) / "icon-visibility.json"
            original = "{invalid json"
            icon_path.write_text(original, encoding="utf-8")
            secret = secrets.token_bytes(32)
            server = create_host(auth_secret=secret, logger=logger, state_directory=directory)
            await server.start(port=0)
            try:
                result = await self._send(server, secret, "icon.listStates")
                self.assertEqual(ModuleMessageOutcome.MODULE_FAILURE, result.outcome)
                self.assertEqual(original, icon_path.read_text(encoding="utf-8"))
            finally:
                await server.close()

    async def test_loads_desktop_state_written_in_dotnet_format(self) -> None:
        logger = self._logger()
        with tempfile.TemporaryDirectory() as directory:
            Path(directory, "icon-visibility.json").write_text(
                json.dumps({"desktop-icon": False}),
                encoding="utf-8",
            )
            dotnet_box = {
                "BoxId": "box-1",
                "Name": "Downloads",
                "DisplayMode": 1,
                "Width": 400,
                "Height": 300,
                "PositionX": 12,
                "PositionY": 24,
                "Items": [
                    {
                        "ItemId": "item-1",
                        "SourcePath": "C:\\NWOS\\setup.exe",
                        "Kind": 0,
                        "AddedAt": "2025-01-02T03:04:05+00:00",
                    }
                ],
            }
            Path(directory, "smartboxes.json").write_text(
                json.dumps([dotnet_box]),
                encoding="utf-8",
            )
            secret = secrets.token_bytes(32)
            server = create_host(auth_secret=secret, logger=logger, state_directory=directory)
            await server.start(port=0)
            try:
                icons = await self._send(server, secret, "icon.listStates")
                self.assertEqual(
                    {"desktop-icon": False},
                    json.loads(icons.response.payload_json),
                )
                boxes = await self._send(server, secret, "box.list")
                self.assertEqual(
                    [
                        {
                            "boxId": "box-1",
                            "name": "Downloads",
                            "displayMode": 1,
                            "width": 400,
                            "height": 300,
                            "opacity": 0.85,
                            "isCollapsed": False,
                            "tintColor": None,
                            "iconSize": 48,
                            "hasPassword": False,
                            "isLocked": False,
                            "items": [
                                {
                                    "itemId": "item-1",
                                    "sourcePath": "C:\\NWOS\\setup.exe",
                                    "kind": 0,
                                }
                            ],
                        }
                    ],
                    json.loads(boxes.response.payload_json),
                )
            finally:
                await server.close()

    async def test_legacy_smartboxes_json_loads_with_default_appearance(self) -> None:
        logger = self._logger()
        with tempfile.TemporaryDirectory() as directory:
            Path(directory, "smartboxes.json").write_text(
                json.dumps(
                    [
                        {
                            "BoxId": "legacy-box",
                            "Name": "Legacy",
                            "DisplayMode": 0,
                            "Width": 320,
                            "Height": 240,
                            "PositionX": 0,
                            "PositionY": 0,
                            "Items": [],
                        }
                    ]
                ),
                encoding="utf-8",
            )
            secret = secrets.token_bytes(32)
            server = create_host(auth_secret=secret, logger=logger, state_directory=directory)
            await server.start(port=0)
            try:
                boxes = await self._send(server, secret, "box.list")
                self.assertEqual(
                    {
                        "boxId": "legacy-box",
                        "name": "Legacy",
                        "displayMode": 0,
                        "width": 320,
                        "height": 240,
                        "opacity": 0.85,
                        "isCollapsed": False,
                        "tintColor": None,
                        "iconSize": 48,
                        "hasPassword": False,
                        "isLocked": False,
                        "items": [],
                    },
                    json.loads(boxes.response.payload_json)[0],
                )
            finally:
                await server.close()

    @staticmethod
    async def _send(
        server,
        secret: bytes,
        message_type: str,
        payload: dict[str, object] | None = None,
    ):
        host, port = server.address
        client = CardinalIpcClient(host, port, secret, connect_timeout=1, request_timeout=1)
        request = ModuleMessage.create(
            "untrusted.caller",
            "nwos.desktopshell",
            message_type,
            json.dumps(payload or {}),
        )
        return await client.send(request)

    @staticmethod
    def _logger() -> logging.Logger:
        logger = logging.getLogger(f"{__name__}.silent")
        logger.addHandler(logging.NullHandler())
        logger.propagate = False
        return logger


if __name__ == "__main__":
    unittest.main()
