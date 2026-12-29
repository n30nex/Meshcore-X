# MeshCore-XCAN 1.11 Preview 4

This is a test build for Windows, macOS, Linux and Android. [XCAN 1.10](https://github.com/n30nex/Meshcore-X/releases/tag/1.10) remains the stable release.

## What to test in Preview 4

- **Windows Bluetooth**. Connect to your saved companion and wait for sync. Select **Disconnect**, leave XCAN open, then reconnect to the same radio. Repeat once and check the last sync time after each connection. Preview 4 gives Windows time to establish a new link on each reconnect, just as it does after an app restart. Automatic retries remain available.
- **Public messages**. For messages received during sync without a local recording, XCAN checks for one exact match in the recent regional Beacon index. Matching happens on your device. Only a published packet ID can be used to fetch routes. The panel shows **No local recording** alongside verified Beacon receptions. Some messages will have no match.
- **Chat switching**. Open a recorded packet, play its routes and go back. Switch channels with the panel open. XCAN reuses the visible rows at the end of the chat and defers loading the map. Scrolled conversations keep their reading position.

## Also in this preview

- Connect now selects the current profile’s saved Bluetooth radio when the address matches. Click **Connect** to begin. A scan keeps a radio you chose manually.
- Switch icon style and spacing directly on the Appearance page. The controls stay in place while you scroll.
- The desktop horizon reuses frames and rests after 12 seconds without input. Click, scroll or use the keyboard to resume it.
- Low power keeps the mini map visible without streaming unused animations. Selecting a route history layer or opening the live map still loads data. Radio messages and alerts continue.
- Screen readers get shorter lists of controls with named actions for settings, chat and reception.

## Get started

- **Windows x64** · Unzip to a new folder and run `MeshCore-XCAN-1.11-Preview-4-x64.exe`.
- **Mac** · Choose the ZIP for your Intel or Apple silicon Mac. Extract the app and keep it separate from the stable app.
- **Linux** · Choose the x64 or ARM64 portable archive or Debian package. The preview has its own launcher.
- **Android** · Install the signed preview APK. Look for **XCAN 1.11 P4**. Android keeps the two apps' storage separate.

Desktop builds use the profile `MeshCore-XCAN-111Preview4`. Android uses `org.canadaverse.meshcore.xcan.preview111p4`. Packages contain no contacts, chats or radio records. An existing installation stays separate. When testing with a real companion, disconnect it in the other app first. Radio changes affect that device regardless of which app you use.

## Try the new look

1. Watch a packet trace the maple leaf at launch. Startup runs alongside loading. Sound is optional.
2. Open **Settings → Appearance**. Try Canadaverse Aurora, Classic or one of the 18 [Beacon palettes](https://live.meshcore.ca/themes.json). The colour values are bundled for offline use.
3. Adjust the accent, outgoing messages, glass and background brightness. Try the outline and two-tone icons, spacing and day/night schedule. Android also offers an OLED black option.
4. Check Home with recent radio traffic. Open a conversation and the reception map. CartoMini keeps its packet colours when the theme changes.
5. Try reduced motion and low power mode. Check unread indicators and connection changes with animation disabled.

For a bug report, include your platform, theme and the steps that reproduced the problem. Remove private messages, locations, radio details and credentials from screenshots and logs.

See [XCAN setup and privacy](XCAN.md) and [the original MeshCore-X project](https://github.com/Yandi9/Meshcore-X).
