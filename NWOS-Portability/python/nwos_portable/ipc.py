from __future__ import annotations

import asyncio
import hashlib
import hmac
import ipaddress
import json
import logging
import secrets
from typing import Any, Awaitable, Callable
from dataclasses import replace

from .cardinal import EXTERNAL_CALLER_IDENTITY, TaskRouter
from .contracts import (
    MAX_MESSAGE_BYTES,
    ModuleMessage,
    ModuleMessageOutcome,
    ModuleMessageResult,
    PermissionScope,
    decode_frame,
    encode_frame,
)
from .ipc_auth import load_or_create_secret
from .windows_pipe import CardinalNamedPipeServer, DEFAULT_PIPE_NAME


DEFAULT_HOST = "127.0.0.1"
DEFAULT_PORT = 47631
MAX_CONCURRENT_CLIENTS = 16
AUTH_CHALLENGE_BYTES = 32
DEFAULT_AUTH_TIMEOUT = 5.0
DEFAULT_SERVER_REQUEST_TIMEOUT = 60.0


def _require_auth_secret(auth_secret: bytes) -> bytes:
    if not isinstance(auth_secret, bytes) or len(auth_secret) != 32:
        raise ValueError("auth_secret must contain exactly 32 bytes")
    return auth_secret


def external_caller_scopes(api_key_configured: bool) -> PermissionScope:
    scopes = PermissionScope.FILE_SYSTEM_READ | PermissionScope.FILE_SYSTEM_WRITE
    if api_key_configured:
        scopes |= PermissionScope.NETWORK_GENERAL
    return scopes


class CardinalIpcServer:
    """Authenticated loopback TCP transport with an optional Windows pipe endpoint."""

    def __init__(
        self,
        router: TaskRouter,
        auth_secret: bytes | None = None,
        logger: logging.Logger | None = None,
        max_concurrent_clients: int = MAX_CONCURRENT_CLIENTS,
        auth_timeout: float = DEFAULT_AUTH_TIMEOUT,
        request_timeout: float = DEFAULT_SERVER_REQUEST_TIMEOUT,
        startup_callback: Callable[[], Awaitable[None]] | None = None,
    ) -> None:
        if type(max_concurrent_clients) is not int or max_concurrent_clients < 1:
            raise ValueError("max_concurrent_clients must be a positive integer")
        if auth_timeout <= 0 or request_timeout <= 0:
            raise ValueError("server timeouts must be positive")
        self._router = router
        self._auth_secret = _require_auth_secret(
            auth_secret if auth_secret is not None else load_or_create_secret()
        )
        self._logger = logger or logging.getLogger(__name__)
        self._client_slots = asyncio.Semaphore(max_concurrent_clients)
        self._auth_timeout = auth_timeout
        self._request_timeout = request_timeout
        self._startup_callback = startup_callback
        self._server: asyncio.AbstractServer | None = None
        self._named_pipe_server: CardinalNamedPipeServer | None = None
        self.web_ui: Any | None = None
        self.shutdown_event: asyncio.Event | None = None

    async def start(
        self,
        host: str = DEFAULT_HOST,
        port: int = DEFAULT_PORT,
    ) -> None:
        try:
            address = ipaddress.ip_address(host)
        except ValueError as exc:
            raise ValueError("IPC host must be a loopback IP address") from exc
        if not address.is_loopback:
            raise ValueError("IPC server must bind to loopback only")
        if type(port) is not int or not 0 <= port <= 65535:
            raise ValueError("port must be an integer between 0 and 65535")
        if self._server is not None:
            raise RuntimeError("IPC server is already running")
        if self._startup_callback is not None:
            await self._startup_callback()
            self._startup_callback = None
        self._server = await asyncio.start_server(
            self._handle_client,
            host=host,
            port=port,
            limit=MAX_MESSAGE_BYTES + 4,
        )
        self._logger.info("Cardinal IPC server listening on %s.", self.address)

    async def start_named_pipe(self, pipe_name: str | None = None) -> None:
        if self._named_pipe_server is not None:
            raise RuntimeError("Cardinal named-pipe server is already running")
        server = CardinalNamedPipeServer(
            self._router,
            pipe_name=pipe_name if pipe_name is not None else DEFAULT_PIPE_NAME,
            logger=self._logger,
            request_timeout=self._request_timeout,
        )
        await server.start()
        self._named_pipe_server = server

    @property
    def address(self) -> tuple[str, int]:
        if self._server is None or not self._server.sockets:
            raise RuntimeError("IPC server is not running")
        host, port = self._server.sockets[0].getsockname()[:2]
        return str(host), int(port)

    async def close(self) -> None:
        if self._named_pipe_server is not None:
            named_pipe_server, self._named_pipe_server = self._named_pipe_server, None
            await named_pipe_server.close()
        if self._server is None:
            return
        server, self._server = self._server, None
        server.close()
        await server.wait_closed()

    async def _handle_client(
        self,
        reader: asyncio.StreamReader,
        writer: asyncio.StreamWriter,
    ) -> None:
        async with self._client_slots:
            try:
                challenge = secrets.token_bytes(AUTH_CHALLENGE_BYTES)
                writer.write(challenge)
                await writer.drain()
                supplied_response = await asyncio.wait_for(
                    reader.readexactly(AUTH_CHALLENGE_BYTES),
                    timeout=self._auth_timeout,
                )
                expected_response = hmac.new(
                    self._auth_secret,
                    challenge,
                    hashlib.sha256,
                ).digest()
                if not hmac.compare_digest(supplied_response, expected_response):
                    self._logger.warning("Rejected unauthenticated IPC client.")
                    return

                header = await asyncio.wait_for(reader.readexactly(4), timeout=self._request_timeout)
                length = int.from_bytes(header, "little", signed=True)
                if length < 0 or length > MAX_MESSAGE_BYTES:
                    raise ValueError(f"invalid IPC message length: {length}")
                payload = await asyncio.wait_for(
                    reader.readexactly(length),
                    timeout=self._request_timeout,
                )
                request = ModuleMessage.from_json(decode_frame(header + payload))
                request = replace(request, source_module_id=EXTERNAL_CALLER_IDENTITY)
                result = await self._router.route(request)
                response = json.dumps(
                    result.to_dict(),
                    separators=(",", ":"),
                    ensure_ascii=False,
                ).encode("utf-8")
                writer.write(encode_frame(response))
                await writer.drain()
            except asyncio.IncompleteReadError:
                self._logger.warning("IPC client disconnected before sending a complete frame.")
            except TimeoutError:
                self._logger.warning("IPC client timed out during authentication or request framing.")
            except (ValueError, UnicodeDecodeError, json.JSONDecodeError) as exc:
                self._logger.warning("Rejected invalid IPC request: %s", exc)
            except Exception:
                self._logger.exception("Failed to process IPC client request.")
            finally:
                writer.close()
                try:
                    await writer.wait_closed()
                except OSError:
                    self._logger.debug("IPC client connection closed with a socket error.")


