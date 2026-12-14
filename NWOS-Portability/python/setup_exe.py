from __future__ import annotations

import sys
import os
from pathlib import Path

import install_nwos
import install_full_desktop
from nwos_portable.desktop import main as run_desktop
from nwos_portable.host import main as run_service


def main() -> int:
    arguments = sys.argv[1:]
    if arguments == ["--run-service"]:
        os.environ.setdefault(
            "NWOS_PORTABLE_INSTALL_DIR",
            str(Path(sys.executable).resolve().parent),
        )
        run_service()
        return 0
    if arguments == ["--run-ui"]:
        return run_desktop()
    if arguments and arguments[0] == "--portable":
        portable_arguments = arguments[1:]
        if "--uninstall" not in portable_arguments and "--launch" not in portable_arguments:
            portable_arguments.append("--launch")
        return install_nwos.main(portable_arguments)
    if not arguments:
        return install_full_desktop.main()
    return install_full_desktop.main(arguments)


if __name__ == "__main__":
    raise SystemExit(main())
