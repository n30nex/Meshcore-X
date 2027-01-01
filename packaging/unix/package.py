"""Create self-contained XCAN packages on a native Linux or macOS builder."""
import hashlib
import os
from pathlib import Path
import platform
import plistlib
import re
import shutil
import subprocess
import sys
import tarfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[2]
PERFORMANCE = os.environ.get("PerformancePreview", "").lower() == "true"
PATCH = os.environ.get("XcanPatchPreview", "").lower() == "true"
if PATCH and PERFORMANCE:
    raise SystemExit("Choose one preview profile")
PREVIEW = ET.parse(ROOT / 'Directory.Build.props').find("./PropertyGroup[@Label='XcanPatchPreview']")
NAME = (PREVIEW.findtext("Product").replace(" ", "-") if PATCH else
        "MeshCore-XCAN-Performance-Preview-8" if PERFORMANCE else "MeshCore-XCAN")
PROFILE = (PREVIEW.findtext("XcanProfile") if PATCH else
           "MeshCore-XCAN-1111PerformancePreview8" if PERFORMANCE else NAME)
PACKAGE = NAME.lower()
ICON = ROOT / "src/MC1.Windows/Assets/Xcan.png"
HERE = Path(__file__).resolve().parent
DIST = ROOT / "dist"


def run(*args):
    subprocess.run(args, check=True)


def git(*args):
    return subprocess.check_output(["git", *args], text=True).strip()


def sha(path):
    with path.open("rb") as stream:
        digest = hashlib.sha256()
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
        return digest.hexdigest()


def mac_bundle(payload, program, version, arch):
    app = payload / (NAME + ".app")
    resources = app / "Contents/Resources"
    resources.mkdir(parents=True)
    with (app / "Contents/Info.plist").open("wb") as plist:
        plistlib.dump(dict(
            CFBundleIdentifier=f"org.canadaverse.{PACKAGE}",
            CFBundleDisplayName=NAME, CFBundleName=NAME, CFBundleExecutable=NAME,
            CFBundlePackageType="APPL", CFBundleVersion=version,
            CFBundleShortVersionString=version, CFBundleIconFile="Xcan.icns",
            LSMinimumSystemVersion="14.0", NSHighResolutionCapable=True,
            NSBluetoothAlwaysUsageDescription="Find and connect to your MeshCore companion radio.",
            NSLocalNetworkUsageDescription="Connect to a MeshCore radio over your local network.",
        ), plist)
    icons = payload.parent / "Xcan.iconset"
    icons.mkdir()
    for logical in (16, 32, 128, 256, 512):
        for scale, suffix in [(1, ""), (2, "@2x")]:
            run("sips", "-Z", str(logical * scale), ICON, "--out",
                icons / f"icon_{logical}x{logical}{suffix}.png")
    run("iconutil", "-c", "icns", icons, "-o", resources / "Xcan.icns")
    helper = program / "xcan-ble"
    run("xcrun", "swiftc", "-swift-version", "5", "-O", "-target",
        f"{arch}-apple-macosx14.0", HERE / "ble.swift", "-o", helper)
    run("plutil", "-lint", app / "Contents/Info.plist")
    for item in sorted(program.iterdir()):
        if item.suffix == ".dylib" or item == helper:
            run("codesign", "--force", "--sign", "-", item)
    run("codesign", "--force", "--sign", "-", app)
    run("codesign", "--verify", "--deep", "--strict", "--verbose", app)


def linux_deb(payload, version, arch, path):
    root = payload.parent / "debian"
    install = root / "opt" / PACKAGE
    shutil.copytree(payload, install)
    target = root / "usr/bin" / PACKAGE
    target.parent.mkdir(parents=True)
    target.symlink_to(f"/opt/{PACKAGE}/{NAME}")
    desktop = root / f"usr/share/applications/org.canadaverse.{PACKAGE}.desktop"
    desktop.parent.mkdir(parents=True)
    desktop.write_text(f"""[Desktop Entry]
Type=Application
Name={NAME}
Comment=MeshCore radio companion with MeshCore Canada Beacon
Exec=/opt/{PACKAGE}/{NAME}
Icon={PACKAGE}
Terminal=false
Categories=Network;HamRadio;
""")
    icon = root / f"usr/share/icons/hicolor/256x256/apps/{PACKAGE}.png"
    icon.parent.mkdir(parents=True)
    shutil.copyfile(ICON, icon)
    control = root / "DEBIAN/control"
    control.parent.mkdir()
    control.write_text(f"""Package: {PACKAGE}
Version: {version}
Architecture: {arch}
Maintainer: Canadaverse <noreply@github.com>
Section: hamradio
Priority: optional
Depends: libc6, libstdc++6, libgcc-s1, libicu74 | libicu76 | libicu78 | libicu72, libssl3t64 | libssl3, zlib1g, libfontconfig1, libx11-6, libice6, libsm6, libxrandr2, libxrender1, libxext6, libxi6, libxcursor1
Recommends: bluez, python3-bleak (>= 0.21), fonts-noto-color-emoji, libsecret-tools, pulseaudio-utils | pipewire-bin | alsa-utils
Homepage: https://canadaverse.org/meshcore-xcan/
Description: Canadian MeshCore desktop companion
 Explore the mesh, inspect message routes and compare local and Beacon receptions.
""")
    run("dpkg-deb", "--root-owner-group", "-Zgzip", "--build", root, path)
    run("dpkg-deb", "--info", path)


