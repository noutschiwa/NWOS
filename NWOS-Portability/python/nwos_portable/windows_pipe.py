from __future__ import annotations

import asyncio
from dataclasses import replace
import json
import logging
import os
from typing import Any

from .cardinal import EXTERNAL_CALLER_IDENTITY, TaskRouter
from .contracts import (
    MAX_MESSAGE_BYTES,
    ModuleMessage,
    decode_frame,
    encode_frame,
)


DEFAULT_PIPE_NAME = r"\\.\pipe\NWOS.Cardinal"
MAX_CONCURRENT_CLIENTS = 16
DEFAULT_REQUEST_TIMEOUT = 60.0


class CardinalNamedPipeServer:
    """Windows named-pipe transport for the shared NWOS JSON frame contract."""

    def __init__(
        self,
        router: TaskRouter,
        pipe_name: str = DEFAULT_PIPE_NAME,
        logger: logging.Logger | None = None,
        max_concurrent_clients: int = MAX_CONCURRENT_CLIENTS,
        request_timeout: float = DEFAULT_REQUEST_TIMEOUT,
    ) -> None:
        if not isinstance(pipe_name, str) or not pipe_name.startswith("\\\\.\\pipe\\"):
            raise ValueError("pipe_name must be a local Windows named pipe")
        if type(max_concurrent_clients) is not int or max_concurrent_clients < 1:
            raise ValueError("max_concurrent_clients must be a positive integer")
        if request_timeout <= 0:
            raise ValueError("request_timeout must be positive")
        self._router = router
        self._pipe_name = pipe_name
        self._logger = logger or logging.getLogger(__name__)
        self._request_timeout = request_timeout
        self._max_concurrent_clients = max_concurrent_clients
        self._active_clients = 0
        self._tasks: set[asyncio.Task[None]] = set()
        self._server: Any | None = None

    async def start(self) -> None:
        if os.name != "nt":
            raise OSError("The NWOS named-pipe transport is available only on Windows")
        if self._server is not None:
            raise RuntimeError("Cardinal named-pipe server is already running")

        loop = asyncio.get_running_loop()
        start_serving_pipe = getattr(loop, "start_serving_pipe", None)
        if start_serving_pipe is None:
            raise RuntimeError("The active asyncio event loop does not support Windows named pipes")
        servers = await start_serving_pipe(self._create_protocol, self._pipe_name)
        self._server = servers[0]
        self._logger.info("Cardinal compatibility pipe listening on %s.", self._pipe_name)

    async def close(self) -> None:
        server, self._server = self._server, None
        if server is None:
            return
        server.close()
        tasks = tuple(self._tasks)
        for task in tasks:
            task.cancel()
        if tasks:
            await asyncio.gather(*tasks, return_exceptions=True)

    def _create_protocol(self) -> asyncio.StreamReaderProtocol:
        reader = asyncio.StreamReader(limit=MAX_MESSAGE_BYTES + 4)
        return asyncio.StreamReaderProtocol(reader, self._client_connected)

    def _client_connected(
        self,
        reader: asyncio.StreamReader,
        writer: asyncio.StreamWriter,
    ) -> None:
        if self._active_clients >= self._max_concurrent_clients:
            self._logger.warning("Rejected Cardinal pipe client: concurrency limit reached.")
            writer.close()
            return
        self._active_clients += 1
        task = asyncio.create_task(self._handle_client(reader, writer))
        self._tasks.add(task)
        task.add_done_callback(self._tasks.discard)

    async def _handle_client(
        self,
        reader: asyncio.StreamReader,
        writer: asyncio.StreamWriter,
    ) -> None:
        try:
            header = await asyncio.wait_for(reader.readexactly(4), self._request_timeout)
            length = int.from_bytes(header, "little", signed=True)
            if length < 0 or length > MAX_MESSAGE_BYTES:
                raise ValueError(f"invalid IPC message length: {length}")
            payload = await asyncio.wait_for(
                reader.readexactly(length),
                self._request_timeout,
            )
            request = ModuleMessage.from_json(decode_frame(header + payload))
            request = replace(request, source_module_id=EXTERNAL_CALLER_IDENTITY)
            result = await asyncio.wait_for(
                self._router.route(request),
                self._request_timeout,
            )
            response = json.dumps(
                result.to_dict(),
                separators=(",", ":"),
                ensure_ascii=False,
            ).encode("utf-8")
            writer.write(encode_frame(response))
            await asyncio.wait_for(writer.drain(), self._request_timeout)
        except asyncio.IncompleteReadError:
            self._logger.debug("Cardinal pipe client disconnected before sending a complete frame.")
        except TimeoutError:
            self._logger.warning("Cardinal pipe client timed out while sending a request.")
        except (ValueError, UnicodeDecodeError, json.JSONDecodeError) as error:
            self._logger.warning("Rejected invalid Cardinal pipe request: %s", error)
        except asyncio.CancelledError:
            raise
        except Exception:
            self._logger.exception("Failed to process Cardinal named-pipe request.")
        finally:
            self._active_clients -= 1
            writer.close()
            try:
                await writer.wait_closed()
            except OSError:
                self._logger.debug("Cardinal pipe connection closed with a pipe error.")