class CardinalIpcClient:
    def __init__(
        self,
        host: str = DEFAULT_HOST,
        port: int = DEFAULT_PORT,
        auth_secret: bytes | None = None,
        connect_timeout: float = 30.0,
        request_timeout: float = 60.0,
    ) -> None:
        try:
            address = ipaddress.ip_address(host)
        except ValueError as exc:
            raise ValueError("IPC host must be a loopback IP address") from exc
        if not address.is_loopback:
            raise ValueError("IPC client must connect to loopback only")
        if type(port) is not int or not 0 <= port <= 65535:
            raise ValueError("port must be an integer between 0 and 65535")
        if connect_timeout <= 0 or request_timeout <= 0:
            raise ValueError("connection and request timeouts must be positive")
        self._host = host
        self._port = port
        self._auth_secret = _require_auth_secret(
            auth_secret if auth_secret is not None else load_or_create_secret()
        )
        self._connect_timeout = connect_timeout
        self._request_timeout = request_timeout

    async def send(self, message: ModuleMessage) -> ModuleMessageResult:
        writer: asyncio.StreamWriter | None = None
        try:
            reader, writer = await asyncio.wait_for(
                asyncio.open_connection(self._host, self._port),
                timeout=self._connect_timeout,
            )
            challenge = await asyncio.wait_for(
                reader.readexactly(AUTH_CHALLENGE_BYTES),
                timeout=self._connect_timeout,
            )
            response = hmac.new(self._auth_secret, challenge, hashlib.sha256).digest()
            writer.write(response)
            await writer.drain()
            request = encode_frame(message.to_json())
            writer.write(request)
            await writer.drain()

            async def read_response() -> ModuleMessageResult:
                header = await reader.readexactly(4)
                length = int.from_bytes(header, "little", signed=True)
                if length < 0 or length > MAX_MESSAGE_BYTES:
                    raise ValueError(f"invalid IPC response length: {length}")
                payload = await reader.readexactly(length)
                raw_result: Any = json.loads(decode_frame(header + payload).decode("utf-8"))
                if not isinstance(raw_result, dict):
                    raise ValueError("IPC response JSON must be an object")
                return ModuleMessageResult.from_dict(raw_result)

            return await asyncio.wait_for(read_response(), timeout=self._request_timeout)
        except (TimeoutError, OSError, asyncio.IncompleteReadError, ValueError, json.JSONDecodeError) as exc:
            return ModuleMessageResult(
                ModuleMessageOutcome.MODULE_FAILURE,
                None,
                f"IPC request to {self._host}:{self._port} failed: {exc}",
            )
        finally:
            if writer is not None:
                writer.close()
                try:
                    await writer.wait_closed()
                except OSError:
                    pass
