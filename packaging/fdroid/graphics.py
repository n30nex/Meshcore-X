"""Compile Android drawing, text and UI libraries from their matching upstream revisions."""

import argparse
from pathlib import Path
import posixpath
import tarfile
import xml.etree.ElementTree as ET

from bindings import checked

AVALONIA = "11.3.22"
RELEASES = {
    "XamlX": ("kekekeks/XamlX", "Avalonia-" + AVALONIA, "86f5a26fadb745e95169c3c805ebd9fd7c9b44d2",
              "afbbe063c9d5f8a48236b8ee02f897bd4430a52aa8be4b6e2539605d0ff94461"),
    "Cecil": ("jbevain/cecil", "0.11.5", "8c123e16bd0d693afc9932da85e1c9e740aa508c",
              "a26b9756441acb041ef27b42404f6c4f9daac28e6bec794fb663d1f1123a83e7"),
    "Avalonia": ("AvaloniaUI/Avalonia", AVALONIA, "627ae9ef921621e27e7aa58df2796fbadb50af88",
                 "dfa8a3a1583d569cdfd31c2b8d10d2ece67875d8fb870283e3a136587c1c169a"),
    "SkiaSharp": ("dotnet/SkiaSharp", "3.119.4", "f568ac94dd768ef9a2f593537cfde2dd0d348ef5",
                  "0c701134ba124d7b41b9fd2ce1ef13c4de28e0dbc6fa856de4b77cbff5529012"),
    "HarfBuzzSharp": ("dotnet/SkiaSharp", "8.3.1.1", "64f24b1cddb68d30ec0ac6b661964178fc21d5ec",
                      "5e9aaab4ae7c7129b1584776c099caf0c2669ed1c32ac23f4afe1ab8f8d234bf"),
}
UI = {
    "Avalonia.Base": "Avalonia.Base",
    "Avalonia.Controls": "Avalonia.Controls",
    "Avalonia.Markup": "Markup/Avalonia.Markup",
    "Avalonia.Markup.Xaml": "Markup/Avalonia.Markup.Xaml",
    "Avalonia.Dialogs": "Avalonia.Dialogs",
    "Avalonia.OpenGL": "Avalonia.OpenGL",
    "Avalonia.Vulkan": "Avalonia.Vulkan",
    "Avalonia.Metal": "Avalonia.Metal",
    "Avalonia.Remote.Protocol": "Avalonia.Remote.Protocol",
    "Avalonia.Fonts.Inter": "Avalonia.Fonts.Inter",
    "Avalonia.Themes.Fluent": "Avalonia.Themes.Fluent",
    "Avalonia.Controls.ColorPicker": "Avalonia.Controls.ColorPicker",
    "Avalonia.Skia": "Skia/Avalonia.Skia",
    "Avalonia.Android": "Android/Avalonia.Android",
}
PROJECTS = {name: "Avalonia" for name in UI}
PROJECTS.update({"SkiaSharp": "SkiaSharp", "HarfBuzzSharp": "HarfBuzzSharp"})
NOTICES = {name + "-" + file: (name, file) for name in RELEASES
           for file in {"Avalonia": ("licence.md", "NOTICE.md"),
                        "XamlX": ("LICENSE",), "Cecil": ("LICENSE.txt",)}.get(name, ("LICENSE.md",))}
TOOLS = {"Mono.Cecil": "Cecil", "DevGenerators": "Avalonia",
         "Avalonia.Generators": "Avalonia", "Avalonia.Build.Tasks": "Avalonia"}


