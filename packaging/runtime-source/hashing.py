"""Compile the Android host's System.IO.Hashing dependency from the 9.0.4 sources."""
from pathlib import Path
import hashlib
import json
import os
import subprocess
import sys
import xml.etree.ElementTree as ET

REV = "f57e6dc747158ab7ade4e62a75a6750d16b771e8"
PROJECT = "src/libraries/System.IO.Hashing/src"


def build(repo, dest):
    def git(*args):
        return subprocess.check_output(["git", "-C", repo, *args])
    if git("rev-parse", "HEAD").decode().strip() != REV:
        raise ValueError("Wrong System.IO.Hashing revision")
    dest.mkdir()
    files = git("ls-tree", "-r", "--name-only", REV, PROJECT).decode().splitlines()
    # Take the same .NETCoreApp source selection as the original project.
    csproj = ET.fromstring(git("show", f"{REV}:{PROJECT}/System.IO.Hashing.csproj"))
    sources = []
    for group in csproj.findall("ItemGroup"):
        if group.get("Condition", "") not in ("", "'$(TargetFrameworkIdentifier)' == '.NETCoreApp'"):
            continue
        for item in group.findall("Compile"):
            name = item.get("Include").replace("\\", "/")
            path = PROJECT + "/" + name
            if path not in files or not name.startswith("System/") or ".." in name.split("/"):
                raise ValueError(name)
            sources.append(path)
            (dest / Path(name).name).write_bytes(git("show", f"{REV}:{path}"))
    if len(sources) != 17 or len(list(dest.glob("*.cs"))) != len(sources):
        raise ValueError("Unexpected System.IO.Hashing source list")
    (dest / "LICENSE.TXT").write_bytes(git("show", f"{REV}:LICENSE.TXT"))
    resource = ET.fromstring(git("show", f"{REV}:{PROJECT}/Resources/Strings.resx"))
    strings = {node.get("name"): node.findtext("value") for node in resource.findall("data")}
    if set(strings) != {"Argument_DestinationTooShort", "NotSupported_GetHashCode"}:
        raise ValueError("Review resource changes")
    (dest / "SR.cs").write_text("[assembly: System.CLSCompliant(true)]\nnamespace System;\ninternal static class SR {\n" +
        "".join(f"    internal const string {k} = {json.dumps(v)};\n" for k,v in strings.items()) +
        "}\n", encoding="utf-8", newline="\n")
    project = dest / "System.IO.Hashing.csproj"
    project.write_text("""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
    <Nullable>enable</Nullable>
    <Version>9.0.4</Version>
    <AssemblyVersion>9.0.0.4</AssemblyVersion>
    <DebugType>none</DebugType>
    <Deterministic>true</Deterministic>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <EnableSourceLink>false</EnableSourceLink>
    <EnableSourceControlManagerQueries>false</EnableSourceControlManagerQueries>
  </PropertyGroup>
</Project>
""", encoding="utf-8", newline="\n")
    feed = dest / "empty"
    feed.mkdir()
    env = dict(os.environ, NUGET_PACKAGES=str(dest / "packages"))
    subprocess.run(["dotnet", "build", str(project), "-c", "Release", "-p:NuGetAudit=false",
                    f"-p:RestoreSources={feed}", "--nologo"], cwd=dest, env=env, check=True)
    if json.loads((dest / "obj/project.assets.json").read_text(encoding="utf-8-sig"))["libraries"]:
        raise ValueError("Expected no NuGet packages for System.IO.Hashing")
    dll = dest / "bin/Release/net10.0/System.IO.Hashing.dll"
    print("System.IO.Hashing", REV, hashlib.sha256(dll.read_bytes()).hexdigest())


if __name__ == "__main__":
    build(Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve())
