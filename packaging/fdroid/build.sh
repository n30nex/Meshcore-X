#!/usr/bin/env bash
# Produce an unsigned candidate from a source checkout. F-Droid signs approved builds.
set -euo pipefail
cd "$(dirname "$0")/../.."
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
export PYTHONDONTWRITEBYTECODE=1
case "$*" in
    --preview) preview=true ;;
    "") preview=false ;;
    *) echo 'Usage: bash packaging/fdroid/build.sh [--preview]' >&2; exit 2 ;;
esac
[[ "$(uname -sm)" == 'Linux x86_64' ]] || { echo 'Use a Linux x86-64 builder.' >&2; exit 1; }
export ANDROID_HOME="${ANDROID_HOME:-${ANDROID_SDK_ROOT:-}}"
export JAVA_HOME="${JAVA_HOME:-/usr/lib/jvm/java-21-openjdk-amd64}"
tools="$ANDROID_HOME/build-tools/36.0.0"
[[ -x "$JAVA_HOME/bin/javac" && -x "$tools/aapt" && -f "$ANDROID_HOME/platforms/android-36/android.jar" ]] ||
    { echo 'OpenJDK 21, Android platform 36 and build tools 36.0.0 are required.' >&2; exit 1; }
export PATH="$JAVA_HOME/bin:$PATH"
scratch="$(mktemp -d)"
trap 'rm -rf -- "$scratch"' EXIT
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
feed=https://api.nuget.org/v3/index.json
dotnet workload install android --skip-manifest-update --source "$feed"
python3 packaging/fdroid/sources.py "$scratch/sources"
python3 packaging/fdroid/native_sqlite.py "$scratch/sources"
python3 packaging/fdroid/bindings.py "$scratch/sources/bindings"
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
    -p:XcanFdroid=true "-p:PerformancePreview=$preview"
    "-p:XcanSourceRoot=$scratch/sources"
    "-p:JavaSdkDirectory=$JAVA_HOME" "-p:AndroidSdkDirectory=$ANDROID_HOME"
    -p:Configuration=Release -p:UsedAvaloniaProducts= -p:ContinuousIntegrationBuild=true
    -p:AndroidBuildApplicationPackage=true -p:RestorePackagesWithLockFile=true
)
# The host SDK, workload and optional test harness are provisioned above.
# Use a new package folder and only the checked local feed for the actual app.
export NUGET_PACKAGES="$scratch/app-packages" XCAN_SOURCE_ROOT="$scratch/sources"
python3 packaging/fdroid/feed.py "$scratch/app-feed"
dotnet restore "$project" --source "$scratch/app-feed" "${settings[@]}"
dotnet restore "$project" --locked-mode --source "$scratch/app-feed" "${settings[@]}"
# Keep the generator's legacy Java warnings in the build log. Report
# the summary and any errors without flooding the Actions console.
dotnet build "$project" -c Release --no-restore "${settings[@]}" \
    '-clp:ErrorsOnly;Summary' "-flp:LogFile=$scratch/build.log;Verbosity=normal"
app=org.canadaverse.meshcore.xcan.fdroid
dest=dist/fdroid
apk="$dest/$app.apk"
mkdir -p "$dest"
"$tools/zipalign" -f -P 16 4 "src/MC1.Android/bin/Release/net10.0-android/$app.apk" "$apk"
"$tools/zipalign" -c -P 16 4 "$apk"
"$tools/aapt" dump badging "$apk" > "$dest/badging.txt"
if "$tools/apksigner" verify "$apk" >/dev/null 2>&1; then
    echo 'The catalog candidate must be unsigned.' >&2
    exit 1
fi
python3 packaging/fdroid/verify.py "$dest" "$preview"
(cd "$dest" && sha256sum "$app.apk" > SHA256SUMS)