def fetch(root, name, cache):
    repo, _, revision, digest = RELEASES[name]
    archive = root / f"{name}.tar.gz"
    checked(f"https://codeload.github.com/{repo}/tar.gz/{revision}", archive, digest, cache)
    files = {}
    with tarfile.open(archive, "r|gz") as tar:
        for f in tar:
            if not f.isfile():
                continue
            path = f.name.split("/", 1)[-1]
            if (path in {"build/avalonia.snk", "scripts/VERSIONS.txt", "LICENSE.md", "licence.md", "NOTICE.md",
                         "LICENSE", "LICENSE.txt", "build/AvaloniaPublicKey.props", "src/Avalonia.Base/composition-schema.xml",
                         "packages/Avalonia/AvaloniaBuildTasks.props", "packages/Avalonia/AvaloniaBuildTasks.targets",
                         "src/tools/Avalonia.Generators/Avalonia.Generators.props"}
                    or (name == "Cecil" and (path == "ProjectInfo.cs" or path.startswith(("Mono", "rocks/Mono.Cecil.Rocks/"))) and path.endswith(".cs"))
                    or (path.startswith(("binding/", "src/")) and
                        path.endswith((".cs", ".csproj", ".snk", ".xaml", ".ttf", ".trie", "NoiseAsset_256X256_PNG.png")))):
                if path.startswith("/") or "\\" in path or ":" in path or ".." in Path(path).parts:
                    raise ValueError("Unexpected source path")
                files[path] = tar.extractfile(f).read()
    for output, (owner, src) in NOTICES.items():
        if owner == name:
            (root.parent / "licenses" / output).write_bytes(files[src])
    return files


def project(root, name, version, refs, config, extra=(), xaml=False):
    folder = root / name
    folder.mkdir()
    csproj = ET.Element("Project", Sdk="Microsoft.NET.Sdk")
    group = ET.SubElement(csproj, "PropertyGroup")
    props = {"TargetFramework": "net10.0", "Version": version, "Nullable": "enable",
             "AllowUnsafeBlocks": "true", "AssemblyName": name, **config}
    if name.startswith("Avalonia.") or name == "DevGenerators":
        props["LangVersion"] = "12"
        props["DefineConstants"] = props.get("DefineConstants", "$(DefineConstants)") + ";NET7SDK"
    for k, v in props.items():
        ET.SubElement(group, k).text = v
    items = ET.SubElement(csproj, "ItemGroup")
    for ref in refs:
        ET.SubElement(items, "ProjectReference", Include=f"../{ref}/{Path(ref).name}.csproj")
    for kind, pattern, attrs in extra:
        ET.SubElement(items, kind, Include=pattern, **attrs)
    if xaml:
        ET.SubElement(csproj, "Import", Project="../Ui.props")
        ET.SubElement(csproj, "Import", Project="../AvaloniaBuildTasks.targets")
    ET.indent(csproj)
    ET.ElementTree(csproj).write(folder / (name + ".csproj"), encoding="utf-8")
    return folder


def copy_tree(files, subtree, dest):
    prefix = subtree + "/"
    selected = [p for p in files if p.startswith(prefix)]
    if not selected:
        raise ValueError("Empty source folder " + subtree)
    for src in selected:
        if src.endswith(".csproj"):
            continue
        out = dest / src[len(prefix):]
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_bytes(files[src])


def drawing(root, name, cache):
    files = fetch(root, name, cache)
    versions = {tuple(line[:2]): line[2] for s in files["scripts/VERSIONS.txt"].decode("utf-8-sig").splitlines()
                if len(line := s.split()) == 3}
    version = versions[name, "nuget"]
    if version != RELEASES[name][1]:
        raise ValueError("Version mismatch for " + name)
    settings = {
        "AssemblyVersion": versions[name, "assembly"], "FileVersion": versions[name, "file"],
        "GenerateAssemblyTitleAttribute": "false", "GenerateAssemblyCompanyAttribute": "false",
        "GenerateAssemblyProductAttribute": "false", "GenerateAssemblyCopyrightAttribute": "false",
        "GenerateAssemblyDescriptionAttribute": "false", "DefineConstants": "$(DefineConstants);USE_LIBRARY_IMPORT",
    }
    if name == "HarfBuzzSharp":
        settings["DefineConstants"] += ";HARFBUZZ"
    dest = project(root, name, version, [], settings)
    copy_tree(files, "binding/" + name, dest)
    copy_tree(files, "binding/Binding.Shared", dest / "Shared")
    if name == "SkiaSharp":
        # Match CollectAssemblyVersionInfo in SkiaSharp.Build.targets so that
        # SkiaSharpVersion can check the packaged engine's native ABI.
        major, minor = [int(versions["libSkiaSharp", k]) for k in ("milestone", "increment")]
        (dest / "VersionConstants.cs").write_text(
            "internal partial class VersionConstants {\n"
            f"    public const int Milestone = {major};\n"
            f"    public const int Increment = {minor};\n"
            "}\n", encoding="utf-8")


