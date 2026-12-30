"""Generate only XCAN's .NET bindings from Microsoft's sources and pinned Maven libraries."""

from concurrent.futures import ThreadPoolExecutor
import argparse
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import tarfile
import xml.etree.ElementTree as ET

COMMIT = "bf08825d2026e8cce2c0a4b65d7fc34e8f4c1860"
SHA256 = "14ec62c2d7131fe5dfa45348189592e4fcdcf97c2796b9af79ee998be4ff7a63"
LOCK = Path(__file__).with_name("bindings.lock.json")
ANDROID = "https://dl.google.com/dl/android/maven2"
CENTRAL = "https://repo.maven.apache.org/maven2"
KOTLIN_FIX = "a253519987c5742718d3a78261f9aa275fc6d282"
FIX_FILE = "source/org.jetbrains.kotlin/kotlin-stdlib/Additions/InterfacesFixups.cs"
FIX_SHA256 = "04ec26b2067fac2f02bf16ef18514dca7487d8c96239eee345e06acbd59507e4"
NOTICES = {"android-libraries-LICENSE.md": "LICENSE.md",
           "android-libraries-THIRD-PARTY-NOTICES.txt": "THIRD-PARTY-NOTICES"}


def read_lock():
    deps = json.loads(LOCK.read_text(encoding="utf-8"))
    names = {name.split('/')[0] for name in deps}
    for key, data in deps.items():
        if not re.fullmatch(r"Xamarin\.[\w.]+/\d+\.\d+\.\d+\.\d+", key):
            raise ValueError("Unexpected package id/version " + key)
        if (not re.fullmatch(r"[\w.]+:[\w.-]+:[0-9.]+:(aar|jar)", data["maven"]) or
                not re.fullmatch("[0-9a-f]{64}", data["sha256"]) or not set(data["refs"]) <= names):
            raise ValueError("Invalid binding input for " + key)
    if not deps or len(names) != len(deps):
        raise ValueError("Missing or duplicate Android libraries")
    return deps


def checked(url, destination, digest, cache):
    if cache:
        shutil.copyfile(cache / destination.name, destination)
    else:
        subprocess.run(["curl", "--proto", "=https", "-fsSL", "--retry", "3",
                        "--max-time", "180", "-o", destination, url], check=True)
    with destination.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != digest:
            raise ValueError("Unexpected checksum for " + destination.name)


def library(root, data, cache):
    group, artifact, version, extension = data["maven"].split(":")
    base = ANDROID if group.startswith("androidx.") else CENTRAL
    path = f"{group.replace('.', '/')}/{artifact}/{version}"
    filename = f"{artifact}-{version}.{extension}"
    checked(f"{base}/{path}/{filename}", root / filename, data["sha256"], cache)
    return filename


def adapt_kotlin(p, items, cache):
    # The pinned Kotlin 1.9 bindings predate .NET 10. Keep the original JVM
    # descriptors and supply the correct C# surface for newer Android targets.
    checked(f"https://raw.githubusercontent.com/dotnet/android-libraries/{KOTLIN_FIX}/{FIX_FILE}",
            p / "InterfacesFixups.cs", FIX_SHA256, cache)
    path = p / "Metadata.xml"
    tree = ET.parse(path)
    root = tree.getroot()
    attr = ET.SubElement(root, "attr", name="skipInvokerMethods",
                         path="/api/package[@name='kotlin.collections']/class[@name='AbstractMutableList']")
    attr.text = "java/util/SequencedCollection.reversed()Ljava/util/SequencedCollection;"
    ET.SubElement(root, "remove-node",
                  path="/api/package[@name='kotlin.collections.builders']/class[@name='AbstractMapBuilderEntrySet']"
                       "/method[@name='contains' and count(parameter)=1 and parameter[1][@type='java.lang.Object']]")
    # Keep contains(char) as a primitive. The separate overload handles the
    # boxed argument required by the generic Kotlin range interface.
    rule, = (n for n in root.findall("attr") if "CharRange" in n.get("path", "")
             and "contains" in n.get("path", "") and n.text == "Java.Lang.Character")
    root.remove(rule)
    tree.write(path, encoding="utf-8")
    shutil.copyfile(Path(__file__).with_name("CharRange.cs"), p / "CharRange.cs")
    ET.SubElement(items, "Compile", Include="CharRange.cs")


