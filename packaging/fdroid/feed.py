"""Stage just the reviewed .nupkg archives, failing closed on any byte change."""

import argparse
from concurrent.futures import ThreadPoolExecutor
from hashlib import file_digest
import json
from pathlib import Path
import re
import shutil
import subprocess

LOCK = Path(__file__).with_name("nuget.lock.json")


def read_lock():
    entries = json.loads(LOCK.read_text(encoding="utf-8"))
    if not entries:
        raise ValueError("Expected reviewed NuGet inputs")
    for name, digest in entries.items():
        if not re.fullmatch(r"[A-Za-z0-9_][A-Za-z0-9._-]*/[0-9]+(?:\.[0-9]+){2,3}", name):
            raise ValueError("Unexpected package id/version " + name)
        if not re.fullmatch("[a-f0-9]{64}", digest):
            raise ValueError("Unexpected digest for " + name)
    return entries


def stage(folder, cache=None):
    entries = read_lock()
    folder.mkdir(parents=True, exist_ok=False)

    def fetch(key):
        name, version = key.lower().split("/")
        filename = f"{name}.{version}.nupkg"
        target = folder / filename
        if cache:
            shutil.copyfile(cache / name / version / filename, target)
        else:
            url = f"https://api.nuget.org/v3-flatcontainer/{name}/{version}/{filename}"
            subprocess.run(["curl", "--proto", "=https", "-fsSL", "--retry", "3",
                            "--max-time", "180", "-o", target, url], check=True)
        with target.open("rb") as f:
            digest = file_digest(f, "sha256").hexdigest()
        if digest != entries[key]:
            target.unlink()
            raise ValueError("Archive checksum mismatch for " + key)

    with ThreadPoolExecutor(max_workers=4) as pool:
        list(pool.map(fetch, entries))
    print(f"Prepared {len(entries)} verified app restore inputs.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--cache", type=Path, help="Read only from a local NuGet packages folder")
    args = parser.parse_args()
    stage(args.folder, args.cache)
