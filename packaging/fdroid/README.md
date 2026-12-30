# Building the XCAN F-Droid candidate

This is preparation for review of the next public Android release. XCAN has one shared application. The catalog build has a separate package ID, `org.canadaverse.meshcore.xcan.fdroid`, so an independent signature cannot replace a GitHub installation. Each installation has its own contacts, history, settings and Android Keystore entries. Connect only one client to the radio at a time.

## Review status

There is no catalog submission or acceptance yet. [F-Droid’s inclusion policy](https://f-droid.org/en/docs/Inclusion_Policy/) requires reviewers to be able to account for binary dependencies. NuGet is outside the published list of trusted binary feeds. Ask the maintainers about the .NET SDK, Android workload and remaining libraries before proposing inclusion. Passing the scanner alone cannot settle this.

The distribution flag removes the GitHub release client, download and restart code, settings and background update checks during compilation. Updates come through F-Droid. The standard Android build retains the GitHub updater. Both phone builds skip the desktop host, serial ports and Windows password provider. The Android activity still supplies Bluetooth, notifications and Keystore protection.

## Rehearse the build

Use a clean Linux x86-64 checkout with Bash, Git, Python 3.11 or newer, curl, tar, coreutils, OpenJDK 21, Android SDK platform 36, NDK r28c and build tools 36.0.0. Set `ANDROID_HOME`, `ANDROID_NDK_HOME` and `JAVA_HOME`. The recipe verifies the Linux .NET SDK archive and installs the Android workload in a temporary directory. The source downloads, workload setup and package staging need network access. The app restore uses a fresh cache and only a locally staged feed.

```sh
bash packaging/fdroid/build.sh --preview
python3 packaging/fdroid/metadata.py --preview --output dist/draft
```

The unsigned APK, checksum, manifest summary and dependency inventory are in `dist/fdroid/`. The preview metadata pins the checkout for testing. Keep preview metadata out of fdroiddata. Keep signing keys off the builder. A GitHub Actions run builds this candidate, runs the upstream F-Droid checks and launches a temporarily signed copy twice in a disposable Android 15 emulator. The unsigned artifact is verified again after the test. This is a Linux rehearsal. The official build server has its own dependency and network rules.

## Source review

* `sources.py` pins upstream revisions and archive digests. It copies C# source into small projects built by the same SDK. CommunityToolkit.Mvvm and its generators, Dapper, QRCoder, Bouncy Castle, MicroCom.Runtime, Microsoft.Data.Sqlite and SQLitePCLRaw use these source projects in the catalog recipe. The QR build uses the portable matrix and PNG APIs. The source scripts never execute build steps supplied in downloaded archives.
* `native_sqlite.py` verifies [SQLite 3.53.3](https://sqlite.org/releaselog/3_53_3.html) and builds the database engine for Android ARM64 and x86-64 with NDK r28c. The same options are used for the Linux integration tests. Set `XCAN_VERIFY_SOURCES=1` for those tests and provide a C compiler. The build checks the SQLite source ID in both packaged libraries.
* `bindings.py` builds 44 Android support projects from the [Microsoft binding sources](https://github.com/dotnet/android-libraries/tree/bf08825d2026e8cce2c0a4b65d7fc34e8f4c1860). `bindings.lock.json` lists the matching Java archives, hashes and project relationships. AndroidX comes from Google Maven. Kotlin, Guava and other JVM inputs come from Maven Central. These are prebuilt Java libraries. The C# bindings are generated locally from the original transforms, a pinned upstream Kotlin interface fix and the .NET 10 compatibility changes in this directory. Regeneration can warn about legacy or duplicate Java interfaces. Check both compilation and device startup when changing versions.
* `feed.py` checks each NuGet archive against `nuget.lock.json` before the app restore. All 22 remaining package versions and raw archive hashes are pinned. The host SDK, installed Android workload and optional test tools are separate inputs. A changed archive or an unexpected package fails the build. Inspect the dependency graph, licenses and source revisions before changing the pins.
* `verify.py` checks the package ID, SDK levels, architectures, permissions, absence of update code, project references and resolved package hashes. `review.json` lists source projects, installed SDK packs, packaged native libraries and the remaining app restore inputs separately. The check also verifies the original source license files inside the APK. A restore includes tooling and platform alternatives that can be absent from the APK.
* Check the licenses and source of the runtime libraries, Android native libraries, build tools, Inter font, translations, map styles and artwork. See [third-party notices](../../THIRD-PARTY-NOTICES.md) and [network behaviour](../../XCAN.md#privacy-and-network-access). Discuss optional network services and any applicable anti-features with reviewers. Keep scanner findings visible.
* The pinned source archives and the NuGet packages have different trust requirements. An upstream commit or a matching hash alone does not establish F-Droid eligibility. Verify the project’s release history or evidence of active use for the fork.

## Remaining source work

The Linux experiment keeps the same C# UI and radio implementation. The following dependencies still need a source recipe or confirmation from F-Droid maintainers. None of these approvals has been assumed.

| Component | Current input | Work to resolve |
| --- | --- | --- |
| Android runtime and build tools | Linux .NET SDK 10.0.405, Android workload, Mono 10.0.16 | Seek agreement on the bootstrap compiler. Review the [runtime](https://github.com/dotnet/runtime/tree/v10.0.16) and [Android build](https://github.com/dotnet/android) for ARM64 and x86-64 runtime and reference packs. The Linux Mono package alone cannot target Android. |
| UI and XAML compiler | Avalonia 11.3.22 | Rebuild the relevant [Avalonia projects](https://github.com/AvaloniaUI/Avalonia/blob/627ae9ef921621e27e7aa58df2796fbadb50af88/Documentation/build.md) and their pinned XamlX sources. Build reporting is disabled in this recipe. |
| Drawing and text | SkiaSharp 3.119.4 and HarfBuzzSharp 8.3.1.1 on Android | Build the bindings, native engines and third-party code from their respective upstream revisions. [SkiaSharp’s Android build](https://github.com/dotnet/SkiaSharp/blob/f568ac94dd768ef9a2f593537cfde2dd0d348ef5/native/android/build.cake) depends on a separate Skia checkout. Recheck 16 KB page compatibility, rendering and both ABIs. |
| Android libraries | Google Maven and Maven Central | Have reviewers verify the pinned Maven inputs and the generated C# bindings. Check notices and remove unused runtime components when feasible. |

Review the [F-Droid discussion on Xamarin builds](https://gitlab.com/fdroid/fdroiddata/-/issues/1529) before starting a catalog proposal. Checksums prove which files were used. They do not grant permission to use a binary feed.

## Handoff for the next stable version

1. Set a new stable version and increasing Android code in `src/MC1.Android/MC1.Android.csproj`. Update the GitHub package checks. Add release notes under `fastlane/metadata/android/en-US/changelogs/<code>.txt`, with at most 500 characters. Review screenshots for personal information.
2. From a clean checkout of the published release tag, run `python3 packaging/fdroid/metadata.py --tag "$TAG" --output ../fdroiddata/metadata`. The script checks the tag, source revision, version and changelog. Run `bash packaging/fdroid/build.sh` without the preview switch and verify the inventory again.
3. In a clean fdroiddata checkout run `fdroid lint org.canadaverse.meshcore.xcan.fdroid`, `fdroid scanner --exit-code org.canadaverse.meshcore.xcan.fdroid` and `fdroid build --test org.canadaverse.meshcore.xcan.fdroid`. Confirm the reviewer environment supplies the toolchain and accepts every remaining binary source. Resolve any findings before seeking inclusion.
4. Follow the [submission guide](https://f-droid.org/en/docs/Submitting_to_F-Droid_Quick_Start_Guide/) for an independent review. Keep automatic metadata updates disabled until maintainers agree on a suitable build recipe and tag policy.
