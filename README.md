# MeshCore-XCAN

> **1.9 Preview 1** · [Preview guide and testing notes](XCAN-1.9-PREVIEW.md). Builds from this branch have a separate app profile. The release links below still point to the stable version.

[![MeshCore-XCAN 1.8.1 showing #ykf chat on desktop and Android, with a reception map and timeline on desktop](docs/images/xcan-1.8.1.png)](https://canadaverse.org/meshcore-xcan/)

A Canadian community edition of MeshCore-X for Windows, macOS, Linux and Android. Choose a local IATA region, browse repeaters without a radio and compare receptions in Public and standard hashtag channels with [MeshCore Canada Beacon](https://live.meshcore.ca/). The region picker supports English and French. IP suggestions are optional.

[Download Windows x64](https://github.com/n30nex/Meshcore-X/releases/latest/download/MeshCore-XCAN-x64.zip) · [Release and SHA-256](https://github.com/n30nex/Meshcore-X/releases/latest) · [Getting started and privacy](XCAN.md) · [Canadaverse](https://canadaverse.org/meshcore-xcan/)

[Mac and Linux downloads](https://github.com/n30nex/Meshcore-X/releases/latest) · [Install on Apple silicon, Intel Mac, x64 or ARM64 Linux](packaging/unix/README.md)

[Android download](https://github.com/n30nex/Meshcore-X/releases/latest) · [Setup and background listening](src/MC1.Android/README.md) · Android 8 or later, ARM64 and x86-64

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
