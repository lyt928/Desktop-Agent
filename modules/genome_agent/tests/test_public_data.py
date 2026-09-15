import hashlib
import importlib.util
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

SPEC = importlib.util.spec_from_file_location("manage_public_data", Path(__file__).resolve().parents[1] / "scripts/manage_public_data.py")
manager = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(manager)


class Response(io.BytesIO):
    def __init__(self, data):
        super().__init__(data)
        self.headers = {"Content-Length": str(len(data))}

    def geturl(self):
        return "https://example.org/data.json"


class PublicDataTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.entry = dict(id="test", path="test/data.json", url="https://example.org/data.json",
                          format="json", release="test")

    def test_download_receipt_skip_and_corruption(self):
        with patch.object(manager, "urlopen", return_value=Response(b'{"test": true}')) as network:
            self.assertEqual(manager.fetch(self.entry, self.root)["status"], "downloaded")
            self.assertEqual(manager.fetch(self.entry, self.root)["status"], "verified")
            self.assertEqual(network.call_count, 1)
        (self.root / self.entry["path"]).write_bytes(b"corruption")
        with self.assertRaisesRegex(ValueError, "integrity"):
            manager.verify(self.entry, self.root)

    def test_size_limit_cleans_partial(self):
        self.entry["max_bytes"] = 2
        with patch.object(manager, "urlopen", return_value=Response(b"123")):
            with self.assertRaisesRegex(ValueError, "size limit"):
                manager.fetch(self.entry, self.root)
        self.assertFalse(list(self.root.rglob("*.part")))
        self.assertFalse((self.root / self.entry["path"]).exists())

    def test_checksum_mismatch_rejects(self):
        with patch.object(manager, "provider_checksum", return_value="0" * 32), \
             patch.object(manager, "urlopen", return_value=Response(b"{}")):
            with self.assertRaisesRegex(ValueError, "MD5"):
                manager.fetch(self.entry, self.root)
        self.assertFalse(list(self.root.rglob("*.part")))

    def test_existing_unmanaged_file_never_overwritten(self):
        path = self.root / self.entry["path"]
        path.parent.mkdir()
        path.write_bytes(b"original")
        with self.assertRaises(FileNotFoundError):
            manager.fetch(self.entry, self.root)
        self.assertEqual(path.read_bytes(), b"original")

    def test_path_traversal_rejected(self):
        self.entry["path"] = "../outside.json"
        with self.assertRaisesRegex(ValueError, "escapes"):
            manager.target(self.entry, self.root)


if __name__ == "__main__":
    unittest.main()
