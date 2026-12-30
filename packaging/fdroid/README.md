# Building the XCAN F-Droid candidate

This is preparation for review of the next public Android release. XCAN has one shared application. The catalog build has a separate package ID, `org.canadaverse.meshcore.xcan.fdroid`, so an independent signature cannot replace a GitHub installation. Each installation has its own contacts, history, settings and Android Keystore entries. Connect only one client to the radio at a time.

## Review status

There is no catalog submission or acceptance yet. [F-Droid’s inclusion policy](https://f-droid.org/en/docs/Inclusion_Policy/) requires reviewers to be able to account for binary dependencies. NuGet is outside the published list of trusted binary feeds. Ask the maintainers about the .NET SDK, Android workload and remaining libraries before proposing inclusion. Passing the scanner alone cannot settle this.

The distribution flag removes the GitHub release client, download and restart code, settings and background update checks during compilation. Updates come through F-Droid. The standard Android build retains the GitHub updater. Both phone builds skip the desktop host, serial ports and Windows password provider. The Android activity still supplies Bluetooth, notifications and Keystore protection.

## Rehearse the build

Use a clean Linux x86-64 checkout with Bash, Git, Python 3.11 or newer, curl, tar, coreutils, OpenJDK 21, Android SDK platform 36, NDK r28c and build tools 36.0.0. Set `ANDROID_HOME`, `ANDROID_NDK_HOME` and `JAVA_HOME`. The recipe verifies the Linux .NET SDK archive and installs the Android workload in a temporary directory. The first restore and workload setup need network access.

```sh
bash packaging/fdroid/build.sh --preview
python3 packaging/fdroid/metadata.py --preview --output dist/draft
```

The unsigned APK, checksum, manifest summary and dependency inventory are in `dist/fdroid/`. The preview metadata pins the checkout for testing. Keep preview metadata out of fdroiddata. Keep signing keys off the builder. A GitHub Actions run builds this candidate, runs the upstream F-Droid checks and launches a temporarily signed copy twice in a disposable Android 15 emulator. The unsigned artifact is verified again after the test. This is a Linux rehearsal. The official build server has its own dependency and network rules.

## Source review

* `sources.py` pins upstream revisions and archive digests. It copies C# source into small projects built by the same SDK. CommunityToolkit.Mvvm and its generators, Dapper, QRCoder, Bouncy Castle, Microsoft.Data.Sqlite and SQLitePCLRaw use these source projects in the catalog recipe. The QR build uses the portable matrix and PNG APIs. The source scripts never execute build steps supplied in downloaded archives.
* `native_sqlite.py` verifies [SQLite 3.53.3](https://sqlite.org/releaselog/3_53_3.html) and builds the database engine for Android ARM64 and x86-64 with NDK r28c. The same options are used for the Linux integration tests. Set `XCAN_VERIFY_SOURCES=1` for those tests and provide a C compiler. The build checks the SQLite source ID in both packaged libraries.
* `verify.py` checks the package ID, SDK levels, architectures, permissions, absence of update code, project references and resolved package hashes. `review.json` distinguishes source projects from restored packages. A restore includes tooling and platform alternatives that can be absent from the APK.
* Check the licenses and source of the runtime libraries, Android native libraries, build tools, Inter font, translations, map styles and artwork. See [third-party notices](../../THIRD-PARTY-NOTICES.md) and [network behaviour](../../XCAN.md#privacy-and-network-access). Discuss optional network services and any applicable anti-features with reviewers. Keep scanner findings visible.
* The pinned source archives and the NuGet packages have different trust requirements. An upstream commit or a matching hash alone does not establish F-Droid eligibility. Verify the project’s release history or evidence of active use for the fork.

## Handoff for the next stable version

1. Set a new stable version and increasing Android code in `src/MC1.Android/MC1.Android.csproj`. Update the GitHub package checks. Add release notes under `fastlane/metadata/android/en-US/changelogs/<code>.txt`, with at most 500 characters. Review screenshots for personal information.
2. From a clean checkout of the published release tag, run `python3 packaging/fdroid/metadata.py --tag "$TAG" --output ../fdroiddata/metadata`. The script checks the tag, source revision, version and changelog. Run `bash packaging/fdroid/build.sh` without the preview switch and verify the inventory again.
3. In a clean fdroiddata checkout run `fdroid lint org.canadaverse.meshcore.xcan.fdroid`, `fdroid scanner --exit-code org.canadaverse.meshcore.xcan.fdroid` and `fdroid build --test org.canadaverse.meshcore.xcan.fdroid`. Confirm the reviewer environment supplies the toolchain and accepts every remaining binary source. Resolve any findings before seeking inclusion.
4. Follow the [submission guide](https://f-droid.org/en/docs/Submitting_to_F-Droid_Quick_Start_Guide/) for an independent review. Keep automatic metadata updates disabled until maintainers agree on a suitable build recipe and tag policy.
