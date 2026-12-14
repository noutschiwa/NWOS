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


class PortableHostTests(unittest.IsolatedAsyncioTestCase):
    async def test_portable_host_reports_python_runtime_over_authenticated_ipc(self) -> None:
        logger = logging.getLogger(f"{__name__}.silent")
        logger.addHandler(logging.NullHandler())
        logger.propagate = False
        secret = secrets.token_bytes(32)
        server = create_host(auth_secret=secret, logger=logger)
        await server.start(port=0)
        try:
            host, port = server.address
            client = CardinalIpcClient(host, port, secret, connect_timeout=1, request_timeout=1)
            result = await client.send(
                ModuleMessage.create(
                    "untrusted.caller",
                    "nwos.portable",
                    "portable.status",
                    "{}",
                )
            )

            self.assertEqual(ModuleMessageOutcome.DELIVERED, result.outcome)
            self.assertEqual("NWOS.ExternalCaller", result.response.target_module_id)
            report = json.loads(result.response.payload_json)
            self.assertTrue(report["ready"])
            self.assertEqual("python", report["runtime"])
        finally:
            await server.close()

    async def test_alice_system_check_is_read_only_and_persists_findings(self) -> None:
        logger = logging.getLogger(f"{__name__}.silent")
        logger.addHandler(logging.NullHandler())
        logger.propagate = False
        with tempfile.TemporaryDirectory() as directory:
            watched = Path(directory) / "watched"
            state = Path(directory) / "state"
            watched.mkdir()
            suspicious = watched / "invoice.pdf.exe"
            suspicious.write_text("test data", encoding="utf-8")
            secret = secrets.token_bytes(32)
            server = create_host(
                auth_secret=secret,
                logger=logger,
                watched_directory=watched,
                state_directory=state,
            )
            await server.start(port=0)
            try:
                host, port = server.address
                client = CardinalIpcClient(
                    host,
                    port,
                    secret,
                    connect_timeout=1,
                    request_timeout=1,
                )
                result = await client.send(
                    ModuleMessage.create(
                        "untrusted.caller",
                        "nwos.alice",
                        "alice.systemCheck",
                        "{}",
                    )
                )

                self.assertEqual(ModuleMessageOutcome.DELIVERED, result.outcome)
                report = json.loads(result.response.payload_json)
                security = report["security"]
                self.assertEqual(1, security["scannedFiles"])
                self.assertEqual("double-extension-executable", security["findings"][0]["ruleId"])
                self.assertEqual(1, security["auditEventsRecorded"])
                self.assertTrue(security["auditLogUpdated"])
                self.assertFalse(security["automaticChangesMade"])
                self.assertTrue(suspicious.exists())
                audit = (state / "alice-audit-log.jsonl").read_text(encoding="utf-8")
                self.assertIn("double-extension-executable", audit)
                self.assertIn('"EventId"', audit)

                events = await client.send(
                    ModuleMessage.create(
                        "untrusted.caller",
                        "nwos.alice",
                        "alice.getRecentEvents",
                        '{"count":1}',
                    )
                )
                self.assertEqual(ModuleMessageOutcome.DELIVERED, events.outcome)
                recent = json.loads(events.response.payload_json)
                self.assertEqual("double-extension-executable", recent[0]["ruleId"])

                quarantine = state / "quarantine"
                quarantine.mkdir()
                quarantined_id = "a" * 32
                (quarantine / f"{quarantined_id}.exe.quarantined").write_text(
                    "held file",
                    encoding="utf-8",
                )
                (quarantine / "manifest.json").write_text(
                    json.dumps({quarantined_id: str(suspicious)}),
                    encoding="utf-8",
                )
                entries = await client.send(
                    ModuleMessage.create(
                        "untrusted.caller",
                        "nwos.alice",
                        "alice.listQuarantined",
                        "{}",
                    )
                )
                self.assertEqual(ModuleMessageOutcome.DELIVERED, entries.outcome)
                self.assertEqual(
                    {quarantined_id: str(suspicious)},
                    json.loads(entries.response.payload_json),
                )
            finally:
                await server.close()

    async def test_unconfigured_alice_scan_reports_warning(self) -> None:
        logger = logging.getLogger(f"{__name__}.silent")
        logger.addHandler(logging.NullHandler())
        logger.propagate = False
        secret = secrets.token_bytes(32)
        server = create_host(auth_secret=secret, logger=logger)
        await server.start(port=0)
        try:
            host, port = server.address
            client = CardinalIpcClient(
                host,
                port,
                secret,
                connect_timeout=1,
                request_timeout=1,
            )
            result = await client.send(
                ModuleMessage.create("test", "nwos.alice", "alice.systemCheck", "{}")
            )

            self.assertEqual(ModuleMessageOutcome.DELIVERED, result.outcome)
            report = json.loads(result.response.payload_json)
            self.assertFalse(report["security"]["directoryAvailable"])
            self.assertTrue(any("nicht konfiguriert" in item for item in report["warnings"]))
        finally:
            await server.close()


if __name__ == "__main__":
    unittest.main()
