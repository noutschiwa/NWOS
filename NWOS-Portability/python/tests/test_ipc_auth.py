import os
from pathlib import Path
import tempfile
import unittest

from nwos_portable import load_or_create_secret


class IpcAuthTests(unittest.TestCase):
    def test_secret_is_stable_and_private(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "ipc-auth.bin"

            first = load_or_create_secret(path)
            second = load_or_create_secret(path)

            self.assertEqual(32, len(first))
            self.assertEqual(first, second)
            if os.name != "nt":
                self.assertEqual(0o600, path.stat().st_mode & 0o777)

    def test_rejects_corrupted_secret_file(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "ipc-auth.bin"
            path.write_bytes(b"not-a-valid-secret")

            with self.assertRaises(ValueError):
                load_or_create_secret(path)


if __name__ == "__main__":
    unittest.main()
