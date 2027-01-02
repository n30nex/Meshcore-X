# Sourced only after smoke.sh verified a freshly booted, disposable emulator.
# Test the original signed release bytes. Do not grant test-only installs or
# change installer policy. Both old and new artifacts have pinned digests.
[[ "$GITHUB_ACTIONS" == true && "$RUNNER_OS" == Linux && "$ANDROID_SERIAL" == emulator-5554 ]]
[[ "$(adb shell getprop ro.kernel.qemu | tr -d '\r')" == 1 ]]
[[ "$app" == org.canadaverse.meshcore.xcan ]]
fetch_installer() {
    local tag=$1 checksum=$2 file="xcan-$1.apk"
    curl --fail --show-error --silent --location --proto '=https' --retry 3 --max-time 200 \
        "https://github.com/n30nex/Meshcore-X/releases/download/$tag/MeshCore-XCAN-$tag-Android.apk" -o "$file"
    printf '%s  %s\n' "$checksum" "$file" | sha256sum -c -
    "$tools/apksigner" verify --verbose --print-certs "$file" | tee "$file.info"
    grep -Fxq "Signer #1 certificate SHA-256 digest: 0012ad2a8cdda744e92e81c8950a05965d126a37d1387880a0bfca2606c2a36e" "$file.info"
    "$tools/zipalign" -c -P 16 4 "$file"
}
fetch_installer 1.12 e5eb1400b44464ac82d44d703ebc86752c68120a5edc01f3a7bde66a2ede5a21
fetch_installer 1.11.3 3d52ee8fa3299e5cf518be77d2db347d4c93bfb40a805f6bc1363312b503a0e7
adb shell getprop ro.build.version.sdk
abi=$(adb shell getprop ro.product.cpu.abilist | tr -d '\r')
printf 'Supported emulator ABIs %s\n' "$abi"
adb shell getconf PAGE_SIZE
check_install() {
    local run=$1
    shift
    # Copy before installation, as when opening a complete local download.
    timeout 150 adb install --no-streaming "$@" xcan-1.12.apk
    adb shell dumpsys package "$app" > pkg.txt
    grep -F 'versionCode=1120010' pkg.txt
    grep -E 'primaryCpuAbi=|versionName=|installerPackageName=' pkg.txt
    local entry
    entry="$(adb shell cmd package resolve-activity --brief -c android.intent.category.LAUNCHER \
        -a android.intent.action.MAIN "$app" | tr -d '\r' | tail -1)"
    [[ "$entry" == "$app/"* ]]
    adb shell am start -W -n "$entry" | tee launch.txt
    # Native-bridge translation can exceed ActivityManager's launch timer.
    # Still require a real displayed application window and a live, resumed
    # process after startup. A timeout on its own cannot prove a launch.
    if ! grep -q 'Status: ok' launch.txt; then
        [[ "$run" == translated-arm64 ]] && grep -q 'Status: timeout' launch.txt || return 1
        echo 'Measuring delayed ARM translation separately'
        for i in $(seq 1 24); do
            sleep 3
            adb shell dumpsys window windows > windows.txt
            if grep -F 'mCurrentFocus=' windows.txt | grep -Fq "$entry"; then break; fi
        done
        adb exec-out screencap -p > "$RUNNER_TEMP/xcan-$run-delay.png"
        adb logcat -d -b crash | tail -40
        adb logcat -d | grep -iE 'Displayed |Start proc .*xcan| ANR in |Fatal signal|Failed to open|nativebridge|ndk_translation' | tail -35 || true
        grep -F 'mCurrentFocus=' windows.txt | grep -F "$entry"
    fi
    sleep 15
    adb shell pidof "$app"
    adb shell dumpsys activity activities > resumed.txt
    grep -E '(mResumedActivity|topResumedActivity|ResumedActivity)' resumed.txt | grep -F "$app/"
    adb exec-out screencap -p > "$RUNNER_TEMP/xcan-$run.png"
    test -s "$RUNNER_TEMP/xcan-$run.png"
    adb shell am force-stop "$app"
}
# Uninstalls below are limited to the copy this test installed on the new AVD.
[[ -z "$(adb shell pm list packages "$app" | tr -d '\r')" ]]
check_install clean
adb uninstall "$app"
timeout 150 adb install --no-streaming xcan-1.11.3.apk
check_install upgrade -r
adb uninstall "$app"
if [[ ",$abi," == *,arm64-v8a,* ]]; then
    check_install translated-arm64 --abi arm64-v8a
    grep -F 'primaryCpuAbi=arm64-v8a' pkg.txt
    adb uninstall "$app"
fi
