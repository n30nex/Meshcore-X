# Changelog

## 1.8

- **Home and Discover** show activity since your last visit, local mesh health and regional stations, channels and services. Arrange Home cards and pin the tools you use most.
- **Packet replay** follows a message through the reception map and timeline. Scrub, change speed or pause at an arrival. Switching between chats restores your place and the selected packet.
- **Node profiles** bring together contact and relay details, signal history and direct reception filters. Save surveys locally in Heard & Reach or match a timestamped GPX track on desktop.
- **Notifications and setup** add priority alert controls, a quick tour and an optional daily release check. The app opens release notes and leaves installation to you.
- **Chat performance** improves when moving between short and busy conversations. The timeline can appear before station coordinates finish loading. Scrolling back through earlier messages keeps new arrivals unread until you catch up.

## 1.7

- **Repeater watch** on Home shows the latest signal heard by your radio. Pick a repeater and optionally receive an alert when it returns after 30 quiet minutes. A quiet repeater may still be working.
- **Find in chat** highlights matches in the current conversation. Use the search icon, Ctrl+F or ⌘F. On touchscreens swipe right to reply or left for details.
- **Channel messages** can show **No repeat heard** after 12 seconds. A late echo clears the hint. Only you can choose to resend. A missing echo does not prove a message failed.
- **Reception** groups Beacon stations by the recorded route. Pick a route to filter the map and timeline together. Show all clears the filter. Radio details distinguish direct signal from the last hop.
- **Map → Coverage** adds relay traffic and a private Heard & Reach survey. Compare unique packets and repeats over 15 minutes, one hour, six hours or a day.
- **Radio changes** preserve favourites, pinned chats, message history and drafts in your local profile. Restoring a backup previews available room and prefers original channel slots when available.
- **Advanced radio tools** include a confirmed, bounded power step on a manual retry and opt-in device alert sync on compatible Wio L1 firmware.

## 1.6.5-xcan.1

- CartoMini brings public packet trails, route history, saved regional views and an optional animated background to desktop and Android.
- The Windows Live Carto map keeps the route controls above WebView2 so they stay visible in fullscreen. Mac, Linux and Android use an expanded native map with a link to CartoLite for sound.
- Windows can recover once when Bluetooth drops during startup. The T1000-E clock review supports the buzzer build and verifies reconnection after a confirmed restart.

## 1.6.1-xcan.1

- Chats keep the same message in view when you load earlier history, switch channels or return after new traffic arrives.
- The new-message count clears when you catch up. The latest message stays visible as reception counts and bubble heights change.
- The desktop Chats icon responds across its full button. Chat lists and messages now defer hidden menus and radio details to reduce work when opening a channel.
- Manage Repeater and its sign-in screen follow the app theme. The controls fit smaller screens and the selected section stays open when resizing.

## 1.6.0-xcan.1

- Windows, macOS, Linux and Android share navigation icons, badges and alert styling. The recent activity map on Home uses the style selected on Map.

- Street · Liberty now draws reeds on wetlands and a light paving pattern on pedestrian areas. Existing preview users get refreshed map images while keeping their saved vector tiles.
- Pinch and pan the interactive map with two fingers. A second touch no longer opens a marker by accident.
- Choose **Dark** or **Street · Liberty** from the top left of the map. Both styles use the same offline vector data.
- Home shows hourly packet counts, when the last packet arrived and a shortcut to the RX log.
- In-app alerts fade in and out. Devices with reduced motion enabled skip the fades.
- Use **Up** and **Down** to recall your own chat messages or recent CLI commands. Going back to the newest entry restores your draft. Recalling text never sends it.
- Home puts unread conversations first, with shortcuts to recent chats, individual routes and repeater history.
- Compact chat rows and reception counts now work on Windows, macOS, Linux and Android.
- Select a local or Beacon arrival in the packet timeline to expand its route and highlight it on the map. This replaces the two-route comparison and its diagram export.
- The map’s Paths tool follows one route at a time.

## 1.4.0-xcan.1

- Select a message in Public or a standard hashtag channel to see local repeats, Beacon stations, a route map and the arrival timeline alongside chat. Compare two receptions and preview an anonymous diagram with a channel-neutral caption.
- Explore a day of activity on Home, combine map layers and inspect up to seven days of local contact signal history.
- Find recent messages, contacts and settings with Ctrl+K. Group conversations, resize panels and choose notification rules and quiet hours.
- Reconnect to a saved Windows Bluetooth radio, check its clock at connection and review a clock repair on supported T1000-E firmware. View earlier radio history without switching devices.

## 1.3.1-xcan.1

- Extend Beacon matching and path comparisons to standard hashtag channels such as #ykf.

## 1.3.0-xcan.1

