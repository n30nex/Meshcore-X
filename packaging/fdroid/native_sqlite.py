"""Build the same SQLite revision for Android and host-side integration tests."""

import argparse
from hashlib import sha256
import io
import os
from pathlib import Path
import subprocess
import sys
import urllib.request
from zipfile import ZipFile

NAME = "sqlite-amalgamation-3530300"
URL = f"https://www.sqlite.org/2026/{NAME}.zip"
DIGEST = "646421e12aac110282ef8cc68f1a62d4bb15fc7b8f09da0b53e29ee690500431"
SOURCE_ID = b"2026-06-26 20:14:12 d4c0e51e4aeb96955b99185ab9cde75c339e2c29c3f3f12428d364a10d782c62"
FEATURES = ("COLUMN_METADATA", "FTS3", "FTS3_PARENTHESIS", "FTS4", "FTS5",
            "GEOPOLY", "MATH_FUNCTIONS", "PREUPDATE_HOOK", "RTREE", "SESSION", "SNAPSHOT")
NDK = "28.2.13676358"


def build(root, cache, host):
    if cache:
        archive = (cache / (NAME + ".zip")).read_bytes()
    else:
        with urllib.request.urlopen(URL, timeout=120) as response:
            archive = response.read(8 * 1024 * 1024)
    if sha256(archive).hexdigest() != DIGEST:
        raise ValueError("SQLite source digest mismatch")
    if not cache:
        (root / "source-archives").mkdir(exist_ok=True, parents=True)
        (root / "source-archives" / (NAME + ".zip")).write_bytes(archive)
    with ZipFile(io.BytesIO(archive)) as z:
        source = z.read(NAME + "/sqlite3.c")
    if SOURCE_ID not in source:
        raise ValueError("SQLite revision mismatch")
    root.mkdir(exist_ok=True, parents=True)
    c = root / "sqlite3.c"
    c.write_bytes(source)
    flags = ["-O2", "-shared", "-DSQLITE_THREADSAFE=1", "-DSQLITE_DEFAULT_FOREIGN_KEYS=1",
             "-DSQLITE_DQS=0", "-DSQLITE_DEFAULT_RECURSIVE_TRIGGERS=1",
             *["-DSQLITE_ENABLE_" + feature for feature in FEATURES]]
    if host:
        if sys.platform == "win32":
            subprocess.run(["gcc", *flags, "-DSQLITE_API=__declspec(dllexport)", str(c),
                            "-o", str(root / "e_sqlite3.dll")], check=True)
        elif sys.platform == "linux":
            subprocess.run(["cc", *flags, "-fPIC", str(c), "-ldl", "-lm", "-pthread",
                            "-o", str(root / "libe_sqlite3.so")], check=True)
        else:
            raise ValueError("Host checks support Linux and Windows")
        return

    home = Path(os.environ["ANDROID_HOME"])
    ndk = Path(os.environ.get("ANDROID_NDK_HOME") or home / "ndk" / NDK)
    if NDK not in (ndk / "source.properties").read_text():
        raise ValueError("Select Android NDK r28c")
    clang = ndk / "toolchains/llvm/prebuilt/linux-x86_64/bin/clang"
    for abi, triple in (("arm64-v8a", "aarch64-linux-android26"), ("x86_64", "x86_64-linux-android26")):
        output = root / "lib" / abi / "libe_sqlite3.so"
        output.parent.mkdir(parents=True, exist_ok=True)
        subprocess.run([str(clang), "--target=" + triple, *flags, "-fPIC", "-fstack-protector-strong",
                        "-D_FORTIFY_SOURCE=2", "-Wl,-z,relro,-z,now,-z,noexecstack,-z,defs",
                        "-Wl,-soname,libe_sqlite3.so", "-Wl,-z,max-page-size=16384", "-s",
                        str(c), "-ldl", "-lm", "-o", str(output)], check=True)
        print(abi, output.name, sha256(output.read_bytes()).hexdigest())


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("root", type=Path)
    cli.add_argument("--cache", type=Path)
    cli.add_argument("--host", action="store_true", help="Compile the library for the local test process")
    args = cli.parse_args()
    build(args.root, args.cache, args.host)
