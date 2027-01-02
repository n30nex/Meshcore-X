"""Check the unsigned Android candidate and emit a path-free review inventory."""

import hashlib
import json
import os
from pathlib import Path
import sys
import struct
from zipfile import ZipFile

import graphics
import native_graphics
from metadata import APP, ROOT, version
from sources import PROJECTS, RELEASES
import bindings
import native_sqlite
import runtime_audit
import workload
import reproducible


def check_sources():
    # Check the full graph, including build tools excluded from the app graph.
    root = Path(os.environ["XCAN_SOURCE_ROOT"])
    dependencies = set(PROJECTS) | graphics.PROJECTS.keys() | graphics.TOOLS.keys()
    bound = bindings.read_lock()
    expected = dependencies | {p.split("/")[0] for p in bound}
    projects = {"MC1.Android", "MC1.Windows", "MC1.Core", "MeshCore"}
    paths = [ROOT / "src" / p / "obj/project.assets.json" for p in projects]
    for folder in (root, root / "bindings", root / "graphics"):
        paths.extend(folder.glob("*/obj/project.assets.json"))
    resolved = set()
    for path in paths:
        data = json.loads(path.read_text(encoding="utf-8-sig"))
        if set(data["project"]["restore"]["sources"]) != {os.environ["XCAN_EMPTY_FEED"]}:
            raise ValueError("Unexpected app restore source for " + path.parent.parent.name)
        for key, spec in data["libraries"].items():
            if spec["type"] != "project":
                raise ValueError("Unexpected prebuilt input " + key)
        if path.parent.parent.name == "MC1.Android":
            jars = {k for k in data["libraries"] if k.startswith("Xamarin.")}
            if jars != bound.keys():
                raise ValueError("Unexpected Android support projects")
        resolved.add(path.parent.parent.name)
    if resolved != expected | projects:
        raise ValueError(f"Source project graph mismatch: {sorted(resolved ^ (expected | projects))}")
    if any(Path(os.environ["NUGET_PACKAGES"]).rglob("*.nupkg")):
        raise ValueError("The app restore unexpectedly populated the NuGet cache")
    for name in [*graphics.TOOLS, "CommunityToolkit.Mvvm.SourceGenerators"]:
        base = root / "graphics" if name in graphics.TOOLS else root
        if not (base / name / "bin/Release/net10.0" / (name + ".dll")).is_file():
            raise ValueError("Missing source build tool " + name)
    return sorted(resolved)


def check_elf(z, name):
    with z.open(name) as f:
        header = f.read(65536)
    arch = name.split("/")[1]
    machine, = struct.unpack_from("<H", header, 18)
    if header[:6] != b"\x7fELF\x02\x01" or machine != {"arm64-v8a": 183, "x86_64": 62}[arch]:
        raise ValueError("Wrong native architecture in " + name)
    start, = struct.unpack_from("<Q", header, 32)
    size, count = struct.unpack_from("<HH", header, 54)
    has_load = False
    for i in range(count):
        typ, _, offset, address, _, _, _, align = struct.unpack_from("<IIQQQQQQ", header, start + i * size)
        if typ == 1:
            has_load = True
            if align < 16384 or (offset - address) % 16384:
                raise ValueError("Native code is incompatible with 16 KB pages: " + name)
    if not has_load:
        raise ValueError("No loadable segments in " + name)


def check_identity(report, badging):
    package = (f"package: name='{report['applicationId']}' versionCode='{report['versionCode']}' "
               f"versionName='{report['versionName']}'")
    if not badging.startswith(package):
        raise ValueError("Review identity differs from the packaged Android manifest")


