"""Fast guard checks. Run with python3 -B packaging/fdroid/test_reproducible.py."""
import hashlib
from pathlib import Path
import struct
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch
from zipfile import ZipFile

import reproducible
import workload
from verify import check_identity


def table(order):
    """Two equivalent Android value pools, including a resource reference."""
    values = b"".join(b"\1\1" + value + b"\0" for value in order)
    pool = struct.pack("<HH8I", 1, 28, 36 + len(values), 2, 0, 256, 36, 0, 0, 4) + values
    entry = struct.pack("<HHIHBBI", 8, 0, 0, 8, 0, 3, order.index(b"b"))
    chunk = struct.pack("<HHIIIII", 0x201, 20, 40, 1, 1, 24, 0) + entry
    package = struct.pack("<HHI", 0x200, 8, 8 + len(chunk)) + chunk
    return struct.pack("<HHII", 2, 12, 12 + len(pool) + len(package), 1) + pool + package


class Reproducibility(unittest.TestCase):
    def test_report_matches_manifest(self):
        report = dict(applicationId="org.example", versionName="1.2.3", versionCode=123)
        badging = "package: name='org.example' versionCode='123' versionName='1.2.3' platformBuildVersionName='16'"
        check_identity(report, badging)
        for field, value in (("versionName", "assembly.dll"), ("versionCode", 122), ("applicationId", "other")):
            with self.assertRaisesRegex(ValueError, "manifest"):
                check_identity({**report, field: value}, badging)

    def test_resource_references_and_order(self):
        first = table([b"a", b"b"])
        second = table([b"b", b"a"])
        self.assertEqual(first, reproducible.resource_table(second))
        self.assertEqual(first, reproducible.resource_table(first))
        with self.assertRaises(ValueError):
            reproducible.resource_table(second[:-1])

    def test_unsigned_apk(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            for name, reverse in (("one", False), ("two", True)):
                with ZipFile(root / name, "x") as z:
                    entries = [("resources.arsc", table(sorted([b"a", b"b"], reverse=reverse))),
                               ("AndroidManifest.xml", b"unchanged")]
                    for key, value in sorted(entries, reverse=reverse):
                        z.writestr(key, value)
                reproducible.normalize(root / name, root / (name + ".apk"))
            self.assertEqual((root / "one.apk").read_bytes(), (root / "two.apk").read_bytes())
            with ZipFile(root / "one", "a") as z:
                z.writestr("META-INF/CERT.RSA", b"signature marker")
            with self.assertRaisesRegex(ValueError, "signed"):
                reproducible.normalize(root / "one", root / "signed.apk")

    def test_workload_digest_before_install(self):
        self.assertEqual(len(workload.read_lock()["packages"]), 33)
        with TemporaryDirectory() as folder, patch("workload.subprocess.run") as runner:
            file = Path(folder) / "changed.nupkg"
            file.write_bytes(b"corrupted")
            with self.assertRaisesRegex(ValueError, "hash mismatch"):
                workload.verify(file, {"sha256": hashlib.sha256(b"expected").hexdigest()}, "")
            runner.assert_not_called()


if __name__ == "__main__":
    unittest.main()