def reference(name, compiler=False):
    subdir = "Roslyn/bincore/" if compiler else ""
    return ("Reference", name, {"HintPath": f"$(MSBuildBinPath)/{subdir}{name}.dll", "Private": "false"})


def analyzer(name):
    return ("ProjectReference", f"../{name}/{name}.csproj",
            {"OutputItemType": "Analyzer", "ReferenceOutputAssembly": "false", "PrivateAssets": "all"})


def build_tools(root, files, cache):
    cecil = fetch(root, "Cecil", cache)
    dest = project(root, "Mono.Cecil", RELEASES["Cecil"][1], [],
                   {"DefineConstants": "$(DefineConstants);NET_CORE;INSIDE_ROCKS", "GenerateAssemblyInfo": "false",
                    "Nullable": "disable"})
    for src in ("Mono", "Mono.Cecil", "Mono.Cecil.Cil", "Mono.Cecil.Metadata", "Mono.Cecil.PE",
                "Mono.Collections.Generic", "Mono.Security.Cryptography"):
        copy_tree(cecil, src, dest / src)
    (dest / "ProjectInfo.cs").write_bytes(cecil["ProjectInfo.cs"])

    # Compile the matching Rocks extensions into the build tool dependency.
    for src in cecil:
        if src.startswith("rocks/Mono.Cecil.Rocks/") and not src.endswith("AssemblyInfo.cs"):
            (dest / Path(src).name).write_bytes(cecil[src])

    # The compiler, Roslyn and MSBuild framework assemblies are part of the
    # pinned SDK. Only the tasks and generators use them.
    host = [reference("Microsoft.CodeAnalysis", True), reference("Microsoft.CodeAnalysis.CSharp", True)]
    attrs = files["src/Shared/SourceGeneratorAttributes.cs"]
    dest = project(root, "DevGenerators", AVALONIA, [], {}, host)
    copy_tree(files, "src/tools/DevGenerators", dest)
    (dest / "SourceGeneratorAttributes.cs").write_bytes(attrs)
    xamlx = fetch(root, "XamlX", cache)
    for name in ("Avalonia.Generators", "Avalonia.Build.Tasks"):
        tasks = name == "Avalonia.Build.Tasks"
        folder = "src/Avalonia.Build.Tasks" if tasks else "src/tools/Avalonia.Generators"
        deps = [reference("Microsoft.Build.Framework"), analyzer("DevGenerators")] if tasks else host
        flags = "BUILDTASK;XAMLX_CECIL_INTERNAL;XAMLX_INTERNAL" if tasks else "XAMLX_INTERNAL"
        dest = project(root, name, AVALONIA, ["Mono.Cecil"] if tasks else [],
                       {"DefineConstants": "$(DefineConstants);" + flags}, deps)
        copy_tree(files, folder, dest)
        for path, contents in xamlx.items():
            if not path.startswith("src/XamlX/") or not path.endswith(".cs"):
                continue
            if path.endswith("/SreTypeSystem.cs") or "/Compatibility/" in path:
                continue
            out = dest / "XamlX" / path[len("src/XamlX/"):]
            out.parent.mkdir(exist_ok=True, parents=True)
            out.write_bytes(contents)
        if tasks:
            copy_tree(xamlx, "src/XamlX.IL.Cecil", dest / "XamlX.IL.Cecil")
            copy_tree(files, "src/Markup/Avalonia.Markup.Xaml.Loader/CompilerExtensions", dest / "CompilerExtensions")
            (dest / "SourceGeneratorAttributes.cs").write_bytes(attrs)
            # Link exactly the shared parser and model sources used by the
            # upstream compiler. These files are compiled with BUILDTASK.
            upstream = ET.fromstring(files[folder + "/" + name + ".csproj"])
            for node in upstream.findall(".//Compile"):
                path = node.get("Include", "").replace("\\", "/")
                if path.startswith("../") and path.endswith(".cs") and "*" not in path:
                    src = posixpath.normpath(folder + "/" + path)
                    out = dest / "Linked" / src
                    out.parent.mkdir(exist_ok=True, parents=True)
                    out.write_bytes(files[src])
    for src in ("packages/Avalonia/AvaloniaBuildTasks.props", "packages/Avalonia/AvaloniaBuildTasks.targets",
                "src/tools/Avalonia.Generators/Avalonia.Generators.props"):
        (root / Path(src).name).write_bytes(files[src])
    (root / "Ui.props").write_text("""<Project>
  <PropertyGroup>
    <AvaloniaBuildTasksLocation>$(MSBuildThisFileDirectory)Avalonia.Build.Tasks/bin/$(Configuration)/net10.0/Avalonia.Build.Tasks.dll</AvaloniaBuildTasksLocation>
    <EnableAvaloniaXamlCompilation>true</EnableAvaloniaXamlCompilation>
    <AvaloniaXamlIlVerifyIl>false</AvaloniaXamlIlVerifyIl>
    <AvaloniaUseCompiledBindingsByDefault Condition="'$(AvaloniaUseCompiledBindingsByDefault)' == ''">false</AvaloniaUseCompiledBindingsByDefault>
    <AvaloniaNameGeneratorAttachDevTools>false</AvaloniaNameGeneratorAttachDevTools>
  </PropertyGroup>
  <Import Project="AvaloniaBuildTasks.props"/>
  <Import Project="Avalonia.Generators.props"/>
  <ItemGroup>
    <ProjectReference Include="$(MSBuildThisFileDirectory)Avalonia.Build.Tasks/Avalonia.Build.Tasks.csproj" ReferenceOutputAssembly="false" PrivateAssets="all" />
  </ItemGroup>
</Project>
""", encoding="utf-8")


