#!/usr/bin/env bash
set -euo pipefail
# A truncated NDK download can fail before compilation. Retry the
# same pinned tools only, and require the expected compiler and SDK.
for attempt in 1 2 3; do
  if sdkmanager 'platforms;android-36' 'build-tools;36.0.0' 'ndk;28.2.13676358' &&
     grep -Eq '^Pkg\.Revision[[:space:]]*=[[:space:]]*28\.2\.13676358[[:space:]]*$' "$ANDROID_NDK_HOME/source.properties" &&
     test -x "$ANDROID_NDK_HOME/toolchains/llvm/prebuilt/linux-x86_64/bin/clang" &&
     test -s "$ANDROID_HOME/platforms/android-36/android.jar" &&
     test -x "$ANDROID_HOME/build-tools/36.0.0/aapt"; then
    break
  fi
  if [[ "$attempt" == 3 ]]; then exit 1; fi
  sleep $((attempt * 15))
done
