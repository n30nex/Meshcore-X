#!/usr/bin/env bash
# Rehearse the catalog entry in a separate working directory on the Linux runner.
set -euo pipefail
[[ "$GITHUB_ACTIONS" == true && "$RUNNER_OS" == Linux ]]
if [[ -n "${RELEASE_TAG:-}" ]]; then
    [[ "$GITHUB_EVENT_NAME" == workflow_dispatch && "$RELEASE_TAG" =~ ^v?[0-9]+\.[0-9]+(\.[0-9]+)?$ ]]
    source_sha="$(git rev-parse HEAD)"
    [[ "$source_sha" == "$GITHUB_SHA" ]]
    preview=false
else
    [[ "$GITHUB_EVENT_NAME" == push ]]
    source_sha="$GITHUB_SHA"
    preview=true
fi
export XCAN_REVIEW_SHA="$source_sha"
[[ "$APP" == org.canadaverse.meshcore.xcan.fdroid && "$XCAN_REVIEW_SHA" =~ ^[0-9a-f]{40}$ ]]
cd "$RUNNER_TEMP/review"
[[ -f "metadata/$APP.yml" && ! -e build ]]
printf 'sdk_path: "%s"\nndk_paths:\n  r28c: "%s"\n' "$ANDROID_HOME" "$ANDROID_NDK_HOME" >config.yml
mkdir build
# Resolve the pinned checkout before fdroid reads the commit timestamp.
python - <<'PY'
from pathlib import Path
import os
import yaml
from fdroidserver import common

app = os.environ["APP"]
entry = yaml.safe_load(Path(f"metadata/{app}.yml").read_text())
if (entry["RepoType"] != "git" or entry["Repo"] != "https://github.com/n30nex/Meshcore-X.git" or
        entry["Builds"][0]["commit"] != os.environ["XCAN_REVIEW_SHA"]):
    raise ValueError("Unexpected catalog source")
common.get_config()
vcs = common.getvcs(entry["RepoType"], entry["Repo"], "build/" + app)
vcs.gotorevision(os.environ["XCAN_REVIEW_SHA"])
PY
# Use local test mode. The runner has the packages from the recipe's sudo step.
# A dedicated F-Droid build VM is still required for an official review.
export XCAN_VERIFY_SOURCES=1
fdroid build --test --stop --no-refresh --scan-binary "$APP"
[[ "$(git -C "build/$APP" rev-parse HEAD)" == "$source_sha" ]]
dist="build/$APP/dist/fdroid"
code="$(jq -er --arg rev "$source_sha" --argjson preview "$preview" \
    'select(.source==$rev and .preview==$preview) | .versionCode' "$dist/review.json")"
cmp "tmp/${APP}_$code.apk" "$dist/$APP.apk"
mkdir -p "$GITHUB_WORKSPACE/dist/fdroid"
cp "$dist/$APP.apk" "$dist/review.json" "$dist/badging.txt" "$dist/SHA256SUMS" "$GITHUB_WORKSPACE/dist/fdroid/"
(cd "$GITHUB_WORKSPACE/dist/fdroid" && sha256sum --check SHA256SUMS)
