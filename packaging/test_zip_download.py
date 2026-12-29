import hashlib
from pathlib import Path
import tempfile
import unittest
import zipfile

from zip_download import add_download, download_name


class DesktopDownloads(unittest.TestCase):
    def test_manual_download_is_the_same_package_with_its_own_checksum(self):
        with tempfile.TemporaryDirectory() as directory:
            for target in ("x64", "osx-x64", "osx-arm64"):
                with self.subTest(target=target):
                    original = Path(directory) / f"MeshCore-XCAN-{target}.zip"
                    with zipfile.ZipFile(original, "w") as package:
                        package.writestr("MeshCore-XCAN/BUILD.txt", target)
                    payload = original.read_bytes()
                    expected = hashlib.sha256(payload).hexdigest()
                    original.with_suffix(".zip.sha256").write_bytes(f"{expected}  {original.name}\r\n".encode())
                    manual = add_download(original, "1.11.1-xcan.1")
                    self.assertEqual(manual.name, f"MeshCore-XCAN-1.11.1-{target}.zip")
                    for archive in (manual, original):
                        self.assertEqual(archive.read_bytes(), payload)
                        self.assertEqual(archive.with_suffix(".zip.sha256").read_text().split(),
                                         [expected, archive.name])

    def test_release_and_preview_labels(self):
        name = "MeshCore-XCAN-x64.zip"
        self.assertEqual(download_name(name, "1.12.0-xcan.1"), "MeshCore-XCAN-1.12-x64.zip")
        self.assertEqual(download_name(name, "1.12.10-xcan.1"), "MeshCore-XCAN-1.12.10-x64.zip")
        self.assertEqual(download_name(name, "1.12.0-xcan.preview.2"), "MeshCore-XCAN-1.12.0-xcan.preview.2-x64.zip")
        with self.assertRaises(ValueError):
            download_name(name, "1.12/other")

    def test_bad_input_does_not_create_a_download(self):
        with tempfile.TemporaryDirectory() as directory:
            original = Path(directory) / "MeshCore-XCAN-x64.zip"
            original.write_bytes(b"payload")
            for bad in (f"{'0' * 64}  {original.name}", f"{hashlib.sha256(b'payload').hexdigest()}  other.zip"):
                original.with_suffix(".zip.sha256").write_text(bad)
                with self.assertRaises(ValueError):
                    add_download(original, "1.12")
                self.assertEqual(list(original.parent.glob("*.zip")), [original])


if __name__ == "__main__":
    unittest.main()
