from __future__ import annotations

from pathlib import Path
import sys
import zipfile


def main() -> int:
    if len(sys.argv) != 4:
        print(
            "Usage: build_payload_archive.py <ApplicationDir> <VersionFile> <OutputZip>",
            file=sys.stderr,
        )
        return 2

    application_directory = Path(sys.argv[1]).resolve()
    version_file = Path(sys.argv[2]).resolve()
    output_archive = Path(sys.argv[3]).resolve()
    if not application_directory.is_dir():
        raise RuntimeError(f"Application directory does not exist: {application_directory}")
    if not version_file.is_file():
        raise RuntimeError(f"Version file does not exist: {version_file}")

    output_archive.parent.mkdir(parents=True, exist_ok=True)
    if output_archive.exists():
        output_archive.unlink()

    payload_root = application_directory.parent
    with zipfile.ZipFile(
        output_archive,
        "w",
        compression=zipfile.ZIP_LZMA,
        compresslevel=9,
    ) as archive:
        for path in sorted(application_directory.rglob("*")):
            if path.is_file():
                archive.write(path, path.relative_to(payload_root).as_posix())
        archive.write(version_file, version_file.relative_to(payload_root).as_posix())

    print(f"Created compressed NWOS payload: {output_archive}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