def check_output(folder, preview):
    app = APP
    if os.environ.get("XcanPatchPreview") == "true":
        from feature import feature
        profile = feature()
        app = profile["XcanFdroidId"]
        version_name = profile["XcanMobileName"]
        code = int(profile["XcanMobileCode"])
        preview = True
    else:
        version_name, code = version(preview)
    apk = folder / f"{app}.apk"
    badging = (folder / "badging.txt").read_text(encoding="utf-8")
    if os.environ.get("XcanPatchPreview") == "true":
        if f"label='{profile['XcanFdroidLauncher']}'" not in (folder / "badging.txt").read_text():
            raise ValueError("Expected the F-Droid preview launcher label")
    for field in (f"name='{app}'", f"versionCode='{code}'", f"versionName='{version_name}'",
                  "sdkVersion:'26'", "targetSdkVersion:'36'", "'arm64-v8a'", "'x86_64'",
                  "android.permission.BLUETOOTH_CONNECT", "android.permission.POST_NOTIFICATIONS"):
        if field not in badging:
            raise ValueError("Missing manifest field " + field)
    for denied in ("application-debuggable", "REQUEST_INSTALL_PACKAGES", "INSTALL_PACKAGES",
                   "QUERY_ALL_PACKAGES", "com.google.android.gms", "com.google.firebase"):
        if denied in badging:
            raise ValueError("Unexpected manifest field " + denied)

    projects = check_sources()
    mobile = set(projects).difference(graphics.TOOLS)
    mobile.difference_update({"CommunityToolkit.Mvvm.SourceGenerators", "MC1.Android", "MC1.Windows"})
    mobile.update({"Xcan.Mobile", "MeshCoreOne", "_Microsoft.Android.Resource.Designer"})
    with ZipFile(apk) as z:
        if z.testzip() or any(p.upper().endswith((".SF", ".RSA", ".DSA", ".EC")) and
                              p.upper().startswith("META-INF/") for p in z.namelist()):
            raise ValueError("Corrupt or signed APK")
        runtime = runtime_audit.audit(z, mobile)
        if z.namelist() != sorted(set(z.namelist())) or any(
                info.date_time != (1980, 1, 1, 0, 0, 0) for info in z.infolist()):
            raise ValueError("Unexpected APK metadata")
        apk_files = {entry: hashlib.sha256(z.read(entry)).hexdigest() for entry in z.namelist()}
        for entry, digest in apk_files.items():
            if entry.startswith("lib/") or "/" not in entry:
                print("XCAN_ENTRY", digest, entry)
        for abi in ("arm64-v8a", "x86_64"):
            for assembly_name, digest in sorted(runtime["architectures"][abi]["applicationAssemblies"].items()):
                print("XCAN_ASSEMBLY", digest, abi, assembly_name)
            blob = z.read(f"lib/{abi}/libassemblies.{abi}.blob.so")
            [designer] = [data for name, data in runtime_audit.assemblies(blob)
                          if name == "_Microsoft.Android.Resource.Designer.dll"]
            if designer != reproducible.designer(designer):
                raise ValueError("Non-deterministic generated Android resource module")
        notices = {f"{repo.replace('/', '-')}-{ver}-{filename}"
                   for repo, (ver, *files) in RELEASES.items() for filename in files}
        notices.update(bindings.NOTICES)
        notices.update(graphics.NOTICES)
        notices.update(native_graphics.NOTICES)
        notices.add(native_graphics.CREDITS)
        for name_in_apk in notices:
            original = (Path(os.environ["XCAN_SOURCE_ROOT"]) / "licenses" / name_in_apk).read_bytes()
            paths = [p for p in z.namelist() if p.startswith("assets/") and
                     p.endswith("/licenses/source/" + name_in_apk)]
            if not original or len(paths) != 1 or z.read(paths[0]) != original:
                raise ValueError("Upstream notice mismatch for " + name_in_apk)
        native = sorted(p for p in z.namelist() if p.endswith(".so"))
        for file in native:
            check_elf(z, file)
        compiled = {}
        for abi in ("arm64-v8a", "x86_64"):
            for library in ("libHarfBuzzSharp.so", "libSkiaSharp.so", "libe_sqlite3.so"):
                path = f"lib/{abi}/{library}"
                data = z.read(path)
                if data != (Path(os.environ["XCAN_SOURCE_ROOT"]) / path).read_bytes():
                    raise ValueError("Packaged library differs from its local build: " + path)
                compiled[path] = hashlib.sha256(data).hexdigest()
            if native_sqlite.SOURCE_ID not in z.read(f"lib/{abi}/libe_sqlite3.so"):
                raise ValueError(f"Unexpected SQLite engine for {abi}")
    for project, assembly in (("MC1.Windows", "MeshCoreOne"), ("MC1.Core", "MC1.Core")):
        dll = ROOT / f"src/{project}/bin/Release/net10.0/{assembly}.dll"
        data = dll.read_bytes()
        for symbol in (b"ReleaseUpdates", b"WindowsPackageUpdate", b"RefreshReleaseAsync",
                       b"DownloadUpdateCommand", "api.github.com/repos/n30nex".encode("utf-16le")):
            if symbol in data:
                raise ValueError("Updater present in " + assembly)

    report = {
        "runtimeAudit": runtime,
        "source": os.environ["XCAN_SOURCE_COMMIT"],
        "workloadLockSha256": hashlib.sha256(workload.LOCK.read_bytes()).hexdigest(),
        "workloadInputs": workload.read_lock(),
        "files": apk_files,
        "applicationId": app,
        "versionName": version_name,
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
        "graphicsAndBuildTools": {
            "upstreams": {k: {"repo": r, "version": v, "commit": c, "sha256": digest}
                          for k, (r, v, c, digest) in graphics.RELEASES.items()},
            "projects": {**graphics.PROJECTS, **graphics.TOOLS},
        },
        "nativeGraphics": {"repo": "mono/skia", "commit": native_graphics.SKIA,
                           "sha256": native_graphics.SKIA_DIGEST, "inputs": native_graphics.read_lock(),
                           "abiChecks": native_graphics.API},
        "nativeBuilds": compiled,
        "sourceProjects": projects,
        "appNuGetPackages": [],
    }
    check_identity(report, badging)
    (folder / "review.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(f"Checked {app} {version_name}. {len(projects)} projects built from source, "
          f"{len(compiled)} native libraries compiled, no app NuGet packages.")


if __name__ == "__main__":
    check_output(Path(sys.argv[1]), sys.argv[2] == "true")