def generate(root, key, data, library_name, sources, namespaces, cache):
    name, version = key.split("/")
    group, artifact, *_ = data["maven"].split(":")
    p = root / name
    p.mkdir()
    project = ET.Element("Project", Sdk="Microsoft.NET.Sdk")
    props = ET.SubElement(project, "PropertyGroup")
    settings = {
        "TargetFramework": "net10.0-android",
        "SupportedOSPlatformVersion": "26",
        "IsBindingProject": "true",
        "RootNamespace": name.removeprefix("Xamarin."),
        "AssemblyName": name, "Version": version, "AssemblyVersion": "1.0.0.0",
        "EnableDefaultItems": "false", "EnableDefaultAndroidItems": "false",
        "AndroidBoundInterfacesContainStaticAndDefaultInterfaceMethods": "true",
        "AndroidBoundInterfacesContainConstants": "false",
        "AndroidBoundInterfacesContainTypes": "false",
        "AndroidGenerateResourceDesigner": "false",
        "AndroidFragmentType": "AndroidX.Fragment.App.Fragment",
        "Nullable": "enable", "AllowUnsafeBlocks": "true",
    }
    for key, value in settings.items():
        ET.SubElement(props, key).text = value
    items = ET.SubElement(project, "ItemGroup")
    ET.SubElement(items, "AndroidLibrary", Include="../maven/" + library_name, Bind="true")
    for ref in data["refs"]:
        ET.SubElement(items, "ProjectReference", Include=f"../{ref}/{ref}.csproj")
    for ns in namespaces:
        ET.SubElement(items, "AndroidNamespaceReplacement", ns)
    kotlin = name.startswith(("Xamarin.Kotlin.", "Xamarin.Jetbrains."))
    folder = f"source/{name}" if kotlin else f"source/{group}/{artifact}"
    inputs = []
    if group.startswith("androidx."):
        inputs.append("source/Metadata.common.xml")
    inputs.extend(sorted(s for s in sources if s.startswith(folder + "/Transforms/") and s.endswith(".xml")))
    if kotlin:
        inputs.append("templates/kotlin/Metadata.shared.xml")
    inputs.extend(sorted(s for s in sources if s.startswith(folder + "/Additions/") and s.endswith(".cs")))
    for src in inputs:
        target = Path(src).name
        (p / target).write_bytes(sources[src])
        ET.SubElement(items, "Compile" if src.endswith(".cs") else "TransformFile", Include=target)
    if name == "Xamarin.Kotlin.StdLib":
        adapt_kotlin(p, items, cache)
    ET.indent(project)
    ET.ElementTree(project).write(p / f"{name}.csproj", encoding="utf-8")


def prepare(root, cache):
    records = read_lock()
    root.mkdir(parents=True, exist_ok=False)
    maven = root / "maven"
    maven.mkdir()
    archive = root / f"android-libraries-{COMMIT}.tar.gz"
    checked("https://codeload.github.com/dotnet/android-libraries/tar.gz/" + COMMIT, archive, SHA256, cache)
    with tarfile.open(archive) as files:
        sources = {e.name.split("/", 1)[-1]: files.extractfile(e).read() for e in files if e.isfile()
                   and e.name.endswith((".xml", ".cs", ".props", "LICENSE.md", "THIRD-PARTY-NOTICES"))}
    build = ET.fromstring(sources["Directory.Build.props"])
    namespaces = [dict(node.attrib) for node in build.findall(".//AndroidNamespaceReplacement")]
    if not namespaces:
        raise ValueError("Missing original namespace mapping rules")
    notices = root.parent / "licenses"
    notices.mkdir(exist_ok=True)
    for output, path in NOTICES.items():
        (notices / output).write_bytes(sources[path])
    with ThreadPoolExecutor(max_workers=4) as pool:
        names = list(pool.map(lambda entry: library(maven, entry, cache), records.values()))
    for (key, data), filename in zip(records.items(), names):
        generate(root, key, data, filename, sources, namespaces, cache)
    print(f"Prepared {len(records)} binding projects from dotnet/android-libraries at {COMMIT}.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("--cache", type=Path)
    args = parser.parse_args()
    prepare(args.root, args.cache)
