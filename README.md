# MeshCore-XCAN

A Canadian community edition of MeshCore-X. Choose your local IATA region, browse repeaters and see where a message travelled using your radio and [MeshCore Canada Beacon](https://live.meshcore.ca/). The region picker supports English and French. IP suggestions are optional.

[**See 1.12.1 in action**](https://canadaverse.org/meshcore-xcan/) · [Release notes and checksums](https://github.com/n30nex/Meshcore-X/releases/tag/1.12.1) · [Setup and privacy](XCAN.md)

| Platform | Download | Setup |
| --- | --- | --- |
| Windows x64 | [1.12.1 ZIP](https://github.com/n30nex/Meshcore-X/releases/download/1.12.1/MeshCore-XCAN-1.12.1-x64.zip) | [Install or upgrade](XCAN.md#upgrade-from-an-earlier-xcan-version) |
| Linux x64 and ARM64 | [1.12.1 Debian and portable builds](https://github.com/n30nex/Meshcore-X/releases/tag/1.12.1) | [Linux instructions](packaging/unix/README.md#linux) |
| Android 8+ | [1.12.1 APK](https://github.com/n30nex/Meshcore-X/releases/download/1.12.1/MeshCore-XCAN-1.12.1-Android.apk) | [Installation and background listening](src/MC1.Android/README.md) |
| macOS 14+ | [Intel 1.12.1](https://github.com/n30nex/Meshcore-X/releases/download/1.12.1/MeshCore-XCAN-1.12.1-osx-x64.zip) · [Apple silicon 1.12.1](https://github.com/n30nex/Meshcore-X/releases/download/1.12.1/MeshCore-XCAN-1.12.1-osx-arm64.zip) | [Mac instructions](packaging/unix/README.md#mac) |
| Android via F-Droid | [Canadaverse repository](https://canadaverse.org/fdroid/repo/) | [Choose your Android edition](src/MC1.Android/README.md#choose-your-edition) |

## What's new in 1.12.1

- **Recover a picture.** On #sstv, see a thumbnail when available and how many packets you still need. Tap **Request missing** when the channel goes quiet. Senders can enable **Auto-repair for 20 minutes** for that picture. Both stations need compatible versions.
- **Send privately.** Open **Tools → SSTV → One-to-one** and choose Short (S4) or Binary (S5). Verify your partner’s code before sharing. The invitation is public. The picture is encrypted. Both stations show progress, retry lost replies and check the completed picture.
- **Reconnect with less guesswork.** Bluetooth setup retries temporary failures and explains permission or pairing problems. TCP can recover from an interrupted frame. Android can connect to a Wi-Fi companion without Bluetooth.

[Picture setup, recovery and connection help](XCAN-1.12.1.md)

## What's new in 1.12

- **Share pictures over the mesh.** Choose **Tools → SSTV** to receive public #sstv pictures, crop and caption a photo or offer a one-to-one picture. Public sends use your region by default. Nearby is an explicit zero-hop option.
- **Connect over Wi-Fi.** Enter a TCP companion’s host and port on a trusted network. Bluetooth and USB remain available on supported devices.
- **Catch up faster.** Start with mentions and direct messages, jump to the next unread chat and return to a selected packet without losing your place.
- **See what your radio heard.** Home separates the local link from Beacon activity. Reception shows when a report was checked and a hop diagram for routes without coordinates.
- **Choose quieter alerts.** Pause for an hour, hide message text or limit chat notifications to mentions and direct messages. In-app sounds are optional.
- **Keep local data under control.** Review what a backup includes before export. Restore handles older saved quick replies, and forgetting a radio clears its saved preferences.

[Picture sharing, privacy and TCP setup](XCAN-1.12.md) · [How to update](XCAN.md#updating-xcan)

## What's new in 1.11.3

- Keep your place in **Chats** as messages arrive or you switch channels. The unread divider stays with the original message. Tap the count or scroll down to catch up. On Android, the down arrow takes the place of the channel icon while you read older messages.
- Choose how to send repeater commands in **Settings → General → Repeater commands**. **Confirm command sends** is on by default. **No confirmation** sends immediately on every repeater, including restarts and resets.
- Save favourite read commands per radio and repeater. Pick one to fill the console, then press Enter to send. Use ↑ and ↓ to recall commands or Escape to clear a draft.
- In **Manage Repeater**, stop a settings read, retry a missing value or verify a change. Unavailable values show **Unknown**. History loads when you open its tab.
- After sync, **Beacon only** identifies an unambiguous Beacon match in Public or a standard hashtag channel when there’s no local reception to show. Direct messages and custom-key channels stay private. CartoMini now tells you how recently it saw a packet.

Find **Updates** in **Settings → About**. On Windows, **Update and restart** downloads the latest release from GitHub, checks it, saves a backup and reopens XCAN. On macOS and Linux, open the verified download and install it. Android users can save the APK and confirm installation on the phone.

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