def adapt_skia(dest):
    # The app ships SkiaSharp 3. Avalonia 11 still uses the older by-value
    # overloads in these six places. Bind the matching readonly overload.
    for file, args in (("DrawingContextImpl.cs", ("_revertTransform", "transform")),
                       ("SurfaceRenderTarget.cs", ("oldMatrix",)), ("TransformedGeometryImpl.cs", ("matrix",))):
        path = dest / file
        s = path.read_text(encoding="utf-8")
        method = "Transform" if file == "TransformedGeometryImpl.cs" else "SetMatrix"
        for arg in args:
            old = f".{method}({arg});"
            if s.count(old) != (2 if arg == "matrix" else 1):
                raise ValueError("Unexpected Skia call in " + file)
            s = s.replace(old, f".{method}(in {arg});")
        s = s.replace("Canvas.SetMatrix(transform.ToSKMatrix());",
                      "var skMatrix = transform.ToSKMatrix();\n                Canvas.SetMatrix(in skMatrix);")
        path.write_text(s, encoding="utf-8", newline="\n")


def avalonia(root, cache):
    files = fetch(root, "Avalonia", cache)
    build_tools(root, files, cache)
    (root / "avalonia.snk").write_bytes(files["build/avalonia.snk"])
    key = ET.fromstring(files["build/AvaloniaPublicKey.props"]).findtext(".//{*}AvaloniaPublicKey")
    base = ["Avalonia.Base"]
    controls = base + ["Avalonia.Controls"]
    markup = controls + ["Avalonia.Markup"]
    xaml = markup + ["Avalonia.Markup.Xaml"]
    modules = {
        "Avalonia.Base": [],
        "Avalonia.Remote.Protocol": [],
        "Avalonia.Controls": base + ["Avalonia.Remote.Protocol"],
        "Avalonia.OpenGL": controls, "Avalonia.Vulkan": controls, "Avalonia.Metal": controls,
        "Avalonia.Markup": base, "Avalonia.Markup.Xaml": markup,
        "Avalonia.Dialogs": xaml, "Avalonia.Fonts.Inter": controls,
        "Avalonia.Controls.ColorPicker": xaml, "Avalonia.Themes.Fluent": xaml + ["Avalonia.Dialogs"],
        "Avalonia.Skia": controls + ["Avalonia.OpenGL", "Avalonia.Metal", "Avalonia.Vulkan",
                                     "SkiaSharp", "HarfBuzzSharp"],
        "Avalonia.Android": xaml + ["Avalonia.Skia", "../bindings/Xamarin.AndroidX.AppCompat"],
    }
    for name, path in UI.items():
        folder = "src/" + path
        upstream = ET.fromstring(files[folder + "/" + name + ".csproj"])
        settings = {"AssemblyOriginatorKeyFile": "../avalonia.snk", "SignAssembly": "true"}
        extra = []
        for node in upstream.findall(".//InternalsVisibleTo"):
            include = node.get("Include")
            if include.split(",")[0] in UI:
                extra.append(("InternalsVisibleTo", include.replace("$(AvaloniaPublicKey)", key), {}))
        gen = name in ("Avalonia.Base", "Avalonia.OpenGL", "Avalonia.Vulkan", "Avalonia.Android")
        if gen:
            extra.append(analyzer("DevGenerators"))
        if name == "Avalonia.Base":
            settings["RootNamespace"] = "Avalonia"
            extra.extend([("AdditionalFiles", "composition-schema.xml", {}), ("EmbeddedResource", "Assets/*.trie", {})])
        if name == "Avalonia.Remote.Protocol":
            settings["AssemblyOriginatorKeyFile"] = "Key.snk"
            settings["DefineConstants"] = "$(DefineConstants);AVALONIA_REMOTE_PROTOCOL"
        if name == "Avalonia.Markup.Xaml":
            settings["EnableDefaultCompileItems"] = "false"
            settings["DefineConstants"] = upstream.findtext(".//DefineConstants")
            for node in upstream.findall(".//Compile"):
                extra.append(("Compile", node.get("Include").replace("\\", "/"), {}))
        if name == "Avalonia.Skia":
            extra.append(("EmbeddedResource", "Assets/NoiseAsset_256X256_PNG.png", {}))
        if name == "Avalonia.Android":
            settings.update({"TargetFramework": "net10.0-android", "SupportedOSPlatformVersion": "26",
                             "AndroidResgenNamespace": "Avalonia.Android.Internal"})
        if name in ("Avalonia.Dialogs", "Avalonia.Controls.ColorPicker", "Avalonia.Themes.Fluent"):
            extra.append(("AvaloniaResource", "**/*.xaml", {}))
        if name == "Avalonia.Controls.ColorPicker":
            extra.append(("EmbeddedResource", "Themes/**/*.xaml", {}))
        if name in ("Avalonia.Fonts.Inter", "Avalonia.Dialogs"):
            extra.append(("AvaloniaResource", "Assets/*", {}))
        resources = any(kind == "AvaloniaResource" for kind, _, _ in extra)
        dest = project(root, name, AVALONIA, modules[name], settings, extra, resources)
        copy_tree(files, folder, dest)
        if name == "Avalonia.Skia":
            adapt_skia(dest)
        if name == "Avalonia.Base":
            (dest / "SourceGeneratorAttributes.cs").write_bytes(files["src/Shared/SourceGeneratorAttributes.cs"])
            for shared in ("StringCompatibilityExtensions.cs", "StreamCompatibilityExtensions.cs"):
                (dest / shared).write_bytes(files["src/Shared/" + shared])
        if name == "Avalonia.Remote.Protocol":
            for file in ("Key.cs", "PhysicalKey.cs"):
                (dest / file).write_bytes(files["src/Avalonia.Base/Input/" + file])


def prepare(root, cache):
    root.mkdir(parents=True, exist_ok=False)
    (root.parent / "licenses").mkdir(exist_ok=True)
    for name in ("SkiaSharp", "HarfBuzzSharp"):
        drawing(root, name, cache)
    avalonia(root, cache)
    print(f"Prepared {len(PROJECTS)} managed graphics and UI projects.")


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("root", type=Path)
    cli.add_argument("--cache", type=Path)
    args = cli.parse_args()
    prepare(args.root, args.cache)
