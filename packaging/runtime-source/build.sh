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
    export DOTNET_ROLL_FORWARD=Major CONFIGURATION=Release
    export AndroidSupportedTargetJitAbis=arm64-v8a:x86_64 AndroidSupportedTargetAotAbis=arm64:x86_64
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
p = Path("src/Mono.Android/Mono.Android.csproj")
s = p.read_text(encoding="utf-8")
ref = '<PackageReference Include="System.IO.Hashing" Version="$(SystemIOHashingPackageVersion)" />'
if s.count(ref) != 1:
    raise SystemExit("Unexpected Android framework references")
p.write_text(s.replace(ref, '<Reference Include="System.IO.Hashing" HintPath="$(XcanHashing)" Private="true" />'),
             encoding="utf-8")
PY
    make prepare PREPARE_CI_PR=1
    make all
    make pack-dotnet
    find bin -name '*Runtime*.nupkg'
    for name in Microsoft.Android.Runtime.36.android Microsoft.Android.Runtime.Mono.36.android-{arm64,x64}; do
        mapfile -t packs < <(find bin/BuildRelease -name "$name.*.nupkg" ! -name '*.symbols.nupkg')
        [[ "${#packs[@]}" == 1 ]]
        cp "${packs[0]}" "$work/out/"
    done
    unzip -p "$work"/out/Microsoft.Android.Runtime.36.android.*.nupkg runtimes/android/lib/net10.0/System.IO.Hashing.dll | cmp - "$XcanHashing"
fi
(cd "$work/out" && sha256sum *.nupkg > SHA256SUMS)
