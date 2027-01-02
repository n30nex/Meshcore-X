#!/usr/bin/env bash
# Only for the disposable Actions runner. Never install on an attached device.
set -euo pipefail
[[ "$GITHUB_ACTIONS" == true && "$RUNNER_OS" == Linux ]]
published=false
installable=false
recheck=false
case "${1:-fdroid}" in
    published)
        published=true
        app=org.canadaverse.meshcore.xcan
        ;;
    fdroid)
        app=org.canadaverse.meshcore.xcan.fdroid
    if [[ "${XcanPatchPreview:-false}" == true ]]; then
        app="$(python3 -IB packaging/fdroid/feature.py XcanFdroidId)"
    fi
        apk="$GITHUB_WORKSPACE/dist/fdroid/$app.apk"
        expected="$(awk '{print $1}' "$GITHUB_WORKSPACE/dist/fdroid/SHA256SUMS")"
        ;;
    signed-preview|signed-fdroid)
        [[ "$GITHUB_REF" == refs/heads/codex/xcan-stability-1121 && "$GITHUB_EVENT_NAME" == push ]]
        recheck=true
        [[ "$(cat "$RUNNER_TEMP/signed/commit.txt")" == "$GITHUB_SHA" ]]
        if [[ "$1" == signed-fdroid ]]; then
            app="$(python3 -IB packaging/fdroid/feature.py XcanFdroidId)"
            apk="$RUNNER_TEMP/signed/F-Droid.apk"
        else
            app="$(python3 -IB packaging/fdroid/feature.py XcanMobileId)"
            apk="$RUNNER_TEMP/signed/Android.apk"
        fi
        expected="$(awk '{print $1}' "$apk.sha256")"
        ;;
    feature)
    app="$(python3 -IB packaging/fdroid/feature.py XcanMobileId)"
    apk="$RUNNER_TEMP/phone/$(python3 -IB packaging/fdroid/feature.py Archive)"
    expected="$(jq -er --arg commit "$GITHUB_SHA" 'select(.commit==$commit) | .sha256' "$RUNNER_TEMP/phone/manifest.json")"
    ;;
  preview)
        app=org.canadaverse.meshcore.xcan.perf8
        apk="$RUNNER_TEMP/phone/MeshCore-XCAN-Performance-Preview-8-unsigned.apk"
        expected="$(jq -er --arg commit "$GITHUB_SHA" 'select(.commit==$commit) | .sha256' "$RUNNER_TEMP/phone/manifest.json")"
        ;;
    release)
        app=org.canadaverse.meshcore.xcan
        apk="$RUNNER_TEMP/phone/MeshCore-XCAN-unsigned.apk"
        expected="$(jq -er --arg commit "$GITHUB_SHA" 'select(.commit==$commit) | .sha256' "$RUNNER_TEMP/phone/manifest.json")"
        ;;
    *) exit 2 ;;
esac
if [[ "$GITHUB_REF" == refs/heads/codex/xcan-stability-1121 && "$GITHUB_EVENT_NAME" == push &&
    ( "${1:-fdroid}" == feature || "${1:-fdroid}" == fdroid ) ]]; then
    installable=true
fi
verify_input() {
    [[ "$expected" =~ ^[0-9a-f]{64}$ ]]
    [[ "$(sha256sum "$apk" | cut -d' ' -f1)" == "$expected" ]]
}
if ! "$published"; then verify_input; fi
tools="$ANDROID_HOME/build-tools/36.0.0"
image='system-images;android-35;default;x86_64'
export ANDROID_SERIAL=emulator-5554
export JAVA_HOME="$JAVA_HOME_21_X64"
export PATH="$JAVA_HOME/bin:$ANDROID_HOME/platform-tools:$ANDROID_HOME/cmdline-tools/latest/bin:$PATH"
scratch="$(mktemp -d)"
cd "$scratch"
if [[ ! -w /dev/kvm ]]; then
    sudo setfacl -m "u:$(id -u):rw" /dev/kvm
