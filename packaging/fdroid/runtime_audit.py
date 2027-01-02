"""Trace .NET runtime binaries to compiled packs or the verified SDK workload."""

import hashlib
import os
from pathlib import Path
import struct
import xml.etree.ElementTree as ET
from zipfile import ZipFile

import workload

ANDROID = ("36.1.2", "01024bb616e7b80417a2c6d320885bfdb956f20a")
DOTNET = ("10.0.16", "70751fcf866e05a69b085a8d9e233b5da81aef80")
# src/source-manifest.json at the pinned dotnet/dotnet revision.
RUNTIME = "e90aefe1c96f1632dd6892fb72fc179ef60d64a6"
MONO = ("libmonosgen-2.0.so", "libmono-component-marshal-ilgen.so", "libSystem.Globalization.Native.so",
        "libSystem.IO.Compression.Native.so", "libSystem.Native.so", "libSystem.Security.Cryptography.Native.Android.so")


def runtime_pack(package, version, revision):
    mode = os.environ.get("XCAN_SOURCE_RUNTIME")
    if mode == "full" or (mode == "mono" and package.startswith("Microsoft.NETCore.")):
        directory = Path(os.environ["XCAN_RUNTIME_DIR"]) / package
        src, digest = (directory / "source.txt").read_text().split()
        if src != (RUNTIME if package.startswith("Microsoft.NETCore.") else ANDROID[1]):
            raise ValueError("Unexpected source revision for " + package)
        print(f"Verifying {package} source pack {digest}")
        return directory / "runtimes"
    directory = Path(os.environ["DOTNET_ROOT"]) / "packs" / package / version
    [manifest] = directory.glob("*.nuspec")
    source = ET.parse(manifest).find(".//{*}repository")
    if source is None or source.get("commit") != revision:
        raise ValueError("Review changed .NET runtime pack " + package)
    # Verify the installed pack against the locked, signed archive as well.
    [item] = [p for p in workload.read_lock()["packages"]
              if p["id"] == package and p["version"] == version and p["commit"] == revision]
    archive = Path(os.environ["XCAN_WORKLOAD_FEED"]) / workload.filename(item)
    workload.check_bytes(archive, item)
    with ZipFile(archive) as z:
        for file in (directory / "runtimes").rglob("*"):
            if file.is_file() and file.suffix in (".dll", ".so"):
                if file.read_bytes() != z.read(file.relative_to(directory).as_posix()):
                    raise ValueError("Installed runtime file differs from signed package: " + file.name)
    return directory / "runtimes"


def assemblies(blob):
    from lz4.block import decompress
    # dotnet/android, src/Xamarin.Android.Build.Tasks/Utilities/AssemblyStoreGenerator.cs
    # XABA v3 stores a header, index, 7-word descriptors and length-prefixed names.
    start = blob.index(b"XABA", 0, 65536)
    version, count, entries, size = struct.unpack_from("<4I", blob, start + 4)
    base = start + 20 + size
    pos = base + count * 28
    if (version & 0xffff) != 3 or entries != count * 2 or count > 4096 or pos >= len(blob):
        raise ValueError("Unknown Android assembly store")
    for i in range(count):
        length, = struct.unpack_from("<I", blob, pos)
        pos += 4
        name = blob[pos:pos + length].decode()
        pos += length
        offset, size = struct.unpack_from("<II", blob, base + i * 28 + 4)
        at = start + offset
        if not 12 < size <= len(blob) - at or blob[at:at + 4] != b"XALZ":
            raise ValueError("Unknown assembly compression for " + name)
        expanded, = struct.unpack_from("<I", blob, at + 8)
        if not 0 < expanded <= 64 << 20:
            raise ValueError("Unexpected assembly size for " + name)
        dll = decompress(blob[at + 12:at + size], uncompressed_size=expanded)
        if len(dll) != expanded or not dll.startswith(b"MZ"):
            raise ValueError("Corrupt assembly " + name)
        yield name, dll


def dex_classes(dex):
    if not dex.startswith(b"dex\n") or dex[4:8] not in (b"035\0",b"037\0",b"038\0",b"039\0",b"040\0"):
        raise ValueError("Unexpected DEX version")
    def u32(at):
        return struct.unpack_from("<I", dex, at)[0]
    strings, types = u32(60), u32(68)
    for i in range(u32(96)):
        type_id = u32(u32(100) + 32 * i)
        string_id = u32(types + 4 * type_id)
        at = u32(strings + 4 * string_id)
        while dex[at] & 128:
            at += 1
        yield dex[at + 1:dex.index(0, at + 1)]


