import asyncio
import os


def start() -> None:
    os.environ["NWOS_OPEN_WEB_UI"] = "0"
    from nwos_portable.host import run_host

    asyncio.run(run_host())
