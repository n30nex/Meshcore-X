# Building the XCAN F-Droid candidate

This directory prepares the Android app for independent catalog review. XCAN has one shared application. The catalog build has a separate package ID, `org.canadaverse.meshcore.xcan.fdroid`, so an independent signature cannot replace a GitHub installation. Each installation has its own contacts, history, settings and Android Keystore entries. Connect only one client to the radio at a time.

## Review status

[Packaging request for 1.11.3](https://gitlab.com/fdroid/rfp/-/work_items/5192) · [Build, scans and Android launch tests](https://github.com/n30nex/Meshcore-X/actions/runs/52864435420)

The 1.11.3 recipe passed the catalog checks, Android build and APK scan in a private fork of fdroiddata. The linked GitHub run tested the same application tag separately on Android 15.

An unsigned build is a review candidate. Only F-Droid can accept and publish it. [F-Droid’s inclusion policy](https://f-droid.org/en/docs/Inclusion_Policy/) requires reviewers to be able to account for binary dependencies. NuGet is outside the published list of trusted binary feeds. The app restores against an empty local feed. The .NET SDK, Android workload and Java inputs still require review. Passing the scanner alone cannot settle this.

The distribution flag removes the GitHub release client, download and restart code, settings and background update checks during compilation. Updates come through F-Droid. The standard Android build retains the GitHub updater. Both phone builds skip the desktop host, serial ports and Windows password provider. The Android activity still supplies Bluetooth, notifications and Keystore protection.

## Rehearse the build

Use a clean Linux x86-64 checkout with Bash, Git, system Python 3.11 or newer with the Debian python3-lz4 package, curl, tar, coreutils, a host C/C++ compiler, pkg-config, ICU, generate-ninja (gn), ninja-build, OpenJDK 21, Android SDK platform 36, NDK r28c and build tools 36.0.0. The catalog recipe installs build-essential for Skia’s host compiler check, the Debian 13 ICU library for .NET and the Android 36 packages via sdkmanager. A local fdroidserver test skips the privileged setup, so install these prerequisites first. Set `ANDROID_HOME`, `ANDROID_NDK_HOME` and `JAVA_HOME`. The recipe verifies the Linux .NET SDK archive and installs the Android workload in a temporary directory. Source downloads, the Android workload installation and Maven inputs require network access. The script checks each of 33 NuGet downloads against its SHA-256, identity, version, upstream commit, license field, Microsoft author signature and NuGet countersignature before installation. The Linux installer only sees this verified local feed. It can report skipping its own verification. The external verification step is mandatory. Optional test tools use a separate cache. App restore runs twice, including in locked mode, against a newly created empty directory with a fresh package cache.

```sh
bash packaging/fdroid/build.sh --preview
python3 packaging/fdroid/metadata.py --preview --output dist/draft
```

The unsigned APK, checksum, manifest summary and dependency inventory are in `dist/fdroid/`. The preview metadata pins the checkout for testing. Keep preview metadata out of fdroiddata. Keep signing keys off the builder. On a preview push, `rehearse.sh` checks out the public revision with fdroidserver, runs `fdroid build --test --scan-binary` using this metadata and compares the result to the recipe output. The Ubuntu runner provisions the build packages itself. Pull requests use the checked-out source directly because a synthetic merge commit may be unavailable upstream. A preview push also launches a temporarily signed copy twice in a disposable Android 15 emulator. The unsigned artifact is verified again after the test. This is a Linux rehearsal. The official build server has its own dependency and network rules.

## Source review

* `sources.py` pins upstream revisions and archive digests. It copies C# source into small projects built by the same SDK. CommunityToolkit.Mvvm and its generators, Dapper, QRCoder, Bouncy Castle, Microsoft.Data.Sqlite and SQLitePCLRaw use these source projects in the catalog recipe. The QR build uses the portable matrix and PNG APIs.
* `native_sqlite.py` verifies [SQLite 3.53.3](https://sqlite.org/releaselog/3_53_3.html) and builds the database engine for Android ARM64 and x86-64 with NDK r28c. The same options are used for the Linux integration tests. Set `XCAN_VERIFY_SOURCES=1` for those tests and provide a C compiler. The build checks the SQLite source ID in both packaged libraries.
* `bindings.py` builds 44 Android support projects from the [Microsoft binding sources](https://github.com/dotnet/android-libraries/tree/bf08825d2026e8cce2c0a4b65d7fc34e8f4c1860). `bindings.lock.json` lists the matching Java archives, hashes and project relationships. AndroidX comes from Google Maven. Kotlin, Guava and other JVM inputs come from Maven Central. These are prebuilt Java libraries. The C# bindings are generated locally from the original transforms, a pinned upstream Kotlin interface fix and the .NET 10 compatibility changes in this directory. Regeneration can warn about legacy or duplicate Java interfaces. Check both compilation and device startup when changing versions.
* `graphics.py` compiles [Avalonia 11.3.22](https://github.com/AvaloniaUI/Avalonia/tree/627ae9ef921621e27e7aa58df2796fbadb50af88), the XAML compiler, XamlX, Cecil and generators from pinned sources. It builds the managed SkiaSharp 3.119.4 and HarfBuzzSharp 8.3.1.1 bindings and adapts the Skia calls to match the binding APIs. Build reporting is omitted. Review changes to imported MSBuild targets and upstream code when changing pins.
* `native_graphics.py` builds the drawing and text engines with the NDK. It checks [Skia](https://github.com/mono/skia/tree/7dbfc07dd33181f84e0958afb7ee805c6c769f0b), the active dependency revisions in its DEPS file, `native.lock.json` and the C API exported on both ABIs. Camera RAW decoding is excluded. Gitiles archives can vary in timestamps, so their hashes cover the file tree, contents, executable flags and link targets. Links are never installed.
* `verify.py` requires all 77 source projects (4 app, 9 support, 44 bindings, 16 UI and drawing, 4 build tools), only project references, the empty restore feed and no app NuGet archives. It checks the manifest, updater exclusion, upstream notices, 16 KB native alignment and byte equality for both copies of SQLite, Skia and HarfBuzz. `review.json` lists the source revisions, Java inputs, native builds, installed SDK packs and packaged libraries separately.
* `runtime_audit.py` reads the compressed Android assembly stores with the build machine's LZ4 decoder. It compares all 177 managed and seven native workload files per ABI to the installed packs and the installed runtime files to the signed workload archives. It checks the remaining assembly names against the source graph. `runtimeAudit` separates these sets and records SHA-256 values. The Microsoft assemblies are prebuilt even though app restore needs no packages.
* Check the licenses and source of the runtime libraries, Android native libraries, build tools, Inter font, translations, map styles and artwork. See [third-party notices](../../THIRD-PARTY-NOTICES.md) and [network behaviour](../../XCAN.md#privacy-and-network-access). Discuss optional network services and any applicable anti-features with reviewers. Keep scanner findings visible.
* The compiler, runtime, Java archives and pinned sources have different trust requirements. An upstream commit or a matching hash alone does not establish F-Droid eligibility. Verify the project’s release history or evidence of active use for the fork.

## Outstanding catalog review

| Component | Next check |
| --- | --- |
| Compiler and SDK | Confirm the Linux .NET SDK 10.0.405 bootstrap, Android workload installation, builder packages and network policy with F-Droid maintainers. The SDK archive is pinned. The locked local workload feed is populated from NuGet. Signature verification establishes the origin of these packs, while inclusion remains a separate review. |
| Embedded .NET runtime | The APK still ships runtime binaries from the workload. The [10.0.16 source manifest](https://github.com/dotnet/dotnet/blob/70751fcf866e05a69b085a8d9e233b5da81aef80/src/source-manifest.json) identifies the [Mono and base library sources](https://github.com/dotnet/runtime/tree/e90aefe1c96f1632dd6892fb72fc179ef60d64a6). The [Android 36.1.2 build](https://github.com/dotnet/android/blob/01024bb616e7b80417a2c6d320885bfdb956f20a/Documentation/building/unix/instructions.md) also needs Java.Interop and native libraries. To replace them, rebuild both pack families for each ABI with their bootstrap tools, then recheck assembly versions and Android launch. Seek maintainer guidance first. A compiler exception alone cannot establish that the runtime is acceptable. |
| Java libraries | Have reviewers verify the free software licenses of the pinned Google Maven and Maven Central inputs and the generated C# bindings. Check notices and remove unused runtime components when feasible. |

Review the [F-Droid discussion on Xamarin builds](https://gitlab.com/fdroid/fdroiddata/-/issues/1529) before starting a catalog proposal. Checksums prove which files were used. They do not grant permission to use a binary feed.

## Independent build comparison

Run each build in a fresh Linux environment. The build takes an exclusive, fixed path under /tmp, copies only tracked files from the scanned checkout and disables embedded debug paths. It normalizes the timestamp and module ID of the generated unsigned resource designer before compilation. The Android resource string table is reordered with its references, then checked using aapt2 against the original resources and manifest. ZIP metadata and ordering are stable before alignment. Signed APKs are rejected.

Compare the SHA-256 of each **unsigned** APK in dist/fdroid/SHA256SUMS. Compare review.json for file, assembly and workload details. CI logs also include XCAN_ENTRY and XCAN_ASSEMBLY digests. A matching pair tests this recipe under those build environments. It does not imply equivalence to the separately distributed Android download or a decision on F-Droid policy.

## Stable release checks

For 1.11.3, use the **XCAN F-Droid candidate** workflow with the release tag field set to `1.11.3`. The workflow resolves the tag to a full commit and runs the same catalog recipe through fdroidserver without the preview flag. The recipe pins a full packaging commit. The generator compares it to the public release tag and allows changes only in a short list of F-Droid tooling, documentation and listing files. Its version code is `1110310`. The separate review branch supplies the release notes and validation tools. The generator refuses differences in application or dependency sources. Keep the changelog in Fastlane upstream. If a release tag predates the changelog, link reviewers to the file in the review branch.

The review workflow compares the two unsigned APK copies, checks the source commit, release mode, package identity and runtime inventory, runs the binary scanner and tests cold start and restart with an ephemeral signature. The uploaded APK remains unsigned. The Android package in the GitHub release uses a different app ID and cannot be submitted as this build.

## Handoff for the next stable version

1. Set a new stable version and increasing Android code in `src/MC1.Android/MC1.Android.csproj`. Update the GitHub package checks. Add release notes under `fastlane/metadata/android/en-US/changelogs/<code>.txt`, with at most 500 characters. Review screenshots for personal information.
2. From a clean checkout of the published release tag or its matching catalog branch, run `python3 packaging/fdroid/metadata.py --tag "$TAG" --output ../fdroiddata/metadata`. The script checks the tag, source revision, version and changelog. Run `bash packaging/fdroid/build.sh` without the preview switch and verify the inventory again.
3. In a clean fdroiddata checkout run `fdroid lint org.canadaverse.meshcore.xcan.fdroid`, `fdroid scanner --exit-code org.canadaverse.meshcore.xcan.fdroid` and `fdroid build --test org.canadaverse.meshcore.xcan.fdroid`. Confirm the reviewer environment supplies the toolchain and accepts every remaining binary source. Resolve any findings before seeking inclusion.
4. Follow the [submission guide](https://f-droid.org/en/docs/Submitting_to_F-Droid_Quick_Start_Guide/) for an independent review. Keep automatic metadata updates disabled until maintainers agree on a suitable build recipe and tag policy.
