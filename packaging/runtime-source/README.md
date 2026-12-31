# Android runtime source check

The XCAN F-Droid build normally uses the signed SDK workload. This experiment replaces the shipped .NET and Android runtime inputs. It uses the same app sources and application ID as the F-Droid candidate. It never uses the public app signing key.

## Run on a fresh Linux x86-64 builder

1. Use a clean checkout with the matching release tag fetched. Run `python3 packaging/fdroid/metadata.py --tag 1.11.3 --source-runtime --output /tmp/xcan-review` to generate the **experimental** Debian Trixie build recipe. Install the listed build dependencies, set `JAVA_HOME` to OpenJDK 21 and point `ANDROID_HOME` at Android platform 36, build-tools 36.0.0 and NDK r28c. Use an unprivileged account with a clean home and enough temporary disk space for three checkouts and a graphics build.
2. Run `bash packaging/fdroid/build.sh --source-runtime`. Each runtime pack is compiled in the same job before XCAN builds. The optional `--source-mono` diagnostic keeps the Android host and bindings from the official workload.
3. Inspect the unsigned APK and `review.json` under `dist/fdroid/`. The full check requires 184 source runtime files for each of arm64-v8a and x86_64, no unmatched runtime files, and both source-built Java archives. The diagnostic expects 178 source files and six prebuilt runtime files per architecture.

## Inputs and checks

- The [runtime revision](https://github.com/dotnet/runtime/tree/e90aefe1c96f1632dd6892fb72fc179ef60d64a6) comes from [the .NET 10.0.16 source manifest](https://github.com/dotnet/dotnet/blob/70751fcf866e05a69b085a8d9e233b5da81aef80/src/source-manifest.json). Build Mono, framework libraries and product packs from this revision for both architectures.
- The [Android revision](https://github.com/dotnet/android/tree/01024bb616e7b80417a2c6d320885bfdb956f20a) comes from the 36.1.2 workload. Its local package version is 36.1.1. The local Mono package version is 10.0.16-ci. Staging checks the exact upstream commit recorded in each package as well as its local version. Use the public, digest-checked .NET 10.0.405 SDK in place of the internal bootstrap SDK. Use the 10.0.100 workload manifest band. Build the two Mono hosts, five platform assemblies and Java runtime classes. [System.IO.Hashing](https://github.com/dotnet/runtime/tree/f57e6dc747158ab7ade4e62a75a6750d16b771e8/src/libraries/System.IO.Hashing) is compiled from the referenced 9.0.4 sources with an empty package feed.
- CI can split compilation across three Linux workers and use `--check-ci-runtime` to test just the products from that pipeline. The catalog command builds all three locally. Staging checks revisions, expected identities and digests. The app uses a separate MSBuild directory and verifies every DLL extracted from its assembly stores and each runtime shared object against these files. For Java the audit checks the compiler input paths and class names in DEX. D8 transforms the class files, so this is a separate check from the byte comparisons.
- This is a source build of the **runtime payload**. Compiler bootstrapping still uses a prebuilt SDK, workload downloads and upstream build tools including NuGet packages. The original 33 workload inputs are verified before installation. That lock does not cover every build tool fetched by the two upstream repositories. The F-Droid team decides whether the toolchain is acceptable.

The normal candidate, release downloads and tag do not change when running this check.
