"""Rebuild the native drawing and text libraries for the two supported Android ABIs."""

import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tarfile

from bindings import checked
from native_sqlite import NDK

SKIA = "7dbfc07dd33181f84e0958afb7ee805c6c769f0b"
SKIA_DIGEST = "5265180696746618c344acda2916c9ad1022a0313289018197876cf2612743a9"
OVERRIDE = "e73c86fd567d4386c3ea660026ef115af0cbb23e077f735e19c06087042dcf50"
ABIS = {"arm64-v8a": ("arm64", "aarch64-linux-android26"), "x86_64": ("x64", "x86_64-linux-android26")}
LOCK = Path(__file__).with_name("native.lock.json")


def tree_hash(archive):
    """Gitiles stamps archives at request time. Pin every source file and executable bit."""
    records = {}
    with tarfile.open(archive, "r|gz") as tar:
        for item in tar:
            if item.isdir():
                continue
            if item.name in records:
                raise ValueError("Duplicate archive path " + item.name)
            if item.isfile():
                with tar.extractfile(item) as part:
                    records[item.name] = [bool(item.mode & 0o111), hashlib.file_digest(part, "sha256").hexdigest()]
            elif item.issym() or item.islnk():
                # Links are recorded for review, never installed.
                records[item.name] = ["link", item.linkname]
            else:
                raise ValueError("Unexpected archive member " + item.name)
    data = json.dumps(records, sort_keys=True, separators=(",", ":")).encode("utf-8")
    return hashlib.sha256(data).hexdigest()


def unpack(archive, target, strip):
    target.mkdir(parents=True, exist_ok=True)
    with tarfile.open(archive, "r|gz") as tar:
        for entry in tar:
            if not entry.isfile():
                continue
            path = entry.name.split("/", 1)[1] if strip else entry.name
            out = target / path
            if (not path or path.startswith("/") or ".." in Path(path).parts or "\\" in path
                    or ":" in path or Path(path).is_absolute()):
                raise ValueError("Unexpected archive path " + entry.name)
            out.parent.mkdir(parents=True, exist_ok=True)
            with tar.extractfile(entry) as src, out.open("wb") as dst:
                shutil.copyfileobj(src, dst)
            if entry.mode & 0o111:
                out.chmod(0o755)


def read_lock():
    lock = json.loads(LOCK.read_text(encoding="utf-8"))
    for name, item in lock.items():
        hash_name = "sha256" if item["url"].startswith("https://codeload.github.com/") else "treeSha256"
        if (not re.fullmatch(r"[\w.-]+", name) or name in (".", "..") or
                not re.fullmatch("[a-f0-9]{40}", item["revision"]) or
                not re.fullmatch("[a-f0-9]{64}", item[hash_name]) or
                not item["url"].endswith((item["revision"], item["revision"] + ".tar.gz")) or
                not item["url"].startswith(("https://codeload.github.com/", "https://skia.googlesource.com/",
                                           "https://chromium.googlesource.com/"))):
            raise ValueError("Unexpected source descriptor " + name)
    return lock


def prepare(root, cache):
    root.mkdir(parents=True, exist_ok=False)
    skia = root / "skia"
    archive = root / "skia.tar.gz"
    checked("https://codeload.github.com/mono/skia/tar.gz/" + SKIA, archive, SKIA_DIGEST, cache)
    unpack(archive, skia, True)
    pins = read_lock()
    deps = (skia / "DEPS").read_text(encoding="utf-8")
    matches = re.findall(r'^\s*"third_party/externals/([\w.-]+)"\s*:\s*"https://[^@"]+@([a-f0-9]{40})"', deps, re.M)
    # Use the NDK headers. XCAN doesn't need camera RAW support, Direct3D,
    # desktop shader tools, or any of the optional sample/test dependencies.
    unused = {"brotli", "d3d12allocator", "dng_sdk", "piex", "spirv-cross", "vulkan-headers"}
    if {name: rev for name, rev in matches if name not in unused} != {n: v["revision"] for n, v in pins.items()}:
        raise ValueError("The source lock must match Skia's Android dependencies")

    def stage(name):
        entry = pins[name]
        target = root / (name + ".tar.gz")
        github = "sha256" in entry
        if github:
            checked(entry["url"], target, entry["sha256"], cache)
        else:
            if cache:
                shutil.copyfile(cache / target.name, target)
            else:
                subprocess.run(["curl", "--proto", "=https", "--fail", "-sSL", "--retry", "3",
                                "--max-time", "180", "-o", target, entry["url"]], check=True)
            if tree_hash(target) != entry["treeSha256"]:
                raise ValueError("Unexpected file contents for " + name)
        unpack(target, skia / "third_party/externals" / name, github)

    with ThreadPoolExecutor(max_workers=3) as pool:
        list(pool.map(stage, pins))
    if hashlib.sha256((skia / "third_party/harfbuzz/config-override.h").read_bytes()).hexdigest() != OVERRIDE:
        raise ValueError("HarfBuzz build settings differ from the upstream binding release")
    return skia


def harfbuzz(skia, clang, triple, output):
    # Mirrors native/android/libHarfBuzzSharp/jni/HarfBuzzSharp.mk.
    src = skia / "third_party/externals/harfbuzz/src"
    flags = ["-shared", "--target=" + triple, "-static-libstdc++", "-std=c++11", "-DNDEBUG",
             "-DHAVE_CONFIG_OVERRIDE_H", "-DHAVE_OT", "-DHB_NO_FALLBACK_SHAPE",
             "-fno-rtti", "-fno-exceptions", "-fno-threadsafe-statics", "-fPIC", "-Os",
             "-ffunction-sections", "-fdata-sections", "-fstack-protector-strong", "-s",
             "-Wl,--gc-sections", "-Wl,-z,max-page-size=16384", "-Wl,-soname,libHarfBuzzSharp.so", "-Wl,--no-undefined"]
    subprocess.run([clang, *flags, "-I", src, "-I", skia / "third_party/harfbuzz",
                    src / "harfbuzz-subset.cc", "-o", output / "libHarfBuzzSharp.so"], check=True)