def java_runtime(apk):
    folder = Path(os.environ["XCAN_RUNTIME_DIR"]) / "java"
    expected = {"mono.android.jar": 314, "java_runtime_net6.jar": 18}
    inputs = (folder / "inputs.txt").read_text(encoding="utf-8-sig").splitlines()
    if sorted(map(Path, inputs)) != sorted(folder / name for name in expected):
        raise ValueError("Android used unexpected Java runtime paths")
    classes = {name for f in apk.namelist() if f.startswith("classes") and f.endswith(".dex")
               for name in dex_classes(apk.read(f))}
    report = {}
    for name, count in expected.items():
        jar = folder / name
        with ZipFile(jar) as z:
            required = {b"L" + k[:-6].encode() + b";" for k in z.namelist() if k.endswith(".class")}
        if len(required) != count or not required <= classes:
            raise ValueError(f"Check runtime classes in {name}, found {len(required & classes)} of {count}")
        report[name] = {"sha256": hashlib.sha256(jar.read_bytes()).hexdigest(), "classes": count}
        print(f"{name}: {count} Java runtime class names verified in APK.")
    return report


def audit(apk, mobile_projects):
    """Compare payloads to the workload, without running any code from the APK."""
    expected = {name + ".dll" for name in mobile_projects}
    platform = runtime_pack("Microsoft.Android.Runtime.36.android", *ANDROID) / "android/lib/net10.0"
    reports = {}
    for abi, rid in (("arm64-v8a", "android-arm64"), ("x86_64", "android-x64")):
        net = runtime_pack("Microsoft.NETCore.App.Runtime.Mono." + rid, *DOTNET) / rid
        host = runtime_pack("Microsoft.Android.Runtime.Mono.36." + rid, *ANDROID) / rid / "native"
        libraries = {p.name: p for p in (net / "lib/net10.0").glob("*.dll")}
        android_files = {p.name: p for p in platform.glob("*.dll")}
        libraries.update(android_files)
        libraries["System.Private.CoreLib.dll"] = net / "native/System.Private.CoreLib.dll"
        native = {name: net / "native" / name for name in MONO}
        native["libmonodroid.so"] = host / "libmono-android.release.so"
        hashes = {}
        for name, path in native.items():
            data = apk.read(f"lib/{abi}/{name}")
            if path.read_bytes() != data:
                raise ValueError("Unexpected workload library " + name)
            hashes[name] = hashlib.sha256(data).hexdigest()
        app = {}
        for name, data in assemblies(apk.read(f"lib/{abi}/libassemblies.{abi}.blob.so")):
            if name in hashes or name in app:
                raise ValueError("Duplicate packaged assembly " + name)
            digest = hashlib.sha256(data).hexdigest()
            if name in libraries:
                if libraries.pop(name).read_bytes() != data:
                    raise ValueError("Unexpected workload assembly " + name)
                hashes[name] = digest
            else:
                app[name] = digest
        if libraries or expected != app.keys():
            raise ValueError(f"Check runtime inputs {sorted(libraries)} and app assemblies {sorted(expected ^ app.keys())}")
        mode = os.environ.get("XCAN_SOURCE_RUNTIME")
        bootstrapped = set(hashes)
        if mode == "mono":
            bootstrapped = set(android_files) | {"libmonodroid.so"}
        elif mode == "full":
            bootstrapped = set()
        if len(hashes) != 184 or len(bootstrapped) != {None: 184, "mono": 6, "full": 0}[mode]:
            raise ValueError("Runtime inventory changed")
        record = {"prebuiltRuntime": {k: hashes[k] for k in sorted(bootstrapped)},
                  "applicationAssemblies": app}
        if mode:
            record["sourceRuntime"] = {k: hashes[k] for k in sorted(set(hashes) - bootstrapped)}
            print(f"{abi}: {len(record['sourceRuntime'])} source-built runtime files verified.")
        reports[abi] = record
        print(f"{abi}: {len(app)} app assemblies and {len(bootstrapped)} prebuilt runtime files verified.")
    result = {"androidVersion": ANDROID[0], "androidCommit": ANDROID[1], "dotnetVersion": DOTNET[0],
              "dotnetCommit": DOTNET[1], "runtimeCommit": RUNTIME, "architectures": reports}
    if os.environ.get("XCAN_SOURCE_RUNTIME") == "full":
        result["sourcePackageVersions"] = {"dotnet": "10.0.16-ci", "android": "36.1.1"}
        result["sourceJavaRuntime"] = java_runtime(apk)
    return result
