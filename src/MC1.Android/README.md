# MeshCore-XCAN 1.5 for Android

**Preview 1** runs on 64-bit ARM phones and x86-64 emulators with Android 8 (API 26) or newer. The preview has its own app ID, `org.canadaverse.meshcore.xcan.preview`. It starts with a new profile and leaves other MeshCore installations alone.

## First connection

1. Open **XCAN Preview**. Choose the region your mesh uses, for example **YKF** for Waterloo Region. You can skip Beacon, change regions later, or opt in to an IP-based suggestion.
2. Disconnect the companion from other apps. In XCAN, choose **Bluetooth → Scan**. Allow **Nearby devices** when asked. Android 8–11 uses Location permission for BLE discovery and may require Location to be on.
3. Select your own MeshCore radio, tap **Connect** and confirm any pairing request on Android. Keep XCAN open for the initial contact, channel and message sync. A WiFi connection and a demo radio are also available.
4. Open **Chats** and select a Public or standard hashtag message. **Reception** shows local repeats, matched Beacon observations and the timeline. Tap **Compare** for two available paths. A missing location or an unmatched packet can leave the map empty. Android Back closes the details before leaving a chat.

## What to expect

- **More → Settings → Workspace → Appearance → Animate horizon** lets you play the Canadaverse background when Android animations are disabled. XCAN pauses the horizon on the map and when you leave the app.
- New Android profiles use Enter for line breaks. Tap the send arrow to transmit or change **Enter sends** in Chat settings.
- Use this as a foreground companion. Android can suspend connections in the background. There is no persistent notification service or USB serial transport in this preview.
- The radio delivers queued messages to the connected app. Another app may not receive that history when you switch back. Contacts, history and RX logs use app-private storage. Android automatic backup is disabled. Uninstalling the preview removes that local data.
- The phone does not request the radio's private key for RX logging during sync. Normal direct messages still arrive through the companion. The RX packet inspector cannot decode private message bodies that require that key.
- Keep RX logging on for local path comparisons. Beacon uses [live.meshcore.ca](https://live.meshcore.ca/) with your selected region. See [XCAN network access and privacy](../../XCAN.md). The IP suggestion is optional.
- To switch back to a computer, disconnect XCAN on Android first. To remove the test build, uninstall **XCAN Preview** from Android Settings.

## Build a local APK

Use the .NET 10 SDK with the Android workload, Android SDK platform 36 and build tools 36.0.0, and JDK 21. Set `ANDROID_HOME` and `JAVA_HOME` for your environment. Run from the repository root.

```sh
dotnet workload install android
dotnet build src/MC1.Android/MC1.Android.csproj -c Release -t:SignAndroidPackage
```

The local test package is `src/MC1.Android/bin/Release/net10.0-android/org.canadaverse.meshcore.xcan.preview-Signed.apk`. The SDK's development key signs local builds. Updating an existing install in place requires the same signing key. Keep keys outside the repository. Validate the signature with `apksigner verify --verbose` before installing.

The Android entry point hosts the shared Avalonia workspace. The desktop solution still builds without an Android workload. Run the phone layout checks with synthetic data from the repository root.

```sh
dotnet run --project tests/MC1.Windows.Screens -c Release -- screens Dark android-shell
```

For device testing, use a clean emulator first, then a known phone and companion. Verify the region picker with the keyboard up, Bluetooth permission denial and retry, pairing, sync, disconnect and reconnect. Compare a received Public and hashtag message against Beacon before treating live reception as verified. Test a background and resume cycle separately from a cold start.