def build(rid, *, from_intel=False):
    os.chdir(ROOT)
    mac = sys.platform == "darwin"
    arch = platform.machine()
    expected = {"x86_64": "x64", "arm64": "arm64", "aarch64": "arm64"}[arch]
    if from_intel:
        if not (mac and arch == "x86_64" and rid == "osx-arm64"):
            raise SystemExit("The secondary Apple silicon package requires an Intel Mac")
        arch, expected = "arm64", "arm64"
    if rid != ("osx-" if mac else "linux-") + expected or not (mac or sys.platform == "linux"):
        raise SystemExit("Use a native builder for " + rid)
    revision = git("rev-parse", "HEAD")
    if revision != os.environ.get("GITHUB_SHA", revision):
        raise SystemExit("Wrong checkout")
    run("git", "diff", "--quiet", "HEAD", "--")
    group = ("./PropertyGroup[@Label='XcanPatchPreview']" if PATCH else
             "./PropertyGroup[@Label='PerformancePreview']" if PERFORMANCE else "./PropertyGroup")
    version = ET.parse("Directory.Build.props").findtext(group + "/Version")
    numeric = version.split("-")[0]
    tracked = git("ls-files").splitlines()
    forbidden = r"(?i)(^|/)(\.tokensave/|\.env($|\.)|settings\.json$|secrets\.bin$|[^/]*\.(db(-.*)?|sqlite3?|mc1backup|log|pfx|p12|pem|key)$)"
    if any(re.search(forbidden, file) for file in tracked):
        raise SystemExit("Private file in tracked source")
    work = ROOT / "artifacts/unix" / rid
    work.mkdir(exist_ok=False, parents=True)
    DIST.mkdir(exist_ok=True)
    payload = work / NAME
    program = payload / f"{NAME}.app/Contents/MacOS" if mac else payload
    # Keep native assets next to the program so it works without executing anything in /tmp.
    run("dotnet", "publish", "src/MC1.Windows/MC1.Windows.csproj", "-c", "Release",
        "-f", "net10.0", "-r", rid, "--self-contained", "true", "-p:PublishSingleFile=true",
        "-p:DebugType=none", "-p:DebugSymbols=false", "-o", program)
    exe = program / NAME
    (program / "MeshCoreOne").rename(exe)
    exe.chmod(0o755)
    if mac:
        mac_bundle(payload, program, numeric, arch)
    else:
        shutil.copyfile(HERE / "ble.py", program / "ble.py")
        shutil.copyfile(ICON, program / "Xcan.png")
    run("git", "diff", "--quiet", "HEAD", "--")
    # Only committed files are eligible for the source ZIP and accompanying notices.
    run("git", "archive", "--format=zip", f"--prefix={NAME}-source/",
        f"--output={payload}/{NAME}-source.zip", revision)
    for file in tracked:
        if file.startswith("licenses/") or file in ("LICENSE", "THIRD-PARTY-NOTICES.md", "XCAN.md"):
            (payload / file).parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(file, payload / file)
    if PERFORMANCE or PATCH:
        (payload / "START-HERE.md").write_text(
            f"# {NAME}\n\nThis build keeps a separate {PROFILE} data folder. "
            "Close any other copy before connecting to the same radio.\n\n"
            + (f"Extract the ZIP and drag {NAME}.app into Applications. This Mac build is signed locally "
               "and has no Apple notarization. Verify the download checksum before opening it.\n" if mac else
               f"On Debian or Ubuntu, install the .deb or extract the archive and run ./{NAME}. "
               "Install python3-bleak for Bluetooth and use a desktop with X11 or XWayland.\n"))
    else:
        shutil.copyfile(HERE / "README.md", payload / "START-HERE.md")
    build_note = "Built for Apple silicon on an Intel Mac. Requires an Apple silicon launch test.\n" if from_intel else ""
    (payload / "BUILD.txt").write_text(
        f"{NAME} {version} desktop ({rid})\nSource commit {revision}\n"
        f"https://github.com/n30nex/Meshcore-X/tree/{revision}\n"
        f"{build_note}Community build without a publisher signature. See START-HERE.md.\n")
    files = sorted(p for p in payload.rglob("*") if p.is_file())
    (payload / "SHA256SUMS.txt").write_text("".join(f"{sha(p)}  {p.relative_to(payload)}\n" for p in files))
    prefix = f"{NAME}-{rid}"
    if mac:
        run("ditto", "-c", "-k", "--norsrc", "--keepParent", payload, DIST / (prefix + ".zip"))
    else:
        with tarfile.open(DIST / (prefix + ".tar.gz"), "w:gz", compresslevel=6) as archive:
            archive.add(payload, arcname=NAME)
        linux_deb(payload, numeric, "amd64" if expected == "x64" else "arm64", DIST / (prefix + ".deb"))
    for path in sorted(DIST.glob(prefix + ".*")):
        if path.suffix != ".sha256":
            checksum = f"{sha(path)}  {path.name}\n"
            (DIST / (path.name + ".sha256")).write_text(checksum)
            print(checksum, end="")
    if mac and not PATCH:
        run(sys.executable, "-IB", HERE.parent / "zip_download.py", DIST / (prefix + ".zip"), version)


if __name__ == "__main__":
    build(sys.argv[1], from_intel=sys.argv[2:] == ["--from-intel"])
