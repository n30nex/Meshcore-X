# MeshCore-XCAN 1.12.1 for Android

XCAN runs on 64-bit ARM phones and x86-64 emulators with Android 8 (API 26) or newer. Its app ID is `org.canadaverse.meshcore.xcan`. The older development app, XCAN Preview, keeps its own data. Disconnect it before connecting the public app.

## Choose your edition

- **Direct APK** uses the GitHub release and Android’s install prompt. Use the same channel for updates.
- **F-Droid** uses a separate app ID, `org.canadaverse.meshcore.xcan.fdroid`, and the [Canadaverse repository](https://canadaverse.org/fdroid/repo/). In F-Droid, go to Settings → Repositories, add the repository and check its signing fingerprint against the [Canadaverse download page](https://canadaverse.org/meshcore-xcan/). Install and update XCAN from that source. This community feed is independent of the official F-Droid catalog.
- **[1.12.1 Preview 3](../../XCAN-1.12.1-PREVIEW.md)** keeps both of these installations separate. Each app has its own history. Export an encrypted profile to move history between editions. Disconnect the other app before using the same radio.

## Install or update

Install the public APK over your existing public copy to keep your chats, contacts and RX logs. Uninstalling first removes that history.

1. Download the **MeshCore-XCAN-1.12.1-Android.apk** file from the [latest release](https://github.com/n30nex/Meshcore-X/releases/latest). The release includes a SHA-256 checksum for verification.
2. Open the APK from Downloads. If Android prompts you, allow this browser or file manager to install unknown apps. Tap **Install**. You can turn the permission back off afterward.
3. Open **MeshCore-XCAN**. For future updates, install the new official APK over this copy to keep local data.

## New in 1.12.1

Open **More → Tools → SSTV** to request missing packets, enable timed repairs for a broadcast, or verify a private picture exchange using Short or Binary. The app can use a TCP companion without a Bluetooth adapter. See [connections and picture recovery](../../XCAN-1.12.1.md).

## New in 1.12

Share a photo from another app or take a small camera snapshot. Crop and caption the picture under **More → Tools → SSTV**. Review the encoded picture and route before sending. [Read the picture and TCP guide](../../XCAN-1.12.md) for public channels, private offers, timing and Wi-Fi setup.

## New in 1.11.3

When reading older messages, tap the down arrow beside the chat title to catch up. The count stays clear of the conversation and your draft. The arrow shows **99+** for larger counts and exposes the full number to screen readers.

[Repeater settings, Beacon matches and CartoMini changes](../../XCAN.md#whats-new-in-1113)

## Updating from 1.11.1 or 1.11.2

For future updates, open **Settings → About → Updates**. Check for a release, choose **Download** and then **Save APK**. Open the verified APK from Files and confirm the update in Android.

## New in 1.11

Choose a palette in **Settings → Appearance**. Change the accent, message bubbles, icon style and spacing. Android also offers OLED black. Try reduced motion or low power to quiet the background while leaving radio alerts on.

## New in 1.10

Swipe to reply, tap a sender to mention them or drag the reception sheet down to return to your chat. Open **Network explorer** from Tools to see a station's known neighbours and routes. In **Settings → Notifications**, choose smart alerts, quiet hours and how often alerts can repeat. If Android interrupts a Bluetooth session, use **Retry now** to reconnect.

## Field mode and surveys

Choose **Map → Coverage → Heard & Reach**. Use a fixed point while stationary or choose phone GPS for fresh positions. Start a GPS survey with XCAN open and grant location permission if you want to use phone GPS. Look for the ongoing survey notification before leaving the app. A supported background survey can continue with the screen off. Stop the survey when finished. The last 2,000 readings stay in memory unless you choose **Save survey locally**. That stores their locations, signal levels, timestamps and repeater details on this device. **History** lets you view or delete up to 20 saved surveys per radio. XCAN radio backups exclude surveys. On desktop, to plot past receptions, choose **Match GPX** and select a timestamped track recorded during the same period as your RX log. A two-way test on Home sends direct traces after confirmation.

Chats keep your place when new messages arrive. Tap the new-message count or scroll to the bottom to catch up. The antenna counts Beacon stations and the handheld radio counts local paths. Tap a reception count or message to see the map and timeline. Turn on **Radio details** for signal and hop information.

In **More → Settings**, search for **Chat text size** or **Bubble spacing** to adjust the layout.

## First connection

1. Choose the region your mesh uses, for example **YKF** for Waterloo Region. You can skip Beacon, change regions later, or opt in to an IP-based suggestion.
2. Disconnect the companion from other apps. In XCAN, choose **Bluetooth → Scan**. Allow **Nearby devices** when asked. Android 8–11 uses Location permission for BLE discovery and may require Location to be on.
3. Select your own MeshCore radio, tap **Connect** and confirm any pairing request on Android. Keep XCAN open for the initial contact, channel and message sync. A WiFi connection and a demo radio are also available.
4. Open **Chats** and select a Public or standard hashtag message. **Reception** shows local repeats, matched Beacon observations and the timeline. Tap an arrival to see the hops on its route. Tap again to collapse it. A missing location or an unmatched packet can leave the map empty. Android Back closes the details before leaving a chat.

## Listen with your screen off

Connect to your Bluetooth radio with XCAN open. Allow notifications when Android asks. Once the radio is ready, the quiet Bluetooth notification shows **Listening for messages**. You can now switch apps or lock your phone. The same connection handles radio traffic and automatic reconnects. WiFi and demo sessions do not start this service.

Tap a message alert to open the unread chat for the matching radio profile. Each chat gets one card that updates with the latest message and clears when read. XCAN uses your channel levels, muted contacts, mention filters and quiet hours. When the app is open, it uses in-app alerts.

Under **More → Settings → Notifications**, choose **Android notifications** for permissions, sound and lock-screen visibility. **Send a test notification** checks alerts without sending anything over the radio. Turning off message alerts leaves Bluetooth running. Denying Android notification permission hides the alerts and the connection card.

Tap **Disconnect** on the connection notification or in XCAN to stop listening. Removing the task from Recents, stopping the app or restarting the phone ends the session. Open XCAN again to reconnect. Android or a device's battery restrictions can still stop the process.

## What to expect

- **More → Settings → Workspace → Appearance → Animate horizon** lets you play the Canadaverse background when Android animations are disabled. XCAN pauses the horizon on the map and when you leave the app.
- New Android profiles use Enter for line breaks. Tap the send arrow to transmit or change **Enter sends** in Chat settings.
- Select **Remember password on this device** when signing in to save a repeater or room login. XCAN uses Android Keystore to protect the saved login. Select **Forget** on that node’s sign-in screen to remove it.
- USB serial transport is unavailable on Android.
- The radio delivers queued messages to the connected app. Another app may not receive that history when you switch back. Contacts, history and RX logs use app-private storage. Android automatic backup is disabled. Uninstalling the app removes that local data.
- The phone does not request the radio's private key for RX logging during sync. Normal direct messages still arrive through the companion. The RX packet inspector cannot decode private message bodies that require that key.
- Keep RX logging on for local route history. Beacon uses [live.meshcore.ca](https://live.meshcore.ca/) with your selected region. See [XCAN network access and privacy](../../XCAN.md). The IP suggestion is optional.
- To switch back to a computer, disconnect XCAN on Android first.

## Release process

The Android workflow runs the phone UI tests and produces a ZIP-aligned, unsigned APK and a SHA-256 manifest for the commit. Verify both before signing this exact APK offline using the public app's persistent signing key. Verify with `apksigner verify --verbose --print-certs` and `zipalign -c -P 16 4`. Compare the SHA-256 of each payload entry before and after signing. Keep the signing key outside Git and Actions. Publish the signed APK, notices and checksums with the GitHub release for the same commit.

## Build a local APK

Use the .NET 10 SDK with the Android workload, Android SDK platform 36 and build tools 36.0.0, and JDK 21. Set `ANDROID_HOME` and `JAVA_HOME` for your environment. Run from the repository root.

```sh
dotnet workload install android
dotnet build src/MC1.Android/MC1.Android.csproj -c Release -p:XcanAndroidBuild=true -t:SignAndroidPackage
```

The local test package is `src/MC1.Android/bin/Release/net10.0-android/org.canadaverse.meshcore.xcan.preview-Signed.apk`. The SDK's development key signs local builds. Updating an existing install in place requires the same signing key. Keep keys outside the repository. Validate the signature with `apksigner verify --verbose` before installing.

The Android entry point hosts the shared Avalonia workspace. The desktop solution still builds without an Android workload. Run the phone layout checks with synthetic data from the repository root.

```sh
dotnet run --project tests/MC1.Windows.Screens -c Release -- screens Dark android-shell
```

For device testing, use a clean emulator first, then a known phone and companion. Verify the region picker with the keyboard up, Bluetooth permission denial and retry, pairing, sync, disconnect and reconnect. Compare a received Public and hashtag message against Beacon before treating live reception as verified. Test a background and resume cycle separately from a cold start.
