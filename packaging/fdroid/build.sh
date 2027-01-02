#!/usr/bin/env bash
# Produce an unsigned candidate from a source checkout. F-Droid signs approved builds.
set -euo pipefail
cd "$(dirname "$0")/../.."
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
export PYTHONDONTWRITEBYTECODE=1
unset XCAN_SOURCE_RUNTIME XCAN_RUNTIME_DIR XcanRuntimeSourceDir
case "$*" in
    --preview) preview=true ;;
    --source-mono) preview=false; export XCAN_SOURCE_RUNTIME=mono ;;
    --source-runtime) preview=false; export XCAN_SOURCE_RUNTIME=full ;;
    --check-ci-runtime)
        [[ ("${GITHUB_ACTIONS:-}" == true && "${RUNNER_OS:-}" == Linux) || "${GITLAB_CI:-}" == true ]]
        [[ -d "${RUNNER_TEMP:?}/runtime-packs" ]]
        preview=false
        export XCAN_SOURCE_RUNTIME=full
        ;;
    "") preview=false ;;
    *) echo 'Usage: bash packaging/fdroid/build.sh [--preview|--source-mono|--source-runtime]' >&2; exit 2 ;;
esac
[[ "$(uname -sm)" == 'Linux x86_64' ]] || { echo 'Use a Linux x86-64 builder.' >&2; exit 1; }
export ANDROID_HOME="${ANDROID_HOME:-${ANDROID_SDK_ROOT:-}}"
export JAVA_HOME="${JAVA_HOME:-/usr/lib/jvm/java-21-openjdk-amd64}"
tools="$ANDROID_HOME/build-tools/36.0.0"
[[ -x "$JAVA_HOME/bin/javac" && -x "$tools/aapt" && -f "$ANDROID_HOME/platforms/android-36/android.jar" ]] ||
    { echo 'OpenJDK 21, Android platform 36 and build tools 36.0.0 are required.' >&2; exit 1; }
export PATH="$JAVA_HOME/bin:$PATH"
for command in gn ninja; do
    command -v "$command" >/dev/null || { echo 'Install generate-ninja and ninja-build.' >&2; exit 1; }
done
gn --version
ninja --version
export ANDROID_NDK_HOME="${ANDROID_NDK_HOME:-$ANDROID_HOME/ndk/28.2.13676358}"
grep -F '28.2.13676358' "$ANDROID_NDK_HOME/source.properties"
# The managed compiler, XAML tooling and Android type maps embed build paths.
# Isolate each CI runner. A second build in this namespace must not reuse it.
export LC_ALL=C.UTF-8 TZ=UTC PYTHONHASHSEED=0
umask 022
workspace="$PWD"
export XCAN_SOURCE_COMMIT="$(git rev-parse HEAD)"
export SOURCE_DATE_EPOCH="$(git show -s --format=%ct HEAD)"
[[ "$XCAN_SOURCE_COMMIT" =~ ^[0-9a-f]{40}$ && "$SOURCE_DATE_EPOCH" =~ ^[0-9]+$ ]]
scratch=/tmp/meshcore-xcan-fdroid
mkdir -m 700 "$scratch" || { echo 'Use a clean, isolated Linux builder.' >&2; exit 1; }
trap 'rm -rf -- "$scratch"' EXIT
mkdir -p "$scratch/checkout" "$scratch/temp"
# Copy only tracked files from the scanner's working tree, without .git or caches.
git ls-files -z | tar -c --no-recursion --null -T - | tar -x -C "$scratch/checkout"
cd "$scratch/checkout"
if [[ -n "${XCAN_SOURCE_RUNTIME:-}" ]]; then
    mkdir "$scratch/builds"
    targets=(arm64 x64)
    if [[ "$XCAN_SOURCE_RUNTIME" == full ]]; then targets=(android arm64 x64); fi
    for target in "${targets[@]}"; do
        if [[ "${1:-}" == --check-ci-runtime ]]; then
            # CI alone splits source compilation across three jobs of this run.
            mkdir -p "$scratch/builds/$target"
            cp -r "$RUNNER_TEMP/runtime-packs/runtime-$target" "$scratch/builds/$target/out"
        else
            bash packaging/runtime-source/build.sh "$target" "$scratch/builds/$target"
        fi
    done
    export XCAN_RUNTIME_DIR="$scratch/runtime-packs"
    python3 -IB packaging/runtime-source/stage.py "$scratch/builds" "$XCAN_RUNTIME_DIR" "$XCAN_SOURCE_RUNTIME"
fi
export TMPDIR="$scratch/temp"
python3 -B packaging/fdroid/test_reproducible.py
export DOTNET_ROOT="$scratch/dotnet" DOTNET_CLI_HOME="$scratch/cli" NUGET_PACKAGES="$scratch/packages"
export PATH="$DOTNET_ROOT:$PATH"
mkdir -p "$DOTNET_ROOT"
sdk=10.0.405
sdk_sha512=04194d97c08e371b9a91fa0617ad23dc6b228d3f7c776201c01af1433d569f95f3f30c88c6617c3bbc70f54eb8b4c4333a8b02bdb3ec80fb684dce54e2a37da5
curl -fsSL --retry 3 -o "$scratch/sdk.tar.gz" \
    "https://builds.dotnet.microsoft.com/dotnet/Sdk/$sdk/dotnet-sdk-$sdk-linux-x64.tar.gz"
