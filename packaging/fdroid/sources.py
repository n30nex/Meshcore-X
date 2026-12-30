"""Prepare source-only projects from the upstream revisions in the release packages."""

import argparse
from hashlib import sha256
from pathlib import Path
import tarfile
import urllib.request
import xml.etree.ElementTree as ET

# Upstream repo, release commit, SHA-256 of codeload tarball, source subdirectory,
# and the feature switches needed by the parts XCAN uses.
SQLITE_PCL = (
    "ericsink/SQLitePCL.raw", "ca835d21508bff43121c65081035840ac5006c4c",
    "d0e7e03a4140cd54d85dd9a1150ceb8f5c62b2500d1f4f4c76aebc9e092ee0a1")
TOOLKIT = (
    "CommunityToolkit/dotnet", "35dfe7b12da0e64384bfaec7ebc0883196a89f9f",
    "d013c61054a1c76ede24b7be656014f58fbcb3f927c0c199fe611b10c18eef97")
PROJECTS = {
    "MicroCom.Runtime": (
        "kekekeks/MicroCom", "7e773759cfc1012a5d080d4129c4718a662884b0",
        "5502ba52f1c4ea8f32e54a7750f2cc16d2a13a47a9b438a0afeb7f12e28b1a36",
        "src/MicroCom.Runtime", {"AllowUnsafeBlocks": "true"}),
    "CommunityToolkit.Mvvm": (
        *TOOLKIT, "src/CommunityToolkit.Mvvm", {"Nullable": "enable", "AllowUnsafeBlocks": "true"}),
    "CommunityToolkit.Mvvm.SourceGenerators": (
        *TOOLKIT, "src/CommunityToolkit.Mvvm.SourceGenerators",
        {"Nullable": "enable", "AllowUnsafeBlocks": "true",
         "DefineConstants": ("$(DefineConstants);ROSLYN_4_3_1_OR_GREATER;"
                             "ROSLYN_4_12_0_OR_GREATER;ROSLYN_5_0_0_OR_GREATER")}),
    "SQLitePCLRaw.core": (*SQLITE_PCL, "src/SQLitePCLRaw.core", {"AllowUnsafeBlocks": "true"}),
    "SQLitePCLRaw.provider.e_sqlite3": (
        *SQLITE_PCL, "src/SQLitePCLRaw.provider.e_sqlite3/Generated", {"AllowUnsafeBlocks": "true"}),
    "SQLitePCLRaw.batteries_v2": (
        *SQLITE_PCL, "src/common", {"DefineConstants": "$(DefineConstants);PROVIDER_e_sqlite3"}),
    "Microsoft.Data.Sqlite": (
        "dotnet/efcore", "001bfac21c1910cdf1110ca256c9ea0a06f374ca",
        "738f23d2a7e3b06a22555b1a9255e6614c1dad149897d2729285d3969c70264f",
        "src/Microsoft.Data.Sqlite.Core", {"Nullable": "enable"}),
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


# Use the versions corresponding to the pinned commits above. Preserve the
# upstream license and notice files alongside the application’s existing credits.
RELEASES = {
    "kekekeks/MicroCom": ("0.11.0", "LICENSE"),
    "CommunityToolkit/dotnet": ("8.4.2", "License.md"),
    "ericsink/SQLitePCL.raw": ("2.1.12", "LICENSE.TXT", "NOTICE.TXT"),
    "dotnet/efcore": ("10.0.12", "LICENSE.txt"),
    "DapperLib/Dapper": ("2.1.89", "License.txt"),
    "Shane32/QRCoder": ("1.8.0", "LICENSE.txt"),
    "bcgit/bc-csharp": ("2.7.0", "LICENSE.md"),
}
SINGLE_FILES = {
    "SQLitePCLRaw.provider.e_sqlite3": "provider_e_sqlite3_funcptrs_notwin.cs",
    "SQLitePCLRaw.batteries_v2": "batteries_v2.cs",
}
REFERENCES = {
    "SQLitePCLRaw.provider.e_sqlite3": ["SQLitePCLRaw.core"],
    "SQLitePCLRaw.batteries_v2": ["SQLitePCLRaw.provider.e_sqlite3"],
    "Microsoft.Data.Sqlite": ["SQLitePCLRaw.core"],
}


def prepare(name, root, cache):
    repo, commit, digest, subtree, settings = PROJECTS[name]
    archive = cache / (repo.split("/")[-1] + "-" + commit + ".tar.gz")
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

    version, *notices = RELEASES[repo]
    licenses = root / "licenses"
    licenses.mkdir(parents=True, exist_ok=True)
    project = root / name
    project.mkdir(parents=True, exist_ok=False)
    with tarfile.open(archive) as files:
        for entry in files:
            if not entry.isfile():
                continue
            path = entry.name.split("/", 1)[-1]
            if path in notices:
                filename = f"{repo.replace('/', '-')}-{version}-{path}"
                (licenses / filename).write_bytes(files.extractfile(entry).read())
                notices.remove(path)
                continue
            if not path.startswith(subtree + "/"):
                continue
            relative = path[len(subtree) + 1:]
            if name in SINGLE_FILES and relative != SINGLE_FILES[name]:
                continue
            if not path.endswith(".cs") and (name, relative) != ("Microsoft.Data.Sqlite", "Properties/Resources.resx"):
                continue
            target = project / relative
            if not target.resolve().is_relative_to(project.resolve()) or "\\" in path:
                raise ValueError("Unsafe dependency source path")
            target.parent.mkdir(parents=True, exist_ok=True)
            with target.open("xb") as output:
                output.write(files.extractfile(entry).read())
    if notices:
        raise ValueError(f"Missing upstream notices for {name}: {notices}")
    if not any(project.rglob("*.cs")):
        raise ValueError(f"Missing {name} source")
    definition = ET.Element("Project", Sdk="Microsoft.NET.Sdk")
    props = ET.SubElement(definition, "PropertyGroup")
    for key, value in {"TargetFramework": "net10.0", "AssemblyName": name, "Version": version,
                       "RepositoryUrl": f"https://github.com/{repo}", "RepositoryCommit": commit,
                       **settings}.items():
        ET.SubElement(props, key).text = value
    if name in REFERENCES:
        group = ET.SubElement(definition, "ItemGroup")
        for ref in REFERENCES[name]:
            ET.SubElement(group, "ProjectReference", Include=f"../{ref}/{ref}.csproj")
    if name == "CommunityToolkit.Mvvm.SourceGenerators":
        # The target compiler ships with this SDK. Keep its assemblies out of the APK.
        group = ET.SubElement(definition, "ItemGroup")
        for compiler in ("Microsoft.CodeAnalysis", "Microsoft.CodeAnalysis.CSharp"):
            ET.SubElement(group, "Reference", Include=compiler, Private="false",
                          HintPath="$(MSBuildToolsPath)/Roslyn/bincore/" + compiler + ".dll")
        ET.SubElement(group, "Compile", Remove="EmbeddedResources/*.cs")
        ET.SubElement(group, "EmbeddedResource", Include="EmbeddedResources/*.cs",
                      LogicalName="%(Filename)%(Extension)")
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