fi
# Keep the new Android CLI and the emulator on the same private AVD root.
export ANDROID_USER_HOME="$scratch/.android" ANDROID_EMULATOR_HOME="$scratch/.android"
export ANDROID_AVD_HOME="$ANDROID_USER_HOME/avd"
mkdir -p "$ANDROID_AVD_HOME"
if "$published" || "$recheck"; then
    sdkmanager --list > system-images.txt
    case "$2" in
        pages16k) image=$(awk '$1 ~ /^system-images;android-[0-9]+;google_apis_ps16k;x86_64$/ { print $1 }' system-images.txt | sort -Vu | tail -1) ;;
        android-30|android-35|android-36) image="system-images;$2;google_apis;x86_64" ;;
        *) exit 2 ;;
    esac
    [[ -n "$image" ]] && grep -Fq "$image" system-images.txt || exit 3
    echo "System image $image"
fi
sdkmanager 'emulator' 'build-tools;36.0.0' "$image" > sdk.log || { tail -20 sdk.log; exit 1; }
avd="$ANDROID_AVD_HOME/xcan.avd"
avdmanager create avd -n xcan -k "$image" --device pixel_6 -p "$avd" <<<no
test -s "$avd/config.ini"
if [[ ! -s "$ANDROID_AVD_HOME/xcan.ini" ]]; then
    printf 'avd.ini.encoding=UTF-8\npath=%s\ntarget=%s\n' "$avd" "$(cut -d';' -f2 <<<"$image")" > "$ANDROID_AVD_HOME/xcan.ini"
fi
emulator="$ANDROID_HOME/emulator/emulator"
"$emulator" -list-avds | tee avds.txt
grep -Fxq xcan avds.txt
# Exercise GLES on a phone-sized display. Avoid the headless host's Vulkan
# driver after a host emulator crash during the second activity launch.
"$emulator" -avd xcan -port 5554 -no-window -no-snapshot -no-audio \
    -no-boot-anim -gpu lavapipe -feature -Vulkan -skin 720x1600 -dpi-device 320 \
    -accel on -cores 2 -memory 3072 > emulator.log 2>&1 &
pid=$!
cleanup() {
    status=$?
    if [[ "$status" != 0 ]]; then
        kill -0 "$pid" 2>/dev/null || echo 'The emulator process exited during the test.'
        tail -60 emulator.log
        timeout 10 adb logcat -d -b crash | tail -80 || true
        timeout 10 adb logcat -d | grep -Ei 'fatal|monodroid|xcan.fdroid|AndroidRuntime|System\.TypeLoadException' | tail -70 || true
    fi
    timeout 10 adb emu kill || true
    rm -f check.p12 check.apk check.apk.idsig
}
trap cleanup EXIT
# Keep the catalog and release candidates unsigned. Only the isolated
# preview signs a distinct installable copy for testing and download.
if "$installable"; then
    bash "$GITHUB_WORKSPACE/packaging/android/prepare-preview.sh" "${1:-fdroid}" "$apk"
elif "$recheck"; then
    cp "$apk" check.apk
    "$tools/aapt" dump badging check.apk > signed.txt
    grep -F "package: name='$app' " signed.txt
    "$tools/apksigner" verify --verbose --print-certs check.apk
    "$tools/zipalign" -c -P 16 4 check.apk
elif ! "$published"; then
keytool -genkeypair -keystore check.p12 -alias check -keyalg RSA -keysize 2048 -validity 2 \
    -storepass android -keypass android -dname "CN=Disposable XCAN emulator"
"$tools/apksigner" sign --ks check.p12 --ks-pass pass:android --out check.apk "$apk"
fi
for i in $(seq 1 90); do
    kill -0 "$pid"
    if timeout 3 adb wait-for-device; then break; fi
done
timeout 5 adb wait-for-device
for i in $(seq 1 90); do
    kill -0 "$pid"
    [[ "$(adb shell getprop sys.boot_completed | tr -d '\r')" == 1 ]] && break
    sleep 2
