#!/usr/bin/env bash
# Only a clean test build of the isolated preview may be installable here.
# The existing Android APK and unsigned catalog candidate are inputs only.
set -euo pipefail
[[ "$GITHUB_ACTIONS" == true && "$RUNNER_OS" == Linux && "$GITHUB_EVENT_NAME" == push ]]
[[ "$GITHUB_REPOSITORY" == n30nex/Meshcore-X && "$GITHUB_REF" == refs/heads/codex/xcan-stability-1121 ]]
tools="$ANDROID_HOME/build-tools/36.0.0"
edition="$1"
case "$edition" in
    feature) field=XcanMobileId; kind=Android ;;
    fdroid) field=XcanFdroidId; kind=F-Droid ;;
    *) exit 2 ;;
esac
app="$(python3 -IB "$GITHUB_WORKSPACE/packaging/fdroid/feature.py" "$field")"
[[ "$app" =~ ^org\.canadaverse\.meshcore\.xcan\.(fdroid\.)?p[0-9]+p[0-9]+$ ]]
source_apk="$2"
[[ -f "$source_apk" && ! -L "$source_apk" && ! -e check.apk ]]
"$tools/aapt" dump badging "$source_apk" > unsigned.txt
grep -F "package: name='$app' " unsigned.txt
if grep -q 'application-debuggable' unsigned.txt; then exit 2; fi
"$tools/zipalign" -c -P 16 4 "$source_apk"
if "$tools/apksigner" verify "$source_apk" &>/dev/null; then exit 2; fi
# This key is unique to one preview artifact and removed before installation.
umask 077
export PREVIEW_PASS
PREVIEW_PASS=$(openssl rand -hex 32)
temp_key=$(mktemp -d)
trap 'rm -f -- "$temp_key/test.p12"; rmdir -- "$temp_key"' EXIT
keytool -genkeypair -keystore "$temp_key/test.p12" -storetype PKCS12 -alias preview \
    -keyalg RSA -keysize 3072 -validity 3650 -storepass:env PREVIEW_PASS -keypass:env PREVIEW_PASS \
    -dname "CN=XCAN Installer Preview $kind"
"$tools/apksigner" sign --ks "$temp_key/test.p12" --ks-pass env:PREVIEW_PASS \
    --ks-key-alias preview --v4-signing-enabled false --out check.apk "$source_apk"
unset PREVIEW_PASS
"$tools/apksigner" verify --verbose --print-certs check.apk
"$tools/zipalign" -c -P 16 4 check.apk
