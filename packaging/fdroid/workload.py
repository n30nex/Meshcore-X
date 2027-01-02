"""Pin the workload input bytes and verify both signatures before SDK installation."""
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import hashlib
import json
import os
import re
import subprocess
import sys
from xml.etree import ElementTree as ET
from zipfile import ZipFile

LOCK = Path(__file__).with_name("workload.lock.json")
FINGERPRINT = re.compile(r"[A-F0-9]{64}")
PACKAGE = re.compile(r"Microsoft\.[A-Za-z0-9._-]+")


def read_lock():
    data = json.loads(LOCK.read_text(encoding="utf8"))
    packages = data["packages"]
    if len(packages) != 33 or data["sdk"] != "10.0.405":
        raise ValueError("Unexpected .NET SDK or workload count")
    seen = set()
    for p in packages:
        n = p["id"]
        v = p["version"]
        if (not PACKAGE.fullmatch(n) or not re.fullmatch(r"\d+\.\d+\.\d+", v)
                or not re.fullmatch(r"[a-f0-9]{64}", p["sha256"])
                or not FINGERPRINT.fullmatch(p["author"])
                or not FINGERPRINT.fullmatch(data["repository"])
                or (n.lower(), v) in seen):
            raise ValueError("Invalid or duplicate workload lock entry")
        seen.add((n.lower(), v))
    return data


def filename(p):
    return p["id"] + "." + p["version"] + ".nupkg"


def check_bytes(file, p):
    with file.open("rb") as stream:
        if file.is_symlink() or hashlib.file_digest(stream, "sha256").hexdigest() != p["sha256"]:
            raise ValueError("Workload hash mismatch: " + file.name)


def verify(file, p, repository):
    check_bytes(file, p)
    with ZipFile(file) as z:
        [spec] = [n for n in z.namelist() if n.endswith(".nuspec") and "/" not in n]
        metadata = ET.fromstring(z.read(spec)).find("{*}metadata")
        if (metadata.findtext("{*}id").lower() != p["id"].lower()
                or metadata.findtext("{*}version") != p["version"]
                or metadata.find("{*}repository").get("commit") != p["commit"]
                or metadata.findtext("{*}license") != p["license"]):
            raise ValueError("Workload metadata mismatch: " + file.name)
    cmd = ["dotnet", "nuget", "verify", str(file), "--all", "--certificate-fingerprint",
           p["author"], "--verbosity", "normal"]
    result = subprocess.run(cmd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                            env=dict(os.environ, DOTNET_CLI_UI_LANGUAGE="en-US"), text=True)
    # Require an author signature plus the repository countersignature. A valid
    # signature from just one signer must not satisfy both checks.
    logs = result.stdout
    authors = re.findall(r"Verifying the author primary signature with certificate:\s+"
                         r"Subject Name: CN=Microsoft Corporation,[^\n]+\s+SHA1 hash: \w+\s+"
                         r"SHA256 hash: ([A-F0-9]{64})", logs)
    repos = re.findall(r"Verifying the repository countersignature with certificate:\s+"
                       r"Subject Name: CN=NuGet\.org Repository by Microsoft,[^\n]+\s+"
                       r"SHA1 hash: \w+\s+SHA256 hash: ([A-F0-9]{64})", logs)
    if (result.returncode or authors != [p["author"]] or repos != [repository]
            or "Successfully verified package" not in logs
            or re.search(r"\bNU3[0-9]{3}\b", logs)):
        print(logs, file=sys.stderr)
        raise ValueError("NuGet signature verification failed: " + file.name)


def prepare(dest):
    data = read_lock()
    dest.mkdir(mode=0o700)
    if subprocess.check_output(["dotnet", "--version"], text=True).strip() != data["sdk"]:
        raise ValueError("Unexpected SDK")

    def fetch(p):
        file = dest / filename(p)
        url = "https://api.nuget.org/v3-flatcontainer/{}/{}/{}".format(
            p["id"].lower(), p["version"], file.name.lower())
        subprocess.run(["curl", "--proto", "=https", "-fsSL", "--retry", "3",
                        "--max-time", "360", url, "-o", str(file)], check=True)
        verify(file, p, data["repository"])
        file.chmod(0o444)

    with ThreadPoolExecutor(max_workers=3) as pool:
        list(pool.map(fetch, data["packages"]))
    if {f.name for f in dest.iterdir()} != {filename(p) for p in data["packages"]}:
        raise ValueError("Unexpected files in workload feed")
    print("Verified Microsoft author and NuGet repository signatures, package identity "
          "and SHA-256 for all 33 workload inputs before installation.", flush=True)
    # A clean temporary DOTNET_ROOT, home and package cache are set by build.sh.
    # The SDK's Linux workload installer does not itself check these signatures.
    config = dest.parent / "workload.config"
    root = ET.fromstring("<configuration><packageSources><clear/></packageSources></configuration>")
    ET.SubElement(root.find("packageSources"), "add", key="verified", value=str(dest))
    ET.ElementTree(root).write(config, encoding="utf-8")
    subprocess.run(["dotnet", "workload", "install", "android", "--skip-manifest-update",
                    "--configfile", str(config), "--source", str(dest)], check=True)
    for p in data["packages"]:
        check_bytes(dest / filename(p), p)


if __name__ == "__main__":
    prepare(Path(sys.argv[1]).resolve())