done
[[ "$(adb shell getprop ro.kernel.qemu | tr -d '\r')" == 1 ]]
[[ "$(adb shell getprop sys.boot_completed | tr -d '\r')" == 1 ]]
adb shell input keyevent 82
adb shell wm size
adb shell wm density
if "$published"; then
    if [[ "$2" == pages16k ]]; then [[ $(adb shell getconf PAGE_SIZE | tr -d '\r') == 16384 ]]; fi
    source "$GITHUB_WORKSPACE/packaging/android/check-download.sh"
    exit 0
fi
if "$recheck"; then
    if [[ "$2" == pages16k ]]; then [[ $(adb shell getconf PAGE_SIZE | tr -d '\r') == 16384 ]]; fi
    # Verify side-by-side installation, using the unmodified stable APK.
    curl --fail --silent --show-error --location --proto '=https' --retry 3 --max-time 200 \
        https://github.com/n30nex/Meshcore-X/releases/download/1.12/MeshCore-XCAN-1.12-Android.apk -o stable.apk
    echo 'e5eb1400b44464ac82d44d703ebc86752c68120a5edc01f3a7bde66a2ede5a21  stable.apk' | sha256sum -c -
    "$tools/apksigner" verify stable.apk
    timeout 150 adb install --no-streaming stable.apk
fi
# A TCP or offline companion can be used without any Bluetooth hardware.
"$tools/aapt" dump badging check.apk > actual-badging.txt
if grep -E "^uses-(implied-)?feature:.*'android.hardware.bluetooth(_le)?'" actual-badging.txt; then
    echo 'Bluetooth must be optional for both Android editions.'
    exit 1
fi
timeout 150 adb install --no-streaming check.apk
if "$recheck"; then
    adb shell pm path org.canadaverse.meshcore.xcan | grep -F 'package:'
    adb shell pm path "$app" | grep -F 'package:'
    timeout 150 adb install --no-streaming -r check.apk
fi
component="$(adb shell cmd package resolve-activity --brief -c android.intent.category.LAUNCHER \
    -a android.intent.action.MAIN "$app" | tr -d '\r' | tail -1)"
[[ "$component" == "$app/"* ]]
for launch in cold restart; do
    echo "Checking $app on $launch"
    adb logcat -c
    adb shell am start -W -n "$component" | tee start.log
    if ! grep -q 'Status: ok' start.log; then
        grep -q 'Status: timeout' start.log
        for i in $(seq 1 30); do
            sleep 1
            adb logcat -d ActivityTaskManager:I '*:S' > displayed.log
            if grep -Fq "Displayed $component" displayed.log; then break; fi
        done
        grep -F "Displayed $component" displayed.log
    fi
    sleep 12
    kill -0 "$pid"
    adb shell pidof "$app"
    adb shell dumpsys activity activities > state.txt
    grep -E '(mResumedActivity|topResumedActivity|ResumedActivity)' state.txt | grep -F "$app/"
    adb shell dumpsys meminfo "$app" | grep -E 'TOTAL (PSS|RSS)'
    adb exec-out screencap -p > "$RUNNER_TEMP/xcan-$launch.png"
    test -s "$RUNNER_TEMP/xcan-$launch.png"
    adb shell am force-stop "$app"
    sleep 2
    if adb shell pidof "$app"; then
        echo 'XCAN did not stop cleanly.'
        exit 1
    fi
done
verify_input
if "$installable"; then
    kind=Android
    if [[ "${1:-fdroid}" == fdroid ]]; then kind=F-Droid; fi
    out="$RUNNER_TEMP/approved-preview"
    mkdir "$out"
    cp check.apk "$out/$kind.apk"
    (cd "$out" && sha256sum "$kind.apk" | tee "$kind.apk.sha256")
    printf '%s\n' "$GITHUB_SHA" > "$out/commit.txt"
    printf '%s\n' "$expected" > "$out/unsigned.sha256"
fi
