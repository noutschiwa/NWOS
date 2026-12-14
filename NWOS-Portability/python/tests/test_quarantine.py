import json
from pathlib import Path
import tempfile
import unittest

from nwos_portable.quarantine import QuarantineService


class QuarantineServiceTests(unittest.TestCase):
    def test_quarantines_lists_and_restores_a_file(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            watched = root / "watched"
            watched.mkdir()
            source = watched / "invoice.pdf.exe"
            source.write_bytes(b"preserve these bytes")
            service = QuarantineService(root / "state", watched)

            quarantine_id = service.quarantine(source)

            self.assertEqual(32, len(quarantine_id))
            self.assertFalse(source.exists())
            self.assertEqual({quarantine_id: str(source)}, service.list_quarantined())
            held_files = list((root / "state" / "quarantine").glob("*.quarantined"))
            self.assertEqual(1, len(held_files))
            self.assertEqual(b"preserve these bytes", held_files[0].read_bytes())

            service.restore(quarantine_id)

            self.assertEqual(b"preserve these bytes", source.read_bytes())
            self.assertEqual({}, service.list_quarantined())
            self.assertEqual({}, json.loads((root / "state" / "quarantine" / "manifest.json").read_text()))

    def test_refuses_paths_outside_watched_directory_and_symbolic_links(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            watched = root / "watched"
            watched.mkdir()
            outside = root / "outside.exe"
            outside.write_text("outside", encoding="utf-8")
            service = QuarantineService(root / "state", watched)

            with self.assertRaises(ValueError):
                service.quarantine(outside)

            source = watched / "linked.exe"
            try:
                source.symlink_to(outside)
            except (OSError, NotImplementedError):
                self.skipTest("Symbolic links are unavailable in this environment")
            with self.assertRaises(FileNotFoundError):
                service.quarantine(source)
            self.assertTrue(outside.exists())

    def test_restore_never_overwrites_a_file_at_the_original_path(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            watched = root / "watched"
            watched.mkdir()
            source = watched / "example.exe"
            source.write_text("original", encoding="utf-8")
            service = QuarantineService(root / "state", watched)
            quarantine_id = service.quarantine(source)
            source.write_text("replacement", encoding="utf-8")

            with self.assertRaises(FileExistsError):
                service.restore(quarantine_id)

            self.assertEqual("replacement", source.read_text(encoding="utf-8"))
            self.assertEqual({quarantine_id: str(source)}, service.list_quarantined())

    def test_restore_rejects_invalid_and_unknown_ids(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            watched = root / "watched"
            watched.mkdir()
            service = QuarantineService(root / "state", watched)

            for quarantine_id in ("../manifest", "0" * 31, "A" * 32):
                with self.subTest(quarantine_id=quarantine_id), self.assertRaises(ValueError):
                    service.restore(quarantine_id)


if __name__ == "__main__":
    unittest.main()
