"""Exercise the actual packages on disposable CI hosts without a radio or pairing."""
import json
import os
import platform
from pathlib import Path
import subprocess
import sys
import tempfile
import time

from package import PATCH, NAME, PACKAGE, PROFILE, DIST, run, sha

if os.environ.get("GITHUB_ACTIONS") != "true":
    raise SystemExit("Run on a fresh Actions runner only.")

rid = sys.argv[1]
mac = rid.startswith("osx")
work = Path(tempfile.mkdtemp())
for checksum in DIST.glob(f"{NAME}-{rid}.*.sha256"):
    digest, filename = checksum.read_text().split()
    assert digest == sha(DIST / filename)
if mac:
    if PATCH:  # The preview name already includes the version. It has no updater alias.
        manual = DIST / f"{NAME}-{rid}.zip"
    else:
        manual, = DIST.glob(f"{NAME}-*-{rid}.zip")
    expected = sha(DIST / f"{NAME}-{rid}.zip")
    assert sha(manual) == expected
    assert manual.with_suffix(".zip.sha256").read_text().split() == [expected, manual.name]
    run("ditto", "-x", "-k", manual, work)
    payload = work / NAME
    app = payload / (NAME + ".app")
    run("codesign", "--verify", "--deep", "--strict", "--verbose", app)
    exe = app / "Contents/MacOS" / NAME
    helper = [exe.with_name("xcan-ble")]
    target = "arm64" if rid == "osx-arm64" else "x86_64"
    for binary in (exe, *helper, *exe.parent.glob("*.dylib")):
        run("xcrun", "lipo", binary, "-verify_arch", target)
else:
    run("tar", "xzf", DIST / f"{NAME}-{rid}.tar.gz", "-C", work)
    run("dpkg-deb", "-x", DIST / f"{NAME}-{rid}.deb", work / "deb")
    payload = work / NAME
    run("diff", "-r", payload, work / "deb/opt" / PACKAGE)
    exe = payload / NAME
    helper = ["/usr/bin/python3", "-I", "-B", payload / "ble.py"]
    run("/usr/bin/python3", "-I", "-c", "from bleak import BleakClient, BleakScanner")
assert os.access(exe, os.X_OK)
assert os.environ["GITHUB_SHA"] in (payload / "BUILD.txt").read_text()
for line in (payload / "SHA256SUMS.txt").read_text().splitlines():
    expected, filename = line.split("  ", 1)
    assert sha(payload / filename) == expected, filename

if sys.argv[2:] == ["--from-intel"]:
    # Only the extra build on the Intel host stops here. The native jobs launch as usual.
    assert mac and platform.machine() == "x86_64" and rid == "osx-arm64"
    assert "Built for Apple silicon on an Intel Mac" in (payload / "BUILD.txt").read_text()
    print("Verified the arm64 ZIP, binaries, checksums and code signature on Intel. No arm64 launch.")
    sys.exit(0)

# Invalid ID must fail before any Bluetooth API or permissions request.
probe = subprocess.run([*helper, "connect", "not-a-radio"], input=b"", capture_output=True, timeout=10)
assert probe.returncode == 1 and json.loads(probe.stdout)["event"] == "error", probe
home = work / "blank-home"
(home / ".config").mkdir(parents=True)
(home / "Library/Application Support").mkdir(parents=True)
env = dict(os.environ, HOME=str(home), XDG_CONFIG_HOME=str(home / ".config"))
# macOS can resolve Application Support through the logged-in runner account,
# even with a temporary HOME. Only accept a new profile on this disposable host.
parents = [home / ".config", home / "Library/Application Support"]
if mac:
    parents.extend([Path.home() / "Library/Application Support", Path.home() / ".config"])
profiles = [p / PROFILE for p in parents]
stable = [p / "MeshCore-XCAN" for p in parents if not (p / "MeshCore-XCAN").exists()]
if any(p.exists() for p in profiles):
    raise RuntimeError("Expected a fresh profile on a disposable test runner")
process = subprocess.Popen([exe], env=env, cwd=home)
try:
    for _ in range(60):
        if process.poll() is not None:
            raise RuntimeError(f"Startup failed with {process.returncode}")
        logs = [log for p in profiles for log in (p / "logs").glob("mc1-*.log")]
        if any("Ready in " in log.read_text() for log in logs):
            print("The packaged app opened and finished layout on", rid)
            break
        time.sleep(1)
    else:
        raise RuntimeError(f"Startup check timed out. Found {len(logs)} logs under the clean profile.")
    time.sleep(5)
    assert process.poll() is None and not any((p / "logs/crash.log").exists() for p in profiles)
    if NAME != "MeshCore-XCAN":
        assert not any(p.exists() for p in stable), "Preview unexpectedly created a stable profile"
finally:
    if process.poll() is None:
        process.terminate()
        process.wait(timeout=10)