def generate(skia, gn, ndk, arch):
    out = Path("out") / arch
    (skia / out).mkdir(exist_ok=True, parents=True)
    # Keep Android options in sync with native/android/build.cake in SkiaSharp.
    args = f"""target_cpu = "{arch}"
target_os = "android"
ndk = "{ndk.as_posix()}"
ndk_api = 26
is_official_build = true
skia_enable_tools = false
skia_use_harfbuzz = false
skia_use_icu = false
skia_use_dng_sdk = false
skia_use_piex = false
skia_use_sfntly = false
skia_use_system_expat = false
skia_use_system_freetype2 = false
skia_use_system_libjpeg_turbo = false
skia_use_system_libpng = false
skia_use_system_libwebp = false
skia_use_system_zlib = false
skia_use_vulkan = true
skia_enable_skottie = true
extra_cflags = [ "-DSKIA_C_DLL", "-DHAVE_SYSCALL_GETRANDOM", "-DXML_DEV_URANDOM" ]
extra_ldflags = [ "-Wl,-z,max-page-size=16384" ]
"""
    (skia / out / "args.gn").write_text(args, encoding="utf-8")
    subprocess.run([gn, "gen", out], cwd=skia, check=True)
    return skia / out


NOTICE_PATHS = [
    "LICENSE", "third_party/externals/expat/COPYING", "third_party/externals/expat/expat/COPYING",
    "third_party/externals/freetype/LICENSE.TXT", "third_party/externals/freetype/docs/FTL.TXT",
    "third_party/externals/harfbuzz/COPYING", "third_party/externals/harfbuzz/src/ms-use/COPYING",
    "third_party/externals/libjpeg-turbo/LICENSE.md", "third_party/externals/libjpeg-turbo/README.ijg",
    "third_party/externals/libpng/LICENSE", "third_party/externals/libwebp/COPYING",
    "third_party/externals/libwebp/PATENTS", "third_party/externals/vulkanmemoryallocator/LICENSE.txt",
    "third_party/externals/wuffs/LICENSE", "third_party/externals/zlib/LICENSE",
]
NOTICES = {"Skia-" + path.removeprefix("third_party/externals/").replace("/", "-"): path for path in NOTICE_PATHS}
CREDITS = "Skia-credits.txt"

# Alphabetically ordered, newline-terminated C API names from the releases
# targeted by these bindings. No upstream binary is downloaded by the recipe.
API = {
    "libHarfBuzzSharp.so": (509, "84d46f0d147d583ae5483889b497d7134980b8314ed3fb78f9c25cd9bc140c42"),
    "libSkiaSharp.so": (923, "141726aa910cb2ef732ea09a8c19266b1490573b7a6cf50b62028f73875095d0"),
}


def check_api(nm, library):
    lines = subprocess.check_output([nm, "-D", "--defined-only", library], text=True).splitlines()
    c_api = re.compile(r"(?:sk|gr|hb|skottie|sksg|sktext|skresources|skpath|skia)_[a-zA-Z0-9_]+")
    names = sorted({line.split()[-1] for line in lines if line.strip() and c_api.fullmatch(line.split()[-1])})
    digest = hashlib.sha256(("\n".join(names) + "\n").encode("ascii")).hexdigest()
    if (len(names), digest) != API[library.name]:
        raise ValueError(f"Check exported functions for {library.name}: {len(names)} {digest}")
    print(f"Verified {len(names)} exported functions in {library.name} for {library.parent.name}")


def build(root, cache, jobs):
    ndk = Path(os.environ["ANDROID_NDK_HOME"]).resolve()
    if NDK not in (ndk / "source.properties").read_text():
        raise ValueError("Select Android NDK r28c")
    tools = ndk / "toolchains/llvm/prebuilt/linux-x86_64/bin"
    gn = shutil.which("gn")
    if not gn or not shutil.which("ninja"):
        raise ValueError("Install generate-ninja and ninja-build")
    skia = prepare(root / "native", cache)
    notices = root / "licenses"
    notices.mkdir(exist_ok=True)
    for name, path in NOTICES.items():
        shutil.copyfile(skia / path, notices / name)
    (notices / CREDITS).write_text(
        "This software is based in part on the work of the Independent JPEG Group.\n"
        "Portions of this software are copyright © 2024 The FreeType Project (www.freetype.org). "
        "All rights reserved.\n", encoding="utf-8")

    for abi, (arch, triple) in ABIS.items():
        dest = root / "lib" / abi
        dest.mkdir(parents=True, exist_ok=True)
        harfbuzz(skia, tools / "clang++", triple, dest)
        check_api(tools / "llvm-nm", dest / "libHarfBuzzSharp.so")
        out = generate(skia, gn, ndk, arch)
        subprocess.run(["ninja", "-C", out, "-j", str(jobs), "SkiaSharp"], check=True)
        subprocess.run([tools / "llvm-strip", "--strip-unneeded", "-o", dest / "libSkiaSharp.so",
                        out / "libSkiaSharp.so"], check=True)
        check_api(tools / "llvm-nm", dest / "libSkiaSharp.so")


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("root", type=Path)
    cli.add_argument("--cache", type=Path)
    cli.add_argument("--jobs", type=int, default=max(1, min(4, os.cpu_count() or 1)))
    options = cli.parse_args()
    if options.jobs < 1:
        cli.error("Use a positive number of compiler jobs")
    build(options.root.resolve(), options.cache, options.jobs)
