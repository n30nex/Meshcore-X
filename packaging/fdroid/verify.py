"""Check the unsigned Android candidate and emit a path-free review inventory."""

import hashlib
import json
import os
from pathlib import Path
import sys
import xml.etree.ElementTree as ET
from zipfile import ZipFile

from feed import read_lock
from metadata import APP, ROOT, git, version
from sources import PROJECTS, RELEASES
import bindings
import native_sqlite


def packages():
    locked = read_lock()
    inventory = {}
    projects = set()
    bound = set()
    for project in ("MC1.Android", "MC1.Windows", "MC1.Core", "MeshCore"):
        assets = ROOT / "src" / project / "obj/project.assets.json"
        data = json.loads(assets.read_text(encoding="utf-8-sig"))
        for key, spec in data["libraries"].items():
            name, ver = key.split("/", 1)
            if spec["type"] == "project":
                projects.add(name)
                if name.startswith("Xamarin."):
                    bound.add(key)
            if spec["type"] != "package":
                continue
            if key not in locked:
                raise ValueError("Unreviewed restore input " + key)
            if key in inventory:
                if spec["sha512"] != inventory[key]["nugetContentHash"]:
                    raise ValueError("Conflicting content for " + key)
                continue
            if name in PROJECTS or name.startswith(("SQLitePCLRaw.", "Xamarin.")) or name in {
                "Microsoft.Data.Sqlite.Core", "Avalonia.Desktop", "Avalonia.Win32",
                "System.IO.Ports", "System.Security.Cryptography.ProtectedData"
            }:
                raise ValueError(f"Unexpected prebuilt dependency {key}")
            path = next(Path(d) / spec["path"] for d in data["packageFolders"]
                        if (Path(d) / spec["path"]).is_dir())
            with next(path.glob("*.nupkg")).open("rb") as f:
                if hashlib.file_digest(f, "sha256").hexdigest() != locked[key]:
                    raise ValueError("Restored archive differs from reviewed bytes for " + key)
            xml = ET.parse(next(path.glob("*.nuspec"))).find("{*}metadata")
            repo = xml.find("{*}repository")
            license_text = xml.findtext("{*}license") or xml.findtext("{*}licenseUrl")
            inventory[key] = {
                "name": name,
                "version": ver,
                "archiveSha256": locked[key],
                "nugetContentHash": spec["sha512"],
                "license": license_text,
                "repository": repo.get("url") if repo is not None else xml.findtext("{*}projectUrl"),
                "revision": repo.get("commit") if repo is not None else None,
            }
    if bound != bindings.read_lock().keys():
        raise ValueError("Android support projects differ from the reviewed bindings")
    if inventory.keys() != locked.keys():
        raise ValueError(f"Unused package pins: {sorted(locked.keys() - inventory.keys())}")
    # The source generator is an analyzer. NuGet omits analyzer-only projects
    # from some target graphs, so verify it through its build output instead.
    generator = "CommunityToolkit.Mvvm.SourceGenerators"
    missing = (PROJECTS.keys() - {generator}) - projects
    if missing:
        raise ValueError(f"Unresolved source dependencies: {sorted(missing)}")
    generator_file = Path(os.environ["XCAN_SOURCE_ROOT"]) / generator / "bin/Release/net10.0" / (generator + ".dll")
    if not generator_file.is_file():
        raise ValueError("Missing source generator")
    return [inventory[k] for k in sorted(inventory)]


