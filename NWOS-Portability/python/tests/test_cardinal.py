import asyncio
import logging
import unittest

from nwos_portable import (
    ModuleMessage,
    ModuleMessageOutcome,
    ModuleRegistry,
    PermissionScope,
    TaskRouter,
)


def message(
    source: str = "nwos.desktop",
    target: str = "nwos.alice",
    kind: str = "alice.systemCheck",
    scope: PermissionScope = PermissionScope.NONE,
) -> ModuleMessage:
    return ModuleMessage.create(source, target, kind, "{}", scope)


class TaskRouterTests(unittest.IsolatedAsyncioTestCase):
    def setUp(self) -> None:
        self.logger = logging.getLogger(f"{__name__}.silent")
        self.logger.addHandler(logging.NullHandler())
        self.logger.propagate = False

    async def test_policy_requires_minimum_scope_even_when_sender_omits_it(self) -> None:
        registry = ModuleRegistry()
        registry.grant_external_scope("nwos.desktop", PermissionScope.NONE)
        router = TaskRouter(registry, self.logger)

        result = await router.route(message())

        self.assertEqual(ModuleMessageOutcome.DENIED, result.outcome)
        self.assertIn("FILE_SYSTEM_READ", result.reason)

    async def test_widget_mutations_require_write_scope_even_when_sender_omits_it(self) -> None:
        registry = ModuleRegistry()
        registry.grant_external_scope("nwos.desktop", PermissionScope.NONE)
        registry.register("nwos.widgets", lambda _: asyncio.sleep(0))

        result = await TaskRouter(registry, self.logger).route(
            message(
                source="nwos.desktop",
                target="nwos.widgets",
                kind="widget.remove",
                scope=PermissionScope.NONE,
            )
        )

        self.assertEqual(ModuleMessageOutcome.DENIED, result.outcome)
        self.assertIn("FILE_SYSTEM_WRITE", result.reason)

    async def test_desktop_shell_mutations_require_write_scope(self) -> None:
        registry = ModuleRegistry()
        registry.grant_external_scope("nwos.desktop", PermissionScope.NONE)
        registry.register("nwos.desktopshell", lambda _: asyncio.sleep(0))

        result = await TaskRouter(registry, self.logger).route(
            message(
                source="nwos.desktop",
                target="nwos.desktopshell",
                kind="icon.toggleVisibility",
                scope=PermissionScope.NONE,
            )
        )

        self.assertEqual(ModuleMessageOutcome.DENIED, result.outcome)
        self.assertIn("FILE_SYSTEM_WRITE", result.reason)

    async def test_box_update_delete_and_remove_item_require_write_scope(self) -> None:
        for message_type in (
            "box.update",
            "box.delete",
            "box.removeItem",
            "box.unlock",
            "box.lock",
        ):
            with self.subTest(message_type=message_type):
                registry = ModuleRegistry()
                registry.grant_external_scope("nwos.desktop", PermissionScope.NONE)
                registry.register("nwos.desktopshell", lambda _: asyncio.sleep(0))

                result = await TaskRouter(registry, self.logger).route(
                    message(
                        source="nwos.desktop",
                        target="nwos.desktopshell",
                        kind=message_type,
                        scope=PermissionScope.NONE,
                    )
                )

                self.assertEqual(ModuleMessageOutcome.DENIED, result.outcome)
                self.assertIn("FILE_SYSTEM_WRITE", result.reason)

    async def test_dispatches_and_returns_handler_response(self) -> None:
        registry = ModuleRegistry()
        registry.grant_external_scope("nwos.desktop", PermissionScope.FILE_SYSTEM_READ)
        response = message(source="nwos.alice", target="nwos.desktop", kind="result")

        async def handler(request: ModuleMessage) -> ModuleMessage:
            self.assertEqual("alice.systemCheck", request.message_type)
            return response

        registry.register("nwos.alice", handler)
        result = await TaskRouter(registry, self.logger).route(message())

        self.assertEqual(ModuleMessageOutcome.DELIVERED, result.outcome)
        self.assertEqual(response, result.response)

    async def test_system_change_requires_confirmation_without_dispatch(self) -> None:
        registry = ModuleRegistry()
        registry.grant_external_scope("nwos.desktop", PermissionScope.SYSTEM_CHANGE)
        called = False

        async def handler(_: ModuleMessage) -> None:
            nonlocal called
            called = True

        registry.register("nwos.alice", handler)
        result = await TaskRouter(registry, self.logger).route(
            message(kind="alice.quarantine", scope=PermissionScope.NONE)
        )

        self.assertEqual(ModuleMessageOutcome.PENDING_USER_CONFIRMATION, result.outcome)
        self.assertFalse(called)

    async def test_marc_cannot_use_general_network_even_with_other_scopes(self) -> None:
        registry = ModuleRegistry()
        registry.register(
            "nwos.alice",
            lambda _: asyncio.sleep(0),
        )
        registry.grant_external_scope(
            "nwos.marc",
            PermissionScope.NETWORK_GENERAL | PermissionScope.FILE_SYSTEM_READ,
        )

        result = await TaskRouter(registry, self.logger).route(
            message(
                source="nwos.marc",
                kind="alice.systemCheck",
                scope=PermissionScope.NETWORK_GENERAL,
            )
        )

        self.assertEqual(ModuleMessageOutcome.DENIED, result.outcome)
        self.assertIn("allgemeinen Netzwerkzugriff", result.reason)

    async def test_missing_target_and_handler_failure_are_explicit(self) -> None:
        registry = ModuleRegistry()
        registry.grant_external_scope("nwos.desktop", PermissionScope.FILE_SYSTEM_READ)
        router = TaskRouter(registry, self.logger)
        missing = await router.route(message())
        self.assertEqual(ModuleMessageOutcome.DENIED, missing.outcome)
        self.assertIn("nicht aktiv", missing.reason)

        async def broken(_: ModuleMessage) -> None:
            raise RuntimeError("handler crashed")

        registry.register("nwos.alice", broken)
        failed = await router.route(message())
        self.assertEqual(ModuleMessageOutcome.MODULE_FAILURE, failed.outcome)
        self.assertEqual("handler crashed", failed.reason)


if __name__ == "__main__":
    unittest.main()
