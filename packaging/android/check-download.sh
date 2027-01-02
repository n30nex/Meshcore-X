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
    adb logcat -c
    adb shell am start -W -n "$entry" | tee launch.txt
    # ActivityManager's short launch timer may expire on a 16 KiB system
    # image or when translating ARM on an x86 host. Require a real displayed
    # activity from THIS launch as well as the process/resume checks below.
    if ! grep -q 'Status: ok' launch.txt; then
        grep -q 'Status: timeout' launch.txt || return 1
        echo "Measuring launch after timeout for $run"
        local tries=16
        if [[ "$run" == translated-arm64 ]]; then tries=80; fi
        for ((i=0; i<tries; i++)); do
            sleep 3
            adb logcat -d ActivityTaskManager:I '*:S' > display.txt
            if grep -Fq "Displayed $entry" display.txt; then break; fi
            if (( i % 10 == 0 )); then
                adb shell dumpsys window | grep -E 'mCurrentFocus|mFocusedApp' || true
                adb shell ps -A -o PID,NAME,TIME,STAT | grep -F "$app" || true
            fi
        done
        adb exec-out screencap -p > "$RUNNER_TEMP/xcan-$run-delay.png"
        adb logcat -d -b crash | tail -40
        adb logcat -d | grep -iE 'Displayed |Start proc .*xcan| ANR in |Fatal signal|Failed to open|nativebridge|ndk_translation' | tail -35 || true
        if ! grep -F "Displayed $entry" display.txt; then
            if [[ "$run" == translated-arm64 ]]; then
                echo "Comparing original 1.11.3 under the same forced translation"
                adb uninstall "$app"
                timeout 150 adb install --no-streaming --abi arm64-v8a xcan-1.11.3.apk
                adb shell am start -W -n "$entry" || true
                sleep 90
                adb exec-out screencap -p > "$RUNNER_TEMP/xcan-translated-1113.png"
                adb logcat -d | grep -E 'Displayed .*xcan|Start proc .*xcan' | tail -15 || true
            fi
            return 1
        fi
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
    # Installation uses the real package manager. A forced ARM process
    # here runs through an x86 emulator's translator, not ARM hardware.
    # Keep that timing test independent from the installation result.
    if [[ "${XCAN_TRANSLATE_ARM:-false}" == true ]]; then
        check_install translated-arm64 --abi arm64-v8a
    else
        timeout 150 adb install --no-streaming --abi arm64-v8a xcan-1.12.apk
        adb shell dumpsys package "$app" > pkg.txt
        echo 'ARM64 installation only. Native ARM launch not tested on this x86 runner.' >> "$GITHUB_STEP_SUMMARY"
    fi
    grep -F 'primaryCpuAbi=arm64-v8a' pkg.txt
    adb uninstall "$app"
fi
