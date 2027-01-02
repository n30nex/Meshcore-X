"""Generate a review draft from this checkout, or metadata for an exact release tag."""

import argparse
from pathlib import Path
import re
import subprocess
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[2]
PROJECT = "src/MC1.Android/MC1.Android.csproj"
APP = "org.canadaverse.meshcore.xcan.fdroid"
REPO = "https://github.com/n30nex/Meshcore-X"


def git(*args):
    return subprocess.check_output(["git", *args], cwd=ROOT, text=True).strip()


def version(preview):
    xml = ET.parse(ROOT / PROJECT)
    def property_value(key):
        tags = xml.findall(f"./PropertyGroup/{key}")
        return next(e.text for e in tags if (
            "PerformancePreview" in e.get("Condition", "") if preview else "Condition" not in e.attrib))
    name = property_value("ApplicationDisplayVersion")
    code = int(property_value("ApplicationVersion"))
    if not re.fullmatch(r"\d+\.\d+\.\d+" + (r"-perf\.\d+" if preview else ""), name) or code <= 0:
        raise ValueError("Unexpected Android version")
    return name, code


def render(preview, tag=None, source_runtime=False):
    if preview and source_runtime:
        raise ValueError("Use --source-runtime with an exact stable --tag")
    name, code = version(preview)
    commit = git("rev-parse", "HEAD")
    if not preview:
        # XCAN omits a zero patch in its public tag (1.12 for Android 1.12.0).
        labels = {name, name.removesuffix(".0")}
        if not tag or tag not in labels | {"v" + label for label in labels}:
            raise ValueError("Select the matching stable Android tag")
        # Package the tagged app with reviewed F-Droid tooling fixes. Refuse
        # differences in app files, project definitions or dependency sources.
        release = git("rev-parse", "refs/tags/" + tag + "^{commit}")
        listing = {
            ".github/workflows/xcan-fdroid.yml",
            ".github/workflows/xcan-runtime.yml",
            "packaging/runtime-source/build.sh",
            "packaging/runtime-source/hashing.py",
            "packaging/runtime-source/stage.py",
            "packaging/runtime-source/README.md",
            "packaging/fdroid/README.md",
            "packaging/fdroid/metadata.py",
            "packaging/fdroid/rehearse.sh",
            "packaging/fdroid/build.sh",
            "packaging/fdroid/verify.py",
            "packaging/fdroid/runtime_audit.py",
            "packaging/fdroid/workload.py",
            "packaging/fdroid/workload.lock.json",
            "packaging/fdroid/reproducible.py",
            "packaging/fdroid/reproducible.targets",
            "packaging/fdroid/test_reproducible.py",
            f"fastlane/metadata/android/en-US/changelogs/{code}.txt",
        }
        changed = git("diff", "--no-renames", "--name-only", release, commit).splitlines()
        if set(changed) - listing:
            raise ValueError("The app or build sources differ from the selected tag")
        if git("status", "--porcelain") or code <= 1110118:
            raise ValueError("Use a clean checkout of the next Android release with a new version code")
        notes = ROOT / f"fastlane/metadata/android/en-US/changelogs/{code}.txt"
        if not 0 < len(notes.read_text(encoding="utf-8").strip()) <= 500:
            raise ValueError("Provide a release-specific changelog of 1–500 characters")
    args = " --preview" if preview else ""
    packages = ""
    if source_runtime:
        args = " --source-runtime"
        packages = """
      - apt-get install -y --no-install-recommends autoconf automake autotools-dev
        cmake clang curl git gcc g++ make ccache cli-common-dev devscripts libicu-dev
        libc6-dev libkrb5-dev libssl-dev liblttng-ust-dev libunwind-dev zlib1g-dev
        gettext zip unzip libtool libtool-bin p7zip-full sqlite3 vim-common libncurses-dev
        libcurl4-openssl-dev linux-libc-dev lib32stdc++6 lib32z1 python3 python-is-python3
        llvm lld"""
    # Match fdroid rewritemeta, including the space before the folded UpdateCheckData value.
    return rf"""Categories:
  - Connectivity
  - Messaging
License: GPL-3.0-only
AuthorName: Canadaverse (n30nex)
WebSite: https://canadaverse.org/meshcore-xcan/
SourceCode: {REPO}
IssueTracker: {REPO}/issues
Changelog: {REPO}/releases

AutoName: MeshCore-XCAN

RepoType: git
Repo: {REPO}.git

Builds:
  - versionName: {name}
    versionCode: {code}
    commit: {commit}
    timeout: 10800
    sudo:
      - apt-get update
      - apt-get install -y --no-install-recommends build-essential pkg-config
      - apt-get install -y --no-install-recommends generate-ninja ninja-build python3-lz4
        openjdk-21-jdk-headless libicu76 libgssapi-krb5-2 tzdata{packages}
    output: dist/fdroid/{APP}.apk
    prebuild: sdkmanager "platforms;android-36" "build-tools;36.0.0"
    build:
      - export JAVA_HOME=/usr/lib/jvm/java-21-openjdk-amd64
      - bash packaging/fdroid/build.sh{args}
    ndk: r28c

AutoUpdateMode: None
UpdateCheckMode: Tags ^v?[0-9]+\.[0-9]+(\.[0-9]+)?$
UpdateCheckData:{' '}
  {PROJECT}|<ApplicationVersion>(\d+)</ApplicationVersion>|.|<ApplicationDisplayVersion>([\d.]+)</ApplicationDisplayVersion>
CurrentVersion: {name}
CurrentVersionCode: {code}
"""


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    mode = cli.add_mutually_exclusive_group(required=True)
    mode.add_argument("--preview", action="store_true")
    mode.add_argument("--tag")
    cli.add_argument("--source-runtime", action="store_true",
                     help="Build both Mono and .NET Android from source in the catalog job")
    cli.add_argument("--output", type=Path, required=True)
    args = cli.parse_args()
    content = render(args.preview, args.tag, args.source_runtime)
    args.output.mkdir(parents=True, exist_ok=True)
    path = args.output / (APP + ".yml")
    path.write_text(content, encoding="utf-8", newline="\n")
    print(path)
