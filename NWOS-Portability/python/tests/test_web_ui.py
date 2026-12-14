import asyncio
import json
import logging
import tempfile
import unittest
from pathlib import Path

from nwos_portable import create_host


class PortableWebUiTests(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self) -> None:
        self.temporary_directory = tempfile.TemporaryDirectory()
        root = Path(self.temporary_directory.name)
        watched = root / "watched"
        watched.mkdir()
        (watched / "invoice.pdf.exe").write_text("sample", encoding="utf-8")
        logger = logging.getLogger(f"{__name__}.silent")
        logger.addHandler(logging.NullHandler())
        logger.propagate = False
        self.host = create_host(
            auth_secret=b"w" * 32,
            watched_directory=watched,
            state_directory=root / "state",
            logger=logger,
        )
        await self.host.web_ui.start(port=0)

    async def asyncTearDown(self) -> None:
        await self.host.web_ui.close()
        self.temporary_directory.cleanup()

    async def request(self, request: bytes) -> tuple[int, dict[str, str], bytes]:
        host, port = self.host.web_ui.address
        reader, writer = await asyncio.open_connection(host, port)
        writer.write(request)
        await writer.drain()
        response = await asyncio.wait_for(reader.read(), timeout=2)
        writer.close()
        await writer.wait_closed()
        header, body = response.split(b"\r\n\r\n", 1)
        lines = header.decode("latin-1").split("\r\n")
        status = int(lines[0].split(" ")[1])
        headers = dict(line.split(": ", 1) for line in lines[1:] if ": " in line)
        return status, headers, body

    async def post(self, path: str, payload: dict, origin: str | None = None) -> tuple[int, bytes]:
        _, port = self.host.web_ui.address
        body = json.dumps(payload).encode("utf-8")
        origin_header = f"Origin: {origin}\r\n" if origin is not None else ""
        request = (
            f"POST {path} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n"
            f"{origin_header}Content-Type: application/json\r\n"
            f"Content-Length: {len(body)}\r\nConnection: close\r\n\r\n"
        ).encode("ascii") + body
        status, _, response = await self.request(request)
        return status, response

    async def test_responsive_dashboard_is_served_with_security_headers(self) -> None:
        status, headers, body = await self.request(
            b"GET / HTTP/1.1\r\nHost: 127.0.0.1:0\r\nConnection: close\r\n\r\n"
        )

        self.assertEqual(200, status)
        self.assertIn("viewport", body.decode("utf-8"))
        self.assertIn("@media(max-width:680px)", body.decode("utf-8"))
        self.assertIn("handy", body.decode("utf-8").lower())
        self.assertIn("System Center", body.decode("utf-8"))
        self.assertEqual("nosniff", headers["X-Content-Type-Options"])
        self.assertEqual("no-store", headers["Cache-Control"])

    async def test_local_api_returns_status_and_alice_check(self) -> None:
        _, port = self.host.web_ui.address
        status, _, status_body = await self.request(
            f"GET /api/status HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n".encode("ascii")
        )
        self.assertEqual(200, status)
        self.assertEqual("python", json.loads(status_body)["runtime"])

        status, _, check_body = await self.request(
            f"GET /api/alice/system-check HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n".encode("ascii")
        )
        self.assertEqual(200, status)
        report = json.loads(check_body)
        self.assertEqual("double-extension-executable", report["security"]["findings"][0]["ruleId"])
        self.assertFalse(report["security"]["automaticChangesMade"])

        status, _, system_status_body = await self.request(
            f"GET /api/systemcenter/status HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n".encode("ascii")
        )
        self.assertEqual(200, status)
        system_status = json.loads(system_status_body)
        self.assertIsInstance(system_status["activeProcessCount"], int)

        status, _, processes_body = await self.request(
            f"GET /api/systemcenter/processes HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n".encode("ascii")
        )
        self.assertEqual(200, status)
        self.assertTrue(json.loads(processes_body))

    async def test_events_and_quarantine_are_exposed_as_read_views(self) -> None:
        _, port = self.host.web_ui.address
        await self.request(
            f"GET /api/alice/system-check HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n".encode("ascii")
        )

        status, _, events_body = await self.request(
            f"GET /api/alice/events?count=1 HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n".encode("ascii")
        )
        self.assertEqual(200, status)
        events = json.loads(events_body)
        self.assertEqual(1, len(events))
        self.assertEqual("double-extension-executable", events[0]["ruleId"])

        quarantine_directory = Path(self.temporary_directory.name) / "state" / "quarantine"
        quarantine_directory.mkdir(parents=True)
        quarantine_id = "b" * 32
        original_path = str(Path(self.temporary_directory.name) / "watched" / "old.exe")
        (quarantine_directory / f"{quarantine_id}.exe.quarantined").write_text(
            "unchanged",
            encoding="utf-8",
        )
        (quarantine_directory / "manifest.json").write_text(
            json.dumps({quarantine_id: original_path}),
            encoding="utf-8",
        )

        status, _, quarantine_body = await self.request(
            f"GET /api/alice/quarantine HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n".encode("ascii")
        )
        self.assertEqual(200, status)
        self.assertEqual({quarantine_id: original_path}, json.loads(quarantine_body))

    async def test_explicit_same_origin_quarantine_and_restore(self) -> None:
        _, port = self.host.web_ui.address
        source = Path(self.temporary_directory.name) / "watched" / "invoice.pdf.exe"
        origin = f"http://127.0.0.1:{port}"

        status, body = await self.post("/api/alice/quarantine", {"filePath": str(source)}, origin)

        self.assertEqual(200, status)
        quarantine_id = json.loads(body)["quarantineId"]
        self.assertFalse(source.exists())

        status, _, listing = await self.request(
            f"GET /api/alice/quarantine HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n".encode("ascii")
        )
        self.assertEqual(200, status)
        self.assertEqual({quarantine_id: str(source)}, json.loads(listing))

        status, body = await self.post(
            "/api/alice/restore",
            {"quarantineId": quarantine_id},
            origin,
        )
        self.assertEqual(200, status)
        self.assertTrue(json.loads(body)["restored"])
        self.assertEqual("sample", source.read_text(encoding="utf-8"))

    async def test_autostart_change_waits_for_local_confirmation(self) -> None:
        _, port = self.host.web_ui.address
        origin = f"http://127.0.0.1:{port}"

        status, body = await self.post(
            "/api/systemcenter/autostart",
            {"name": "NWOS-test-only", "isEnabled": False},
            origin,
        )
        self.assertEqual(200, status)
        request = json.loads(body)
        self.assertEqual(2, request["outcome"])

        status, _, pending_body = await self.request(
            f"GET /api/confirmations HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n".encode("ascii")
        )
        self.assertEqual(200, status)
        pending = json.loads(pending_body)
        self.assertEqual("systemcenter.setAutostartEnabled", pending[0]["action"])
        self.assertEqual("NWOS-test-only", pending[0]["name"])

        status, body = await self.post(
            "/api/confirmations/resolve",
            {"confirmationId": pending[0]["confirmationId"], "approved": False},
            origin,
        )
        self.assertEqual(200, status)
        self.assertEqual(1, json.loads(body)["outcome"])

    async def test_mutating_web_endpoints_require_same_origin_and_watched_path(self) -> None:
        _, port = self.host.web_ui.address
        source = Path(self.temporary_directory.name) / "watched" / "invoice.pdf.exe"

        status, _ = await self.post(
            "/api/alice/quarantine",
            {"filePath": str(source)},
            "http://attacker.example",
        )
        self.assertEqual(403, status)
        self.assertTrue(source.exists())

        status, _ = await self.post(
            "/api/systemcenter/clean-temp",
            {},
            "http://attacker.example",
        )
        self.assertEqual(403, status)

        status, body = await self.post(
            "/api/alice/quarantine",
            {"filePath": str(Path(self.temporary_directory.name) / "outside.exe")},
            f"http://127.0.0.1:{port}",
        )
        self.assertEqual(400, status)
        self.assertTrue(json.loads(body)["error"])
        self.assertTrue(source.exists())

        status, _ = await self.post("/api/alice/quarantine", {"filePath": str(source)})
        self.assertEqual(403, status)
        self.assertTrue(source.exists())

    async def test_shutdown_endpoint_requires_same_origin(self) -> None:
        _, port = self.host.web_ui.address
        origin = f"http://127.0.0.1:{port}"

        status, _ = await self.post("/api/shutdown", {}, "http://attacker.example")
        self.assertEqual(403, status)
        self.assertFalse(self.host.shutdown_event.is_set())

        status, body = await self.post("/api/shutdown", {}, origin)
        self.assertEqual(200, status)
        self.assertTrue(json.loads(body)["stopping"])
        self.assertTrue(self.host.shutdown_event.is_set())

    async def test_rejects_invalid_event_limits_and_non_loopback_bind(self) -> None:
        _, port = self.host.web_ui.address
        status, _, _ = await self.request(
            f"GET /api/alice/events?count=1001 HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n".encode("ascii")
        )
        self.assertEqual(400, status)
        with self.assertRaises(ValueError):
            await self.host.web_ui.start(host="0.0.0.0", port=0)

    async def test_rejects_cross_origin_and_non_loopback_requests(self) -> None:
        _, port = self.host.web_ui.address
        status, _, _ = await self.request(
            (
                f"GET /api/status HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n"
                "Origin: http://attacker.example\r\n\r\n"
            ).encode("ascii")
        )
        self.assertEqual(403, status)

        status, _, _ = await self.request(
            b"GET /api/status HTTP/1.1\r\nHost: attacker.example\r\n\r\n"
        )
        self.assertEqual(403, status)

    async def test_rejects_non_get_requests(self) -> None:
        _, port = self.host.web_ui.address
        status, headers, _ = await self.request(
            f"POST /api/alice/system-check HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n".encode("ascii")
        )
        self.assertEqual(405, status)
        self.assertEqual("GET", headers["Allow"])


if __name__ == "__main__":
    unittest.main()
