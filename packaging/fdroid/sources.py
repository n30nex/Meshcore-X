"""Prepare source-only projects from the upstream revisions in the release packages."""

import argparse
from hashlib import sha256
from pathlib import Path
import tarfile
import urllib.request
import xml.etree.ElementTree as ET

# Upstream repo, release commit, SHA-256 of codeload tarball, source subdirectory,
# and the feature switches needed by the parts XCAN uses.
PROJECTS = {
    "Dapper": (
        "DapperLib/Dapper", "eb47546a408bbf6c178bda4f04dc205bc51ffbfe",
        "2bec491ea26ac33dfa1c8f3f3b928b7f0c50c152066c2947a2432985aa81a7c4", "Dapper",
        {"Nullable": "enable", "AllowUnsafeBlocks": "true"}),
    "QRCoder": (
        "Shane32/QRCoder", "443d5a1f76debf203b1e252efee6996a15d41f5c",
        "f61601ae2e507cb47d643ee23c627b5e89fb3a90b4a7dc79f5975292bdf6ce26", "QRCoder",
        # Matrix and PNG APIs need no GDI+ or System.Drawing.Common.
        {"Nullable": "enable", "ImplicitUsings": "enable", "DefineConstants": "$(DefineConstants);HAS_SPAN"}),
    "BouncyCastle.Cryptography": (
        "bcgit/bc-csharp", "4007498b13582d90ee1eda5d9920c324428b98b3",
        "6bd6a66f06b29d19b2a171ead2010735e58ea24b5efbdc9551d5ec06eaec8337", "crypto/src",
        {"RootNamespace": "Org.BouncyCastle"}),
}


def prepare(name, root, cache):
    repo, commit, digest, subtree, settings = PROJECTS[name]
    archive = cache / f"{name}.tar.gz"
    if archive.exists():
        data = archive.read_bytes()
    else:
        url = f"https://codeload.github.com/{repo}/tar.gz/{commit}"
        with urllib.request.urlopen(url, timeout=120) as response:
            data = response.read(32 * 1024 * 1024)
    if sha256(data).hexdigest() != digest:
        raise ValueError(f"Unexpected source hash for {name}")
    if not archive.exists():
        archive.write_bytes(data)

    project = root / name
    project.mkdir(parents=True, exist_ok=False)
    with tarfile.open(archive) as files:
        for entry in files:
            if not entry.isfile():
                continue
            path = entry.name.split("/", 1)[-1]
            if not path.startswith(subtree + "/") or not path.endswith(".cs"):
                continue
            target = project / path[len(subtree) + 1:]
            if not target.resolve().is_relative_to(project.resolve()) or "\\" in path:
                raise ValueError("Unsafe dependency source path")
            target.parent.mkdir(parents=True, exist_ok=True)
            with target.open("xb") as output:
                output.write(files.extractfile(entry).read())
    if not any(project.rglob("*.cs")):
        raise ValueError(f"Missing {name} source")
    definition = ET.Element("Project", Sdk="Microsoft.NET.Sdk")
    props = ET.SubElement(definition, "PropertyGroup")
    for key, value in {"TargetFramework": "net10.0", "AssemblyName": name, **settings}.items():
        ET.SubElement(props, key).text = value
    if name == "QRCoder":
        imports = ET.SubElement(definition, "ItemGroup")
        ET.SubElement(imports, "Using", Include="System.Collections.BitArray", Alias="BitArray")
        for ns in ("System.Globalization", "System.Text", "System.Text.RegularExpressions"):
            ET.SubElement(imports, "Using", Include=ns)
    ET.indent(definition)
    ET.ElementTree(definition).write(project / f"{name}.csproj", encoding="utf-8")
    print(f"{name} from {repo} at {commit}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("--cache", type=Path)
    args = parser.parse_args()
    folder = args.cache or args.root / "source-archives"
    folder.mkdir(parents=True, exist_ok=True)
    for dep in PROJECTS:
        prepare(dep, args.root, folder)