- Compare Public message arrivals, inspect uncertain relays, check terrain and preview a redacted Discord diagram.
- Explore regional repeaters and their adverts, map recent RX activity and compare signal measurements between antenna test periods.
- Speed up conversation refresh, Public packet matching, route playback and radio processing. Add indexes to existing XCAN profiles on first launch.
- Preserve four-byte room traces and keep loops on one path separate from verified shared links.

## 1.2.0

Brings the Windows app up to date with MeshCore One 1.7.1 (from 1.6.2).

**New**
- Blocks & filters (Settings ▸ Blocks & filters): word or phrase rules that hide incoming messages, looking at the message, the sender's name or both, matching anywhere or only the whole text. Choose the kinds of chat (public and hashtag channels on by default; private channels, direct messages and rooms optional) and all or some chats of each. Hidden messages aren't saved, notified or counted as unread; reactions from a hidden sender are hidden too. The latest 100 are listed under *Recently blocked* on this PC (not in backups).
- Direct messages try the known path 4 times, then clear it and try 4 times by flood. *Attempts on Path*, *Flood Attempts* and *Fall Back to Flood* in Settings ▸ Chats ▸ Delivery (advanced); room posts use the same budget. The settings are in backups under the iPhone app's names.
- Path fallback switch: sign-in, remote commands and contact telemetry clear a path that gets no reply and try once by flood (sign-in now does this too), or keep the path when it's off.
- Node telemetry of the connected radio on the Radio page, with the time of the last successful reading.
- Sensor management: list a sensor's settings, change one with read-back verification, and send a reboot request (Sensor tab, admin sign-in).
- MECP (Mesh Emergency Communication Protocol) messages read as phrases in the app's language in chats, the chat list and notifications, with the original text under them. MECP language packs (CC BY 4.0) included. The demo radio has an `#emergency` channel.
- Telemetry temperature, pressure and altitude follow the *Metric units* setting.

**Fixed**
- ZephCore's virtual V-contact is left out of exported configuration files and never written back on import.

Database schema v3 (adds the *Recently blocked* table); existing data is kept.

## 1.1.0

Brings the Windows app up to date with MeshCore One 1.6.2 (from 1.5.1).

**New**
- Pinned chats: pin direct chats, channels and rooms into a *Pinned* section, separate from the radio's favourites (former favourites are pinned once on first start).
- Mark a chat as read or unread from its right-click menu.
- Map filters by last-heard time and hop count, with presets, custom ranges and removable chips.
- Offline maps: download exactly the framed area with a choice of detail and a per-layer size estimate; downloads can be paused and resumed (no offline download for the topographic layer).
- Place names on the Dark map in the app's language.
- Contacts sorted by last advert (also by name, distance or hops); right-click menu on contacts.
- Firmware 1.18: the radio's own command line in the CLI tool, radio WiFi settings, power off, time zone sync, switching the same radio between Bluetooth and WiFi, Remote CLI permissions, and remote commands for other companion radios.
- Radio presets: British Columbia (Canada) and PhillyMesh at 919.5 MHz; corrected Australia and Czech presets; *Your area* (country and state/province) picks the recommended preset, like the iPhone app.
- Restoring a backup (also an iPhone backup) brings back the radio's preset and frequency, and can now be done while the radio is connected — its settings are written straight away. Backups include pins and *Your area*, and never pass on remote-command permissions.
- *Syncing messages…* status while the radio's waiting messages are fetched.
- CoreScope tab: paste the link to your state's or region's CoreScope (MeshCore network analyzer) in Settings ▸ General, and it gets its own tab in the sidebar, shown in the app's built-in browser.

**Fixed**
- Line of sight results (sampling, signed clearance, missing terrain data) and status charts that showed impossible readings.
- Favourites are confirmed by the radio before they're saved; paths found with *Discover path* are stored on the radio and survive contact syncs.
- Unsent text is kept when switching chats or after a disconnect; a direct message cut off by a disconnect is sent when the radio is back; a quick reply from a notification can't go out through a different radio.
- Channel regions are applied to every send, retry and reaction.
- Link previews no longer hold up messages; preview images are fetched over https with checked redirects and size limits.
- Contact updates use the 144-byte frame; channel names are limited to 31 bytes; several protocol decoding fixes from MeshCore One.
- Trace path batches stop when cancelled; remote admin requests keep running when the window is closed.

## 1.0.0

- Initial Windows desktop distribution for x64 and ARM64, built from the standalone C# source.
- Optional Windows lock screen widget included in both download ZIPs.
- Source-code and upstream-credit links in About.
- Removed Apple-specific file-picker metadata, font fallback and iCloud backup prompts.
- Replaced personal node names and location examples in demo/test fixtures with fictional examples.
- Added source archive, installation guide, dependency notices and SHA256 checksums.

Build date: 2026-10-01. See docs/VALIDATION.md for validation scope and remaining manual checks.
