#!/usr/bin/env bash
# Only for the disposable Actions runner. Never install on an attached device.
set -euo pipefail
[[ "$GITHUB_ACTIONS" == true && "$RUNNER_OS" == Linux ]]
app=org.canadaverse.meshcore.xcan.fdroid
apk="$GITHUB_WORKSPACE/dist/fdroid/$app.apk"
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
sdkmanager 'emulator' "$image" > sdk.log || { tail -20 sdk.log; exit 1; }
avd="$ANDROID_AVD_HOME/xcan.avd"
avdmanager create avd -n xcan -k "$image" --device pixel_6 -p "$avd" <<<no
test -s "$avd/config.ini"
if [[ ! -s "$ANDROID_AVD_HOME/xcan.ini" ]]; then
    printf 'avd.ini.encoding=UTF-8\npath=%s\ntarget=android-35\n' "$avd" > "$ANDROID_AVD_HOME/xcan.ini"
fi
emulator="$ANDROID_HOME/emulator/emulator"
"$emulator" -list-avds | tee avds.txt
grep -Fxq xcan avds.txt
"$emulator" -avd xcan -port 5554 -no-window -no-snapshot -no-audio \
    -no-boot-anim -gpu swiftshader -accel on -cores 2 -memory 3072 > emulator.log 2>&1 &
pid=$!
cleanup() {
    status=$?
    if [[ "$status" != 0 ]]; then
        tail -60 emulator.log
        timeout 10 adb logcat -d -b crash | tail -80 || true
        timeout 10 adb logcat -d | grep -Ei 'fatal|monodroid|xcan.fdroid|AndroidRuntime|System\.TypeLoadException' | tail -70 || true
    fi
    timeout 10 adb emu kill || true
    rm -f check.p12 check.apk check.apk.idsig
}
trap cleanup EXIT
# Temporary emulator-only signature. The original candidate stays unsigned.
keytool -genkeypair -keystore check.p12 -alias check -keyalg RSA -keysize 2048 -validity 2 \
    -storepass android -keypass android -dname "CN=Disposable XCAN emulator"
"$tools/apksigner" sign --ks check.p12 --ks-pass pass:android --out check.apk "$apk"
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
adb install -t check.apk
component="$(adb shell cmd package resolve-activity --brief -c android.intent.category.LAUNCHER \
    -a android.intent.action.MAIN "$app" | tr -d '\r' | tail -1)"
[[ "$component" == "$app/"* ]]
for launch in cold restart; do
    adb shell am start -W -n "$component" | tee start.log
    grep -q 'Status: ok' start.log
    sleep 12
    adb shell pidof "$app"
    adb shell dumpsys activity activities > state.txt
    grep -E '(mResumedActivity|topResumedActivity|ResumedActivity).*org\.canadaverse\.meshcore\.xcan\.fdroid/' state.txt
    adb shell dumpsys meminfo "$app" | grep -E 'TOTAL (PSS|RSS)'
    adb exec-out screencap -p > "$RUNNER_TEMP/xcan-$launch.png"
    adb shell am force-stop "$app"
done
(cd "$GITHUB_WORKSPACE/dist/fdroid" && sha256sum --check SHA256SUMS)