echo "$sdk_sha512  $scratch/sdk.tar.gz" | sha512sum --check -
tar xzf "$scratch/sdk.tar.gz" -C "$DOTNET_ROOT"
[[ "$(dotnet --version)" == "$sdk" ]]
export XCAN_WORKLOAD_FEED="$scratch/verified-workload"
export DOTNET_NUGET_SIGNATURE_VERIFICATION=true
python3 -IB packaging/fdroid/workload.py "$XCAN_WORKLOAD_FEED"

python3 packaging/fdroid/sources.py "$scratch/sources"
python3 packaging/fdroid/native_sqlite.py "$scratch/sources"
python3 packaging/fdroid/bindings.py "$scratch/sources/bindings"
python3 packaging/fdroid/graphics.py "$scratch/sources/graphics"
if [[ "${XCAN_VERIFY_SOURCES:-}" == 1 ]]; then
    # Test with the same C source and options, compiled for the runner itself.
    python3 packaging/fdroid/native_sqlite.py "$scratch/sources" --host \
        --cache "$scratch/sources/source-archives"
    for suite in MeshCore.Tests MC1.Core.Tests; do
        LD_LIBRARY_PATH="$scratch/sources:${LD_LIBRARY_PATH:-}" \
            dotnet test "tests/$suite" -c Release --artifacts-path "$PWD/artifacts/verify-source" \
            "-p:XcanSourceRoot=$scratch/sources" -p:UsedAvaloniaProducts=
    done
fi
project=src/MC1.Android/MC1.Android.csproj
settings=(
    -p:XcanFdroid=true "-p:XcanPatchPreview=${XcanPatchPreview:-false}" "-p:PerformancePreview=$preview"
    "-p:XcanSourceRoot=$scratch/sources"
    "-p:JavaSdkDirectory=$JAVA_HOME" "-p:AndroidSdkDirectory=$ANDROID_HOME"
    -p:Configuration=Release -p:UsedAvaloniaProducts= -p:ContinuousIntegrationBuild=true
    "-p:XcanRuntimeSourceDir=${XCAN_RUNTIME_DIR:-}"
    -p:Deterministic=true -p:EnableSourceLink=false -p:EnableSourceControlManagerQueries=false
    -p:IncludeSourceRevisionInInformationalVersion=false -p:DebugType=None -p:DebugSymbols=false
    "-p:CustomAfterMicrosoftCommonTargets=$PWD/packaging/fdroid/reproducible.targets"
    -p:AndroidBuildApplicationPackage=true -p:RestorePackagesWithLockFile=true
    # This APK has no single-file publishing step. The regular app build
    # retains the SDK analyzer. Its package is unnecessary for this variant.
    -p:EnableSingleFileAnalyzer=false
)
# The host SDK, workload and optional test harness are provisioned above.
# App restore is isolated from the SDK installation and the optional tests.
# A new package reference must fail, even if a test has already cached it.
export NUGET_PACKAGES="$scratch/app-packages" XCAN_SOURCE_ROOT="$scratch/sources"
export XCAN_EMPTY_FEED="$scratch/empty"
mkdir "$XCAN_EMPTY_FEED" "$NUGET_PACKAGES"
settings+=("-p:RestoreSources=$XCAN_EMPTY_FEED" -p:NuGetAudit=false)
dotnet restore "$project" "${settings[@]}"
dotnet restore "$project" --locked-mode "${settings[@]}"
python3 -u packaging/fdroid/native_graphics.py "$scratch/sources"
# Keep the generator's legacy Java warnings in the build log. Report
# the summary and any errors without flooding the Actions console.
dotnet build "$project" -c Release --no-restore "${settings[@]}" \
    '-clp:ErrorsOnly;Summary' "-flp:LogFile=$scratch/build.log;Verbosity=normal"
if [[ -n "${XCAN_SOURCE_RUNTIME:-}" ]]; then
    grep 'XCAN pack ' "$scratch/build.log" | sort -u
fi
app=org.canadaverse.meshcore.xcan.fdroid
if [[ "${XcanPatchPreview:-false}" == true ]]; then
    app="$(python3 -IB packaging/fdroid/feature.py XcanFdroidId)"
fi
dest=dist/fdroid
apk="$dest/$app.apk"
mkdir -p "$dest"
raw="src/MC1.Android/bin/Release/net10.0-android/$app.apk"
python3 -IB packaging/fdroid/reproducible.py apk "$raw" "$scratch/aligned-input.apk"
"$tools/zipalign" -f -P 16 4 "$scratch/aligned-input.apk" "$apk"
for kind in resources xmltree; do
    args=()
    if [[ "$kind" == xmltree ]]; then args=(--file AndroidManifest.xml); fi
    "$tools/aapt2" dump "$kind" "$raw" "${args[@]}" > "$scratch/before"
    "$tools/aapt2" dump "$kind" "$apk" "${args[@]}" > "$scratch/after"
    cmp "$scratch/before" "$scratch/after"
done
"$tools/zipalign" -c -P 16 4 "$apk"
"$tools/aapt" dump badging "$apk" > "$dest/badging.txt"
if "$tools/apksigner" verify "$apk" >/dev/null 2>&1; then
    echo 'The catalog candidate must be unsigned.' >&2
    exit 1
fi
# Use Debian's block decoder even when fdroidserver runs inside a virtualenv.
/usr/bin/python3 packaging/fdroid/verify.py "$dest" "$preview"
(cd "$dest" && sha256sum "$app.apk" > SHA256SUMS)
mkdir -p "$workspace/dist/fdroid"
cp "$apk" "$dest/badging.txt" "$dest/review.json" "$dest/SHA256SUMS" "$workspace/dist/fdroid/"
