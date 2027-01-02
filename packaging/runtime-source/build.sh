#!/usr/bin/env bash
# Build only the selected runtime family, outside the app and SDK worktrees.
set -euo pipefail
[[ "$(uname -sm)" == "Linux x86_64" && "$#" == 2 && "$2" == /* ]]
scripts="$(cd "$(dirname "$0")" && pwd)"
target="$1"
work="$2"
case "$target" in
    arm64|x64) project=runtime; revision=e90aefe1c96f1632dd6892fb72fc179ef60d64a6 ;;
    android) project=android; revision=01024bb616e7b80417a2c6d320885bfdb956f20a ;;
    *) exit 2 ;;
esac
export LC_ALL=C.UTF-8 TZ=UTC DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
export DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
export ANDROID_SDK_ROOT="${ANDROID_HOME:?}" ANDROID_NDK_ROOT="$ANDROID_HOME/ndk/28.2.13676358"
export ANDROID_NDK_HOME="$ANDROID_NDK_ROOT" ANDROID_NDK_LATEST_HOME="$ANDROID_NDK_ROOT"
export JAVA_HOME="${JAVA_HOME:?}"
[[ -f "$ANDROID_NDK_ROOT/source.properties" ]]
mkdir -m 700 "$work"
cd "$work"
mkdir out
git init -q "$project"
cd "$project"
git remote add origin "https://github.com/dotnet/$project.git"
git fetch --no-tags --depth=1 origin "$revision"
git checkout --detach FETCH_HEAD
[[ "$(git rev-parse HEAD)" == "$revision" ]]
export SOURCE_DATE_EPOCH="$(git show -s --format=%ct HEAD)"
printf '%s %s\n' "$project" "$revision" > "$work/out/source.txt"
trap 'df -h /tmp; du -sh . "$HOME/.nuget/packages" 2>/dev/null || true' EXIT
if [[ "$project" == runtime ]]; then
    ./build.sh -s mono+libs+packs.product -os android -arch "$target" -c Release \
        /p:ContinuousIntegrationBuild=true /p:RuntimeFlavor=Mono /p:UseNinja=true
    find artifacts/bin -iname 'libmonosgen-2.0.so' -o -name 'System.Private.CoreLib.dll'
    find artifacts/packages -iname '*.nupkg' -print | head -n 40 || true
    mapfile -t packs < <(find artifacts/packages -name "Microsoft.NETCore.App.Runtime.Mono.android-$target.*.nupkg" ! -name '*.symbols.nupkg')
    [[ "${#packs[@]}" == 1 ]]
    cp "${packs[0]}" "$work/out/"
else
    # Xamarin.Android's preparation step can replace platform-tools, even if the
    # shared SDK already contains a newer version. Let it provision its own SDK.
    # The app and the Mono builds keep using the original read-only toolchain.
    sdk_root="$work/android-sdk"
    mkdir "$sdk_root"
    for component in platforms/android-36 build-tools/36.0.0 ndk/28.2.13676358; do
        mkdir -p "$sdk_root/${component%/*}"
        cp -R --reflink=auto "$ANDROID_HOME/$component" "$sdk_root/$component"
    done
    if [[ -d "$ANDROID_HOME/licenses" ]]; then
        cp -R "$ANDROID_HOME/licenses" "$sdk_root/licenses"
    fi
    export ANDROID_HOME="$sdk_root" ANDROID_SDK_ROOT="$sdk_root" AndroidSdkDirectory="$sdk_root"
    export ANDROID_NDK_ROOT="$sdk_root/ndk/28.2.13676358"
    export ANDROID_NDK_HOME="$ANDROID_NDK_ROOT" ANDROID_NDK_LATEST_HOME="$ANDROID_NDK_ROOT"
    export AndroidNdkDirectory="$ANDROID_NDK_ROOT"
    export DOTNET_ROLL_FORWARD=Major CONFIGURATION=Release
    # Avoid mixing the runner's MSBuild tasks with the Android project's SDK.
    sdk=10.0.405
    archive="$work/dotnet-sdk-$sdk-linux-x64.tar.gz"
    digest=04194d97c08e371b9a91fa0617ad23dc6b228d3f7c776201c01af1433d569f95f3f30c88c6617c3bbc70f54eb8b4c4333a8b02bdb3ec80fb684dce54e2a37da5
    curl -fsSL --retry 3 "https://builds.dotnet.microsoft.com/dotnet/Sdk/$sdk/${archive##*/}" -o "$archive"
    echo "$digest  $archive" | sha512sum -c -
    export DOTNET_ROOT="$work/dotnet" PATH="$work/dotnet:$PATH"
    mkdir "$DOTNET_ROOT"
    tar xzf "$archive" -C "$DOTNET_ROOT"
    [[ "$(dotnet --version)" == "$sdk" ]]
    mkdir -p "$HOME/android-archives"
    cp -n "$archive" "$HOME/android-archives/"
    cmp "$archive" "$HOME/android-archives/${archive##*/}"
    sed -i "s|<MicrosoftDotnetSdkInternalPackageVersion>.*</MicrosoftDotnetSdkInternalPackageVersion>|<MicrosoftDotnetSdkInternalPackageVersion>$sdk</MicrosoftDotnetSdkInternalPackageVersion>|" eng/Versions.props
    grep -F "<MicrosoftDotnetSdkInternalPackageVersion>$sdk</MicrosoftDotnetSdkInternalPackageVersion>" eng/Versions.props
    export AndroidSupportedTargetJitAbis=arm64-v8a:x86_64 AndroidSupportedTargetAotAbis=arm64:x86_64
    # Mono and Emscripten manifests are still published under the 10.0.100 band.
    export VersionBand=10.0.100
    export NO_SUDO=true
    git submodule update --init --recursive --depth 1
    # The managed Android pack normally copies System.IO.Hashing from NuGet.
    # Rebuild the version referenced by this specific Android revision instead.
    git init -q "$work/hashing-src"
    git -C "$work/hashing-src" remote add origin https://github.com/dotnet/runtime.git
    git -C "$work/hashing-src" sparse-checkout set src/libraries/System.IO.Hashing/src
    git -C "$work/hashing-src" fetch --depth=1 --filter=blob:none --no-tags origin f57e6dc747158ab7ade4e62a75a6750d16b771e8
    git -C "$work/hashing-src" checkout --detach FETCH_HEAD
    python3 -IB "$scripts/hashing.py" "$work/hashing-src" "$work/hashing"
    export XcanHashing="$work/hashing/bin/Release/net10.0/System.IO.Hashing.dll"
    cp "$work/hashing/LICENSE.TXT" "$work/out/Hashing-LICENSE.TXT"
    python3 -IB - <<'PY'
from pathlib import Path
ref = '<PackageReference Include="System.IO.Hashing" Version="$(SystemIOHashingPackageVersion)" />'
# The NativeAOT project also writes into the shared Mono.Android output path.
for project in ("Mono.Android", "Microsoft.Android.Runtime.NativeAOT"):
    p = Path("src", project, project + ".csproj")
    s = p.read_text(encoding="utf-8")
    if s.count(ref) != 1:
        raise SystemExit("Unexpected Android framework references")
    p.write_text(s.replace(ref, '<Reference Include="System.IO.Hashing" HintPath="$(XcanHashing)" Private="true" />'),
                 encoding="utf-8")
PY
    make prepare PREPARE_CI_PR=1
    test -f "$sdk_root/platform-tools/adb"
    export DOTNET_ROOT="$PWD/bin/Release/dotnet"
    export PATH="$DOTNET_ROOT:$PATH"
    [[ "$(dotnet --version)" == "$sdk" ]]
    # Compile the solution and the three runtime pack projects. Installing
    # android-deps into a developer SDK and building IDE installers are separate.
    dotnet build Xamarin.Android.sln -c Release -v:minimal
    cmp "$XcanHashing" bin/Release/lib/xamarin.android/xbuild-frameworks/Microsoft.Android/36/System.IO.Hashing.dll
    cp bin/Release/lib/xamarin.android/xbuild-frameworks/Microsoft.Android/36/mono.android.jar "$work/out/"
    mapfile -t jars < <(find bin/Release/lib/packs -type f -name java_runtime_net6.jar)
    [[ "${#jars[@]}" == 1 ]]
    cp "${jars[0]}" "$work/out/"
    (cd "$work/out" && sha256sum mono.android.jar java_runtime_net6.jar > JAVA.SHA256SUMS)
    dotnet build build-tools/create-packs/Microsoft.Android.Runtime.Managed.proj -c Release
    for rid in android-arm64 android-x64; do
        dotnet build build-tools/create-packs/Microsoft.Android.Runtime.proj -c Release \
            "-p:AndroidRID=$rid" -p:AndroidRuntime=Mono
    done
    find bin -name '*Runtime*.nupkg'
    for name in Microsoft.Android.Runtime.36.android Microsoft.Android.Runtime.Mono.36.android-{arm64,x64}; do
        mapfile -t packs < <(find bin/BuildRelease -name "$name.*.nupkg" ! -name '*.symbols.nupkg')
        [[ "${#packs[@]}" == 1 ]]
        cp "${packs[0]}" "$work/out/"
    done
    unzip -p "$work"/out/Microsoft.Android.Runtime.36.android.*.nupkg runtimes/android/lib/net10.0/System.IO.Hashing.dll | cmp - "$XcanHashing"
fi
(cd "$work/out" && sha256sum *.nupkg > SHA256SUMS)
