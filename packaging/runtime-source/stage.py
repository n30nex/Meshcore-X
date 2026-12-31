"""Stage locally compiled runtime packs in a separate MSBuild lookup directory."""
import hashlib
from pathlib import Path, PurePosixPath
import sys
import xml.etree.ElementTree as ET
from zipfile import ZipFile

DOTNET = "e90aefe1c96f1632dd6892fb72fc179ef60d64a6"
ANDROID = "01024bb616e7b80417a2c6d320885bfdb956f20a"


def stage(build, dest, target):
    android = target == "android"
    expected = {"Microsoft.Android.Runtime.36.android",
                "Microsoft.Android.Runtime.Mono.36.android-arm64",
                "Microsoft.Android.Runtime.Mono.36.android-x64"} if android else {
                    "Microsoft.NETCore.App.Runtime.Mono.android-" + target}
    revision = ANDROID if android else DOTNET
    if (build / "source.txt").read_text().split() != ["android" if android else "runtime", revision]:
        raise ValueError("Wrong runtime source receipt")
    for line in (build / "SHA256SUMS").read_text().splitlines():
        digest, name = line.split()
        if name != Path(name).name or not name.endswith(".nupkg"):
            raise ValueError("Expected local runtime package")
        archive = build / name
        if hashlib.sha256(archive.read_bytes()).hexdigest() != digest:
            raise ValueError("Source build checksum mismatch")
        with ZipFile(archive) as z:
            [spec] = [n for n in z.namelist() if n.endswith(".nuspec") and "/" not in n]
            metadata = ET.fromstring(z.read(spec)).find("{*}metadata")
            package = metadata.findtext("{*}id")
            upstream = metadata.find("{*}repository")
            version = metadata.findtext("{*}version")
            if (package not in expected or ".signature.p7s" in z.namelist()
                    or version != ("36.1.1" if android else "10.0.16-ci")
                    or upstream is None or upstream.get("commit") != revision):
                raise ValueError("Unexpected source pack " + package)
            expected.remove(package)
            folder = dest / package
            folder.mkdir(parents=True)
            for item in z.namelist():
                if not item.startswith(("data/", "runtimes/")) or item.endswith("/"):
                    continue
                if "\\" in item or ".." in PurePosixPath(item).parts:
                    raise ValueError("Invalid package path")
                path = folder / item
                path.parent.mkdir(exist_ok=True, parents=True)
                with path.open("xb") as f:
                    f.write(z.read(item))
            if not (folder / "data/RuntimeList.xml").is_file():
                raise ValueError("Missing runtime list")
            (folder / "source.txt").write_text(revision + "\n" + digest + "\n")
            print(f"Staged {package} {version} from {revision}")
    if expected:
        raise ValueError(f"Missing source builds {sorted(expected)}")
    if android:
        java = dest / "java"
        java.mkdir()
        jars = {"mono.android.jar", "java_runtime_net6.jar"}
        for line in (build / "JAVA.SHA256SUMS").read_text().splitlines():
            digest, name = line.split()
            if name not in jars:
                raise ValueError("Unexpected Java runtime input")
            jars.remove(name)
            data = (build / name).read_bytes()
            if hashlib.sha256(data).hexdigest() != digest:
                raise ValueError("Source JAR checksum mismatch")
            (java / name).write_bytes(data)
        if jars:
            raise ValueError("Missing Java runtime inputs")


if __name__ == "__main__":
    source, dest, mode = sys.argv[1:]
    if mode not in ("mono", "full"):
        raise ValueError("Specify mono or full")
    for target in (["arm64", "x64"] + (["android"] if mode == "full" else [])):
        stage(Path(source) / target / "out", Path(dest), target)
