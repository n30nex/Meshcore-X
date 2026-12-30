# MeshCore-XCAN

A Canadian community edition of MeshCore-X. Choose your local IATA region, browse repeaters and see where a message travelled using your radio and [MeshCore Canada Beacon](https://live.meshcore.ca/). The region picker supports English and French. IP suggestions are optional.

[**See 1.11.2 in action**](https://canadaverse.org/meshcore-xcan/) · [Release notes and checksums](https://github.com/n30nex/Meshcore-X/releases/tag/1.11.2) · [Setup and privacy](XCAN.md)

| Platform | Download | Setup |
| --- | --- | --- |
| Windows x64 | [1.11.2 ZIP](https://github.com/n30nex/Meshcore-X/releases/download/1.11.2/MeshCore-XCAN-1.11.2-x64.zip) | [Install or upgrade](XCAN.md#upgrade-from-an-earlier-xcan-version) |
| Linux x64 and ARM64 | [1.11.2 Debian and portable builds](https://github.com/n30nex/Meshcore-X/releases/tag/1.11.2) | [Linux instructions](packaging/unix/README.md#linux) |
| Android 8+ | [1.11.2 APK](https://github.com/n30nex/Meshcore-X/releases/download/1.11.2/MeshCore-XCAN-1.11.2-Android.apk) | [Installation and background listening](src/MC1.Android/README.md) |
| macOS 14+ | [Intel 1.11.2](https://github.com/n30nex/Meshcore-X/releases/download/1.11.2/MeshCore-XCAN-1.11.2-osx-x64.zip) · [Apple silicon 1.11.2](https://github.com/n30nex/Meshcore-X/releases/download/1.11.2/MeshCore-XCAN-1.11.2-osx-arm64.zip) | [Mac instructions](packaging/unix/README.md#mac) |

## What's new in 1.11.2

- Search long histories with less work per message. Punctuation such as % and _ stays literal.
- Leave the full map and CartoMini releases route history when it is no longer needed. Packet replay reuses the trail already drawn.
- Read with fewer decorative redraws on Android. Both phone builds omit desktop libraries.
- Use the versioned Windows and Mac ZIPs for manual downloads. The updater still finds its original filenames.

Find **Updates** in **Settings → About**. On Windows, **Update and restart** downloads the latest release from GitHub, checks it, saves a backup and reopens XCAN. Linux users can open the verified download. Android users can save the APK and confirm installation on the phone.

For Apple silicon, look for a native **osx-arm64** ZIP on the release page. If it is absent, [1.11](https://github.com/n30nex/Meshcore-X/releases/download/1.11/MeshCore-XCAN-osx-arm64.zip) remains available.

Use the in-app updater from 1.11.1. From 1.11 or earlier, install the matching public package manually once. [How updates work](XCAN.md#updating-xcan)

## What's new in 1.11

A packet traces the maple leaf as XCAN opens. Under **Settings → Appearance**, choose Canadaverse Aurora, Classic or one of 18 Beacon palettes. Pick an icon style, adjust chat spacing and set different looks for day and night.

Return from packet replay and switch chats without losing your place. For some Public messages received during sync, XCAN can show Beacon routes even when the radio has no local recording. On Windows, reconnecting to a saved radio now gives the Bluetooth link time to settle before service discovery.

[Explore appearance controls and upgrade tips](XCAN.md#whats-new-in-111)

## Earlier releases

**[1.10](XCAN.md#whats-new-in-110)** introduced Network Pulse, Network explorer, smart alerts and chat shortcuts.

**[1.9.1](XCAN.md#whats-new-in-191)** introduced grouped reception paths, branching CartoMini trails, simpler map controls and Start with Windows.

**[1.9](XCAN.md#whats-new-in-19)** added saved messages, mentions, Mesh insights, CartoMini history, Repeater Studio, Field mode, share cards and encrypted radio profile transfers.

**1.8.1 changes** · [Remember repeater logins, send shorter replies and follow your sent messages](XCAN.md#changes-in-181).

**New in 1.8** · Replay a packet from Chats, check signal history in a node profile and save a coverage survey. Customize Home, see what happened while you were away and explore your region in Discover. [See screenshots and installation steps](https://canadaverse.org/meshcore-xcan/).

**Also available** · Find a message in the current chat, group Beacon receivers by route and watch a repeater from Home. Try [Heard & Reach](XCAN.md#measure-a-link) to map signals in both directions. Thanks to [DigitainoMesh](https://github.com/digitaino/DigitainoMesh) for the inspiration.

**CartoMini** · Follow live packet trails on Home and Chats, save the view for each region and turn on route history. Open Live Carto from Map to explore a larger view. [See the maps and platform downloads](https://canadaverse.org/meshcore-xcan/).

In **Public** or a standard hashtag channel like **#ykf**, select a message or its count. The handheld radio counts local paths and the antenna counts Beacon stations. Select an arrival in the timeline to see each hop on that route. Keep RX logging on for local receptions.

**Chats in 1.6.1** — Switch channels without losing your place as messages arrive. Scroll to the bottom or select **Jump to latest** to clear the count and follow new traffic. **Manage Repeater** now follows your theme and adapts to narrow screens.

Press **Ctrl+K** to jump to messages, stations and settings. Open the radio status panel for battery, clock, reconnect and Beacon controls. [Explore the changes in 1.8](XCAN.md#whats-new-in-18).

![First-launch region picker](docs/images/xcan-region.png)

**Map tools** — Pick a recent route to follow its hops. Inspect unknown relays, replay the path and check terrain between adjacent nodes. The RX heatmap, antenna test periods and regional repeaters remain available on desktop.

MeshCore-XCAN uses its own profile. Downloads include matching source, checksums and licences. They contain no personal profiles. See [XCAN.md](XCAN.md) for upgrades, map controls and network access.

## Credits

This independent GPL-3.0 fork builds on [MeshCore-X by YndreW](https://github.com/Yandi9/Meshcore-X) and [MeshCore One by Avi0n and contributors](https://github.com/Avi0n/MeshCoreOne). The [original project documentation](UPSTREAM.md) describes upstream features and downloads. Use the XCAN release above for this edition.