def check_output(folder, preview):
    name, code = version(preview)
    apk = folder / f"{APP}.apk"
    badging = (folder / "badging.txt").read_text(encoding="utf-8")
    for field in (f"name='{APP}'", f"versionCode='{code}'", f"versionName='{name}'",
                  "sdkVersion:'26'", "targetSdkVersion:'36'", "'arm64-v8a'", "'x86_64'",
                  "android.permission.BLUETOOTH_CONNECT", "android.permission.POST_NOTIFICATIONS"):
        if field not in badging:
            raise ValueError("Missing manifest field " + field)
    for denied in ("application-debuggable", "REQUEST_INSTALL_PACKAGES", "INSTALL_PACKAGES",
                   "QUERY_ALL_PACKAGES", "com.google.android.gms", "com.google.firebase"):
        if denied in badging:
            raise ValueError("Unexpected manifest field " + denied)

    with ZipFile(apk) as z:
        if z.testzip() or any(p.upper().endswith((".SF", ".RSA", ".DSA", ".EC")) and
                              p.upper().startswith("META-INF/") for p in z.namelist()):
            raise ValueError("Corrupt or signed APK")
        notices = {f"{repo.replace('/', '-')}-{ver}-{filename}"
                   for repo, (ver, *files) in RELEASES.items() for filename in files}
        for name_in_apk in notices | bindings.NOTICES.keys():
            original = (Path(os.environ["XCAN_SOURCE_ROOT"]) / "licenses" / name_in_apk).read_bytes()
            paths = [p for p in z.namelist() if p.startswith("assets/") and
                     p.endswith("/licenses/source/" + name_in_apk)]
            if not original or len(paths) != 1 or z.read(paths[0]) != original:
                raise ValueError("Upstream notice mismatch for " + name_in_apk)
        native = sorted(p for p in z.namelist() if p.endswith(".so"))
        for abi in ("arm64-v8a", "x86_64"):
            if native_sqlite.SOURCE_ID not in z.read(f"lib/{abi}/libe_sqlite3.so"):
                raise ValueError(f"Unexpected SQLite engine for {abi}")
    for project, assembly in (("MC1.Windows", "MeshCoreOne"), ("MC1.Core", "MC1.Core")):
        dll = ROOT / f"src/{project}/bin/Release/net10.0/{assembly}.dll"
        data = dll.read_bytes()
        for symbol in (b"ReleaseUpdates", b"WindowsPackageUpdate", b"RefreshReleaseAsync",
                       b"DownloadUpdateCommand", "api.github.com/repos/n30nex".encode("utf-16le")):
            if symbol in data:
                raise ValueError("Updater present in " + assembly)

    dependencies = packages()
    report = {
        "source": git("rev-parse", "HEAD"),
        "applicationId": APP,
        "versionName": name,
        "versionCode": code,
        "preview": preview,
        "sha256": hashlib.sha256(apk.read_bytes()).hexdigest(),
        "nativeLibraries": native,
        "sdkPacks": sorted(f"{p.parent.name}/{p.name}"
                           for p in (Path(os.environ["DOTNET_ROOT"]) / "packs").glob("*/*") if p.is_dir()),
        "sqlite": {"archive": native_sqlite.URL, "sha256": native_sqlite.DIGEST,
                   "sourceId": native_sqlite.SOURCE_ID.decode(), "ndk": native_sqlite.NDK},
        "builtFromSource": {k: {"repo": repo, "version": RELEASES[repo][0],
                                "commit": rev, "sha256": digest}
                            for k, (repo, rev, digest, _, _) in PROJECTS.items()},
        "androidBindings": {
            "repo": "dotnet/android-libraries", "commit": bindings.COMMIT, "sha256": bindings.SHA256,
            "kotlinCompatibility": {"revision": bindings.KOTLIN_FIX, "path": bindings.FIX_FILE,
                                    "sha256": bindings.FIX_SHA256},
            "artifacts": bindings.read_lock(),
        },
        "restoredPackagesIncludingBuildTools": dependencies,
    }
    (folder / "review.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(f"Checked {APP} {name}. {len(PROJECTS)} source projects, "
          f"{len(bindings.read_lock())} Android bindings, {len(dependencies)} restored packages for review.")


if __name__ == "__main__":
    check_output(Path(sys.argv[1]), sys.argv[2] == "true")
