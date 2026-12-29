"""Add a versioned manual download alongside the desktop updater's original ZIP."""
import hashlib
from pathlib import Path
import re
import shutil
import sys


def download_name(filename: str, version: str) -> str:
    # Release tags omit the internal build suffix and a zero patch (e.g. 1.11).
    # Preserve preview identifiers so successive test builds remain distinct.
    if not re.fullmatch(r"\d+\.\d+(?:\.\d+)?(?:-[a-zA-Z0-9]+(?:\.[a-zA-Z0-9]+)*)?", version):
        raise ValueError("Invalid desktop version")
    label = re.sub(r"-xcan\.\d+$", "", version)
    label = re.sub(r"^(\d+\.\d+)\.0$", r"\1", label)
    if not re.fullmatch(r"MeshCore-XCAN-(?:osx-arm64|(?:[A-Za-z0-9.]+-)*x64)\.zip", filename):
        raise ValueError("Expected an XCAN desktop ZIP")
    return filename.replace("MeshCore-XCAN-", f"MeshCore-XCAN-{label}-", 1)


def digest(path: Path) -> str:
    result = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            result.update(block)
    return result.hexdigest()


def add_download(archive: Path, version: str) -> Path:
    download = archive.with_name(download_name(archive.name, version))
    expected = digest(archive)
    if archive.with_suffix(".zip.sha256").read_text(encoding="ascii").split() != [expected, archive.name]:
        raise ValueError("Original ZIP checksum or filename mismatch")

    # Copy the finished package. Repacking could change signatures or timestamps.
    with download.open("xb") as output, archive.open("rb") as source:
        shutil.copyfileobj(source, output)
    if digest(download) != expected:
        raise ValueError("Versioned download differs from the updater ZIP")
    with download.with_suffix(".zip.sha256").open("x", encoding="ascii", newline="\n") as checksum:
        checksum.write(f"{expected}  {download.name}\n")
    return download


if __name__ == "__main__":
    print(add_download(Path(sys.argv[1]), sys.argv[2]).name)
