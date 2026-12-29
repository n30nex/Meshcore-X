# MeshCore-XCAN 1.10 Preview 3

This test build has its own local profile. It can coexist with 1.9.1. Unpacking a preview does not import an earlier database. The download contains no real contacts, messages, logs, saved passwords or radio settings. Leave the other app disconnected when testing a real radio.

## Changes in Preview 3

- Moving between caught-up chats reuses the visible message rows. Try switching from a short channel to a busy Public chat and back. Scroll up, switch again and check that your reading position returns.
- Reception keeps radio paths compact until you open them. Messages with the same reception state can share a badge.
- Small desktop maps keep fewer decoded tiles. Street maps use less temporary memory while drawing vector tiles.
- Preview 3 uses separate desktop and Android identities. On Android look for **XCAN 1.10 P3**. Keep the previous preview installed if you need to compare behaviour.

## Changes in Preview 2

- Public and standard hashtag channels start looking for matches on the first chat frame. The panel can show verified reports while later pages and observer positions are still loading. A receiver count can grow as the remaining pages arrive.
- Recent packet details can be reused for up to 30 seconds when the regional feed, verified channel and public report still match. Tap **Refresh Beacon** to request fresh data. Switching chats stops unused requests.
- Beacon reads responses as a stream and shares simultaneous requests. Map caches now track decoded pixel size, shrink when no map is visible and release unused bitmaps. Detached maps stop listening to marker and route changes.

## Eight things to try

1. Open **Home** for Network Pulse. Compare the last 15 minutes with the previous 15 and see active stations, new discoveries and traffic changes. A quiet baseline needs enough history.
2. Open **Reception** from a message and choose a receiver or path. The map follows the route. Gold rings identify repeaters shared by several resolved paths. Missing hops stay blank.
3. In **Chats**, tap a sender or type @ to choose a mention. Try swipe to reply, or open Reception for quick replies and reactions. Confirming a reaction uses radio airtime.
4. Open **Coverage** from Home. The map uses the last known relay positions from your RX log. Choose **Field survey** for measurements recorded at your own positions.
5. Open **Health** for favourite repeater activity, signal and saved battery or uptime observations. Empty fields mean no samples were available.
6. In **Tools → Network explorer**, choose a station or a marker to inspect its neighbours, routes and reach. Adjust the time period to compare activity.
7. Go to **Settings → Notifications** for smart alerts. Choose which events to receive and how frequently. Review the mute and quiet hour settings before testing.
8. Open **Routes** and choose a common link to see paths that used it. Where the same packet was observed along different paths, inspect the alternatives. These are observations from this radio. They cannot prove end-to-end connectivity or a network outage.

## Reliability and everyday use

- Chat history loads older messages in a batch to preserve reading position. The reception sheet on Android can be dragged down to return to chat.
- Collapse desktop navigation, choose Home cards, and use station shortcuts. The network map and list stack on a narrow screen.
- CartoMini adapts its animation rate to the visible surface. Windows rechecks the radio after wake. Android spaces out background retries and offers **Retry now**.
- In **Settings → Diagnostics**, check the local database or save a support summary. It excludes messages, packet contents, location, paths on disk, device names and keys.
- The RX entry limit still applies. The optional age limit starts at 0 (off). Applying 7, 30 or 90 days permanently removes older RX packets during maintenance on each connected radio. This can shorten coverage history. It leaves contacts and chats intact.

## Installation

- **Windows x64** — Extract the ZIP into a new folder and run MeshCore-XCAN-1.10-Preview-3-x64.exe. The community build is unsigned.
- **Linux** — Choose the x64 or ARM64 Debian package, or extract the matching portable archive and run ./MeshCore-XCAN-110Preview3. Keep the files together.
- **Mac** — Choose the native Intel or Apple silicon ZIP for macOS 14 or newer. Extract and keep the app bundle intact. This preview is ad hoc signed and has no Apple notarization.
- **Android** — Use the signed preview APK on Android 8 or later. Grant Nearby devices and notifications when prompted. The application ID is org.canadaverse.meshcore.xcan.preview110p3. The unsigned build artifact is for signing only.

Desktop profiles use the name MeshCore-XCAN-110Preview3. Do not share the profile folder. Bluetooth pairing belongs to the operating system and radio settings belong to the radio. Changes to either can affect other applications.

Based on [MeshCore-X by Yandi9](https://github.com/Yandi9/Meshcore-X). See LICENSE and THIRD-PARTY-NOTICES.md for licensing.
