# MeshCore-XCAN 1.12.1

**Windows x64 · Apple silicon and Intel Mac · Linux x64 and ARM64 · Android** · [Downloads and checksums](https://github.com/n30nex/Meshcore-X/releases/tag/1.12.1)

MeshCore-XCAN is a Canadian community edition of [MeshCore-X](https://github.com/Yandi9/Meshcore-X). Browse local repeaters with [MeshCore Canada Beacon](https://live.meshcore.ca/), then connect a companion radio to compare your receptions with public observations. The app is an independent fork by [Canadaverse](https://canadaverse.org/).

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

[Picture sharing, privacy and TCP setup](XCAN-1.12.md)

## What's new in 1.11.3

- Keep your place in **Chats** as messages arrive or you switch channels. The unread divider stays with the original message. Tap the count or scroll down to catch up. On Android, the down arrow takes the place of the channel icon while you read older messages.
- Choose how to send repeater commands in **Settings → General → Repeater commands**. **Confirm command sends** is on by default. **No confirmation** sends immediately on every repeater, including restarts and resets.
- Save favourite read commands per radio and repeater. Pick one to fill the console, then press Enter to send. Use ↑ and ↓ to recall commands or Escape to clear a draft.
- In **Manage Repeater**, stop a settings read, retry a missing value or verify a change. Unavailable values show **Unknown**. History loads when you open its tab.
- After sync, **Beacon only** identifies an unambiguous Beacon match in Public or a standard hashtag channel when there’s no local reception to show. Direct messages and custom-key channels stay private. CartoMini now tells you how recently it saw a packet.

Both repeater consoles share favourites. Selecting a favourite only fills the input. If you cancel an ordinary command, the text stays editable. XCAN clears passwords. The confirmation setting leaves background reads and local radio prompts unchanged.

## Updating XCAN

Already using 1.11.1 or later? Use the in-app updater. On a Mac, follow the [Mac installation instructions](packaging/unix/README.md#mac).

**Upgrading Windows, Linux or Android from public 1.11 or earlier?** Install 1.12.1 manually once. The new updater handles future downloads.

Open **Settings → About → Updates**. On Windows, choose **Update and restart** once. XCAN checks the latest [public release](https://github.com/n30nex/Meshcore-X/releases/latest), downloads and verifies a newer version, disconnects the radio and restarts. If you already have the current version, XCAN stays open. You can cancel a download.

- **Check automatically** checks daily on launch and while the desktop app stays open. **Download automatically** is off by default. Turning it on can download a full package immediately, including on a metered connection. Background checks and downloads never restart XCAN.
- XCAN checks size and SHA-256 against GitHub’s release metadata and matching checksum file. Both come from the same repository. These checks detect corrupt or mismatched downloads. They do not provide an independent publisher signature.
- **Windows** — Run the app under its original name in a writable local folder. The updater keeps the previous executable alongside the new one as `MeshCore-XCAN-previous-*.exe`. Close XCAN before restoring a backup. The separate preview retains its own profile across updates. For a renamed or elevated app, choose **Show download** and extract the ZIP into a new folder.
- **Linux** — Choose **Show download**, quit XCAN and install the verified package using the [platform instructions](packaging/unix/README.md). XCAN selects a Debian package for an installation under `/opt/meshcore-xcan` and a portable archive for other Linux installs.
- **Android** — Choose **Save APK**, then open the saved file to confirm installation in Android. A public APK updates only the matching public app.

## What's new in 1.11.2

Search uses less memory when filtering older messages. Chat refreshes reuse rows already on screen. Packet replay reuses the part of a route that has not changed. After closing the last view that needs route history, CartoMini drops those routes while keeping stations for any open mini map. Android also slows the decorative background while reading and pauses background redraws briefly during input.

## What's new in 1.11

- **Startup** traces a packet around the maple leaf while XCAN loads. Animation and sound have separate controls. If you turned off the animation in an earlier version, check your saved preference.
- **Appearance** includes Canadaverse Aurora, Classic and 18 palettes from [MeshCore Canada Beacon](https://live.meshcore.ca/themes.json). Colours are bundled for offline use. Adjust accents, outgoing bubbles, glass and brightness. Set a day and night schedule or choose OLED black on Android.
- **Icons and readability** include outline and two-tone styles, spacing controls and clearer screen reader labels for chat and reception.
- **Lower background activity** lets the desktop horizon rest after 12 seconds without input. Low power keeps the mini map visible while reducing animation work. Radio messages and alerts continue.
- **Chats and replay** reuse visible messages and defer map loading when switching channels. Returning to a conversation restores the selected packet and reading position.
- **Beacon reception** can fill a gap for Public messages received during sync. XCAN looks for a unique match on your device in the recent regional Beacon index. It uses a published packet ID to fetch routes. The panel identifies missing local recordings. Some messages have no match.
- **Windows Bluetooth** now starts a fresh session when reconnecting to a saved radio. On the connection screen, check the selected radio and choose **Connect**. Wait for the latest sync time to update before using the radio.

A public update keeps the existing public profile. Test builds use separate profiles. Disconnect the radio in a preview before opening the public version.

## What's new in 1.10

1. **Network Pulse** on Home compares the last 15 minutes with the previous 15. See active stations, new discoveries and changes in traffic as your history fills in.
2. **Reception** follows the path or receiver you select. Gold rings show repeaters shared by several known routes. Hops without coordinates stay off the map.
3. **Chat shortcuts** let you tap a sender or type @ to mention someone. Swipe to reply on touchscreens. Choose a quick reply or reaction in Reception. Confirming a reaction sends a radio message.
4. **Coverage** plots the last known locations of relays in your RX log. Choose Field survey for measurements taken at your own positions.
5. **Health** groups activity, signal and available battery or uptime reports for favourite repeaters.
6. **Network explorer** in Tools shows a station's observed neighbours, routes and reach over your selected time period.
7. **Smart alerts** in Settings → Notifications let you choose events and limit how often they repeat. Review quiet hours and muted conversations there.
8. **Routes** shows the paths that used a common link and alternatives observed for the same packet. Missing observations alone cannot establish a network outage.

Chats reuse visible rows when you switch channels. Beacon counts can grow as reports arrive. Select **Refresh Beacon** for an up-to-date check. Small maps use less memory and CartoMini adjusts its animation rate. Windows checks the connection after wake. Android spaces out retries and offers **Retry now**.

Under **Settings → Diagnostics**, check the local database or save a support summary. The optional RX age limit is off by default. Enabling 7, 30 or 90 days permanently removes older RX entries during maintenance, shortening coverage history. The existing entry limit still applies. Chats and contacts are separate.

## What's new in 1.9.1

- **Reception** groups local and Beacon reports by path. Select a route to see its arrivals, then select an arrival to see the hops. Replay stays available from the panel.
- **Chats** keeps the receiver count steady as reports arrive and restores your place when you return from a route. CartoMini trails stay inside the map.
- **CartoMini** colours packets by type and groups related trails to show where recorded paths branch. The animation illustrates the available reports. It cannot show every transmission.
- **Map** opens with four choices. **Nodes** shows stations, **Radio** shows recent activity, **Coverage** opens signal and survey tools, and **Paths** follows a route. Open Filters or Tools when you need more options.
- **Manage Repeater** puts status, telemetry, neighbours and owner information on the first screen. Clock and advert controls depend on access. The access list requires administrator rights.
- **Windows** adds an optional **Start with Windows** setting. To reconnect after a restart, choose **Connect → Recent connections** and select your paired radio. XCAN now checks the radio's live data channels before syncing.
- **Radio clock** checks run on connection and on **Re-sync**. Re-sync leaves the radio running. Review any suggested repair separately.

## What's new in 1.9

1. **Home** shows unread conversations, mentions, quick replies, local activity, regional changes and radio status. The battery estimate needs at least 30 minutes of readings and a drop of three percentage points. Charging or switching radios resets the estimate.
2. **Chats** adds saved messages, mentions, thread navigation, quick replies and emoji. A local thread can infer replies from mentions when the radio protocol has no reply ID. Check the sender and context. Bookmarks and reply associations stay on this device unless exported.
3. **Mesh insights** explains local signal rankings, relay activity, the busiest hour and changes between two 24-hour periods. A relayed signal measures the final hop. Recording gaps and movement can change the results.
4. **CartoMini** can follow the regional feed or your radio. Try named views, trails, terrain and satellite backgrounds, day/night shading, filters and a replay scrubber. Regional history depends on feed availability. Channel filters and seven-day playback use local RX data. Save offline map areas before leaving coverage. Live feeds and uncached maps need internet access.
5. **Repeater Studio** brings managed repeaters, notes, configuration snapshots and maintenance tools together. Review proposed changes before applying them. Remote commands still need the appropriate access on the repeater.
6. **Field mode** lives in Coverage. Choose a fixed position or device GPS, record readings and optionally enable signal tones. Android can keep the GPS survey active with a visible notification when permission is granted. Stop recording when finished. Save a survey to compare it later. Export temporary note pins before switching radios or closing the app. CSV and GPX contain real positions.
7. **Share cards** save a PNG from a reception, station or coverage survey. Names, message content and locations start hidden. Review the preview, region and time before sharing.
8. **Radio profiles** support distinct labels, connection choices and an encrypted transfer file in Settings. Disconnect first. Choose a unique passphrase of at least 12 characters. The file includes private messages, channel keys, contacts, sender blocks, saved replies, bookmarks, RX history and selected appearance preferences for one radio. Keep the file private. Only open your own trusted exports. The limit is 64 MiB. Importing over an existing profile replaces its local history. Export that profile first. Pairings, login credentials, device identity keys, maps, surveys and maintenance records stay on the original device. Import does not write to a companion.

**Chats and radio connections.** Chats prepares the saved conversation while you’re on Home without marking it read. Opening an older Public or standard hashtag message can retrieve a short interval from the regional Beacon archive. A match needs local packet evidence. Missing captures or unknown relay positions can leave gaps.

Windows checks the active Bluetooth notification subscription if the device briefly reports a disconnect. A confirmed loss of a ready session starts a retry after one second when automatic reconnection is enabled. Interrupted commands are never automatically resent. On supported T1000-E firmware, **Radio → Review clock fix** can offer a restart for a small clock lead. Review the proposed action first. XCAN checks identity and contacts after a confirmed restart.

## Changes in 1.8.1

- **Remember a login.** Choose **Remember password on this device** when signing in to a repeater or room. After a successful login, XCAN fills the masked password the next time you open that node. Use **Forget** to remove it. If the device has no available secure storage, the dialog offers to remember it until you quit.
- **Keep more room for your reply.** The composer shows the message you’re replying to. Only the mention and your own text go out over the radio. The counter includes the mention and measures the actual UTF-8 bytes. Older quoted messages still display normally.
- **Follow the conversation.** Sending by keyboard or button scrolls to the newest message. Incoming messages still let you read earlier history at your own pace.
- **Check the destination.** If another app replaces a radio channel, XCAN clears the previous channel’s draft and local settings from that slot. A queued send or Windows notification reply for the old channel is rejected. Open the current conversation to reply.

## What's new in 1.8

- **Home and Discover** show activity since your last visit, local mesh health and regional stations, channels and services. Arrange Home cards and pin the tools you use most.
- **Packet replay** follows a message through the reception map and timeline. Scrub, change speed or pause at an arrival. Switching between chats restores your place and the selected packet.
- **Node profiles** bring together contact and relay details, signal history and direct reception filters. Save surveys locally in Heard & Reach or match a timestamped GPX track on desktop.
- **Notifications and setup** add priority alert controls, a quick tour and an optional daily release check. The app opens release notes and leaves installation to you.
- **Chat performance** improves when moving between short and busy conversations. The timeline can appear before station coordinates finish loading. Scrolling back through earlier messages keeps new arrivals unread until you catch up.

## Find the new controls

- On Home, use the sliders next to Connect to move, hide or restore cards. **While you were away** appears when there is activity to catch up on. It summarizes unread chats, newly discovered nodes and returning repeaters since you left.
- **Mesh health** compares local traffic with the prior hour and shows your reception quality. Beacon counts reflect available reports. Select **Discover** to browse regional channels, repeaters and services. Channel activity requires matching public or hashtag captures. A suggested channel does not prove it is active.
- Select a message in Public or a hashtag channel, then **Reception → Replay**. Play, pause, scrub, change speed and switch to full screen. Arrival times are recorded. Travel between hops is animated using estimated timing. Missing locations stay unplaced. Use Back or Escape to return to the thread.
- Select a message time to expand or collapse just that message’s signal details. Click a map marker, contact or resolved packet hop for a **node profile**. Explore the **Signal history** chart with touch, mouse or arrow keys. Switch between SNR and RSSI, adjust the time range or filter for direct reception. A relayed signal measures the last hop.
- **Map → Coverage → Heard & Reach** can plot a stationary survey, record GPS observations on Windows or Android with permission, or match a timestamped GPX track to RX logs on desktop. Save only when you want local history. Saved surveys include location, observation times and signal data. Review or delete them on the same device. Each radio can keep up to 20 surveys with up to 2,000 points each.
- In **Settings → Notifications**, choose alerts for mentions, favourites, watched repeaters and coverage changes. Coverage changes compare successive windows of five signals, with a six-decibel threshold and a fifteen-minute cooldown. Quiet hours still apply.
- In **Settings → Workspace**, choose Compact or Comfortable spacing and pin tools. Look for the shortcuts in the wide desktop header, the radio menu or More on Android.
- **Settings → About** has a quick tour, release notes and update controls. See [Updating XCAN](#updating-xcan) for each platform’s installation steps.

## What's new in 1.7

- **Repeater watch** on Home shows the latest signal heard by your radio. Pick a repeater and optionally receive an alert when it returns after 30 quiet minutes. A quiet repeater may still be working.
- **Find in chat** highlights matches in the current conversation. Use the search icon, Ctrl+F or ⌘F. On touchscreens swipe right to reply or left for details.
- **Channel messages** can show **No repeat heard** after 12 seconds. A late echo clears the hint. Only you can choose to resend. A missing echo does not prove a message failed.
- **Reception** groups Beacon stations by the recorded route. Pick a route to filter the map and timeline together. Show all clears the filter. Radio details distinguish direct signal from the last hop.
- **Map → Coverage** adds relay traffic and a private Heard & Reach survey. Compare unique packets and repeats over 15 minutes, one hour, six hours or a day.
- **Radio changes** preserve favourites, pinned chats, message history and drafts in your local profile. Restoring a backup previews available room and prefers original channel slots when available.

### Measure a link

Choose **Home → Repeater watch**. Passive monitoring uses the RX log. To check both directions, choose a two-way test and confirm one or three direct traces. This sends test traffic. Leave at least 15 seconds between probes. Stop cancels remaining tests. An unanswered trace may reflect interference or a busy repeater.

Choose **Map → Coverage → Heard & Reach**. Enter a fixed position or choose the map centre while stationary. For a walk or drive, enable phone GPS on Android or Windows location on a supported PC before starting. XCAN accepts fresh fixes with an accuracy of 75 m or better. On Android, start GPS recording with the app open. A visible location service can keep recording while the app is in the background. Stop the survey when finished. Restart recording after a disconnect.

**Match GPX** works on every platform. Choose a timestamped GPX track covering up to three days. XCAN matches the most recent position at or before each known repeater reception in this radio’s RX log, within 15 seconds. Track times must include a time zone. Only matched samples appear on the map. Gaps can mean missing positions or ambiguous relays. For a return measurement while recording, confirm a two-way test from **Home → Repeater watch**. Reach means a confirmed reply. A timeout is recorded separately from an interruption.

Recording keeps the last 2,000 readings in memory. Choose **Save survey locally** after stopping to store the sampled locations, times, signal levels and repeater details on this device. Each radio can have up to 20 saved surveys. Use **History** to show or delete one. **Clear** only clears the current map readings. Surveys are excluded from XCAN radio backups. Map providers can see which tiles you view.

### Replay a packet

Open **Reception** from a channel message and select **Replay**. Choose a Beacon route or a single arrival first to limit playback to that path. Drag the timeline to pause and scrub. Tap the speed to cycle through 1×, 2×, 4× and 0.5×. Times come from recorded arrivals. Hop animation timing is illustrative. Unknown positions remain gaps. Back returns to the message.

### Optional radio features

**Radio → Advanced** offers a power limit for a manual channel retry. Set a limit appropriate to your equipment and location. An explicit retry can raise the power by up to 3 dB after confirmation. The option resets on disconnect. The new power remains on the radio until you change it. The app does not estimate external amplifier or antenna gain.

On a **Wio L1 with compatible Digitaino firmware**, select **Check Wio L1 alerts** to inspect the radio before copying rules. Sync is manual. The device uses all alerts by default with up to 16 channel and 16 contact exceptions. The app checks the rules after writing. App-wide settings and quiet hours stay local. Stock firmware does not need an update to use the rest of XCAN.

These additions were inspired by [DigitainoMesh](https://github.com/digitaino/DigitainoMesh) and built for XCAN’s shared interface.

## What's new in 1.6.5

- **CartoMini** shows live packet trails on Home and below the Chats list when there is room. Choose your Beacon region first. The feed works without a radio.
- **Move the map** by dragging. Pinch, scroll or use the zoom buttons. Home and Chats share a saved view for each region. The target restores the default view.
- **Route history** shows links heard over the past hour, six hours or 24 hours. Turn history off to see fresh traffic alone. Pause freezes the animation.
- **Live Carto** opens from Map or the expand button. On Windows, the integrated CartoLite view uses Microsoft Edge WebView2. Choose Off, Auto, 15 m, 1 h, 6 h or 24 h above the map. Enable Sound inside CartoLite. On macOS, Linux and Android, the full map uses XCAN’s renderer. Select the external link for CartoLite’s original effects and sound in your browser.
- **Settings → Workspace** controls each card and the optional CartoMini background. Turn off the Home card to restore Local activity. Both mini maps and the background are silent.
- **Bluetooth** on Windows retries an interrupted startup once before message retrieval. Cancel stops the retry. If the identity changes after the contact download starts, XCAN stops before syncing the replacement radio.

## What's new in 1.6.1

- **Chats** keep your place when you switch channels, return from Home or receive messages while reading history. Select the new-message count or scroll to the bottom to follow live traffic again.
- **Channel switching** is faster because XCAN loads reaction menus and extra radio details only when needed.
- **Manage Repeater** and its sign-in screen follow your theme. The controls fit narrow screens and the selected section stays open when you resize the window.

## What's new in 1.6

- **Chat** shows compact reception counts. Select a message for the reception map and timeline. Choose any arrival to follow that route, one at a time. The two-route comparison has been removed.
- **Home** shows what your radio heard over the past 24 hours. Select the chart to open the RX log. Open a recent chat, repeater or route directly from its row. The recent activity map follows the style you select on Map.
- **Map** supports two-finger zoom and pan. Use the style picker at the top left for **Dark** or **Street · Liberty**. Both use the same saved vector tiles. The 2D Liberty view omits 3D buildings and shaded relief.
- **Chat and command lines** support keyboard history. Press **Up** to recall an earlier entry or **Down** to move forward. In a multiline draft, use the first or last line respectively. Go past the newest entry to return to your draft. Recalling text never sends it.
- Chat uses up to 50 of your own loaded messages in that conversation. The radio and repeater consoles keep a short history in memory per target and omit recognized credential commands.
- In-app alerts fade unless the platform reports reduced motion. Android system notifications keep their normal behaviour.

## Get started

On **Android**, follow the [Android setup guide](src/MC1.Android/README.md) for installation, Bluetooth and notifications.

On **Mac and Linux**, follow the [installation guide](packaging/unix/README.md) included as **START-HERE.md** and continue at step 3. On **Windows**, start at step 1.

1. Download the Windows **x64.zip** and its matching **.sha256** file from the [XCAN release](https://github.com/n30nex/Meshcore-X/releases/latest). Choose the ZIP with the version number when available. **MeshCore-XCAN-x64.zip** contains the same build for the updater. This community build is unsigned. Run `Get-FileHash .\MeshCore-XCAN-x64.zip` in PowerShell using the filename you downloaded and compare the result with the checksum.
2. Extract the entire ZIP and run **MeshCore-XCAN-x64.exe**. A first installation starts with an empty profile and manual connection.
3. Search by city, province abbreviation or IATA code. Choose the code your local mesh uses, then select **Use** with that code. For example, Toronto uses YYZ, Montréal uses YUL and Vancouver uses YVR. The directory lists regions known to Beacon. Some areas have no active observers.
4. Choose **Browse regional repeaters** to explore without a radio. Select a repeater to compare recent adverts. For a specific saved contact, use **Contacts → Load Beacon**.
5. To use a companion, disconnect that radio from any other client first. Choose **Connect** and use Bluetooth LE, USB or Wi-Fi. Selecting a Beacon region leaves the radio preset, transmit settings and flood scope unchanged.

The app remembers your choice. The top-right region button and **Settings → General → Beacon region** let you change it or turn Beacon off. **Skip for now** keeps it off until you choose a region. The picker uses a built-in directory when the live list is unavailable.

## Upgrade from an earlier XCAN version

Exit XCAN completely, including the tray icon. Back up the entire `%APPDATA%\MeshCore-XCAN` folder and extract the new ZIP into a fresh application folder. Open the new executable. It reuses the regular XCAN profile, including your contacts, chats and RX log. The isolated Windows test previews, Map Lab and legacy MeshCore profiles stay separate. Exit preview builds before connecting the same radio. Keep the previous application folder and backup in case you need to roll back.

## Démarrage rapide

Décompressez le fichier ZIP et lancez **MeshCore-XCAN-x64.exe**. Choisissez la région IATA de votre réseau local, puis confirmez votre choix. Le bouton en haut à droite permet de changer de région ou de désactiver Beacon. Ce choix ne modifie pas les réglages radio.

La suggestion par IP est facultative. Elle envoie une requête à **ipwho.is**, qui voit votre adresse IP publique. Seul le code régional confirmé est enregistré par XCAN. Vous pouvez aussi choisir votre région manuellement ou ignorer cette étape.

Pour mettre à jour XCAN, fermez l’application, sauvegardez le dossier `%APPDATA%\MeshCore-XCAN` et décompressez la nouvelle version dans un autre dossier. Votre profil XCAN sera réutilisé. Dans **Public** ou un canal à mot-clic comme **#ykf**, sélectionnez un message pour voir les réceptions, la carte et la chronologie. Sélectionnez une réception pour afficher les relais dans l’ordre et mettre le trajet en évidence sur la carte.

## What's new in 1.5

- **Glass layout** adapts to the window. On a narrow screen, use the back arrow to return from a conversation or contact. Ctrl+B switches the floating navigation labels. The Map controls can collapse to give you more room.
- **Reception** shows local copies and Beacon reports. Choose a source to filter the timeline, then select an arrival to expand its route. Signal readings are available in the details view.
- **Contacts** bring together recent receptions, typical signal and frequent routes. Open a known relay from the timeline to inspect its profile.
- **Radio and Beacon** brings connection, battery and clock status together with the region picker. Compatible firmware offers a radio buzzer switch.
- **Background** in Settings offers an animated Canadaverse horizon, a still horizon and glass waves. The animation reuses frames and pauses when hidden. Chat refreshes, history search and map updates also do less work in the background.

## Finding your way around

- **Home** shows the radio, battery, 24-hour totals, local map, active repeaters and recent routes. Up to four unmuted conversations appear with unread chats first. Choose a conversation to open it. **Settings → General → Open Home on startup** controls the startup page. **Ctrl+0** opens Home.
- **Connect → Demo → Start demo radio** lets you try the interface with simulated activity while another installation uses your hardware.
- **Ctrl+K** searches pages, settings, contacts, known repeaters, channels, rooms and up to 5,000 recent messages per visible conversation. Use the arrow keys and Enter to jump to a result. Esc clears the search. Typing does not query Beacon.
- **Chats** groups pins, channels, direct messages and rooms. Choose a group heading to collapse it. Select a message or its numeric badge to see Reception.
- **Contacts** shows the latest three incoming advert paths and up to 24 SNR readings from the last 50 local receptions over seven days. Select **Load Beacon** to check the public record. An unresolved relay is marked with a question mark.
- **Map** combines RX heat, live traffic, one selected route and regional repeaters. Select **Paths** and pick a recent path to follow its hops. **Fit layers** frames visible data.
- **Settings → Workspace** controls Advanced mode, text size, spacing, compact layout, tab labels and accent colour. Resize panels by dragging their divider. The app remembers window size, position and map view. **Settings → Notifications** includes per-channel levels, mentions, favourite contacts and quiet hours in local time.
- Select the radio at the top right to check the latest sync or reconnect using its saved connection. Choose **Connect** to select a different radio.

Home and the regional map layer can fetch a regional repeater sample while open, with a five-minute refresh interval. The activity map uses your saved map style when previews are enabled. Local contact history and search stay on this PC.

## View receptions in Public and hashtag channels

Keep RX logging enabled. Open **Chats** and choose **Public** or a standard hashtag channel such as **#ykf**, **#test** or **#sstv**. Click a message or its receiver count to open the reception panel. Local paths are available even when Beacon has no report.

1. **Routes** group arrivals by the path the packet took. See local and Beacon receivers together. A question mark indicates an uncertain relay. Station counts cannot tell you who read a message.
2. **Reception map** shows the known locations along the route. Missing positions leave gaps. Recorded hops remain available in the list.
3. **Timeline** shows arrival times in local time. Select a row to see the sender, ordered relays and receiver. Select it again to collapse the route. Intermediate repeaters have no individual timestamps unless they also report a reception. Receiver clocks can differ.

- **Replay** animates the recorded routes. Hop timing is illustrative. Switch to **Route list** for missing positions. Gaps stay unconnected on the map.
- **View on map** distinguishes the paths in solid blue and dashed orange. Verified shared links appear in green. Local estimates are optional and never count as verified matches.

XCAN uses your selected Beacon region for every eligible channel. Opening **#ykf** leaves that setting unchanged. The app checks up to 1,600 channel packets from the last 48 hours in your region. It verifies each packet locally using the current channel key and matches a packet hash and nearby reception time. Outgoing messages need a matching RX echo. A synced incoming message without a local recording may still match one exact packet in the published index. A receiver count includes reporting stations in any region for the same packet. It cannot tell you who read the message. Missing observations alone do not establish packet loss.


## Windows Bluetooth, history and time

When a paired radio is disconnected, XCAN listens for it for up to 1.5 seconds. If it hears the radio, XCAN asks Windows to establish a fresh connection before checking the services directly on the radio. This applies both at startup and after you disconnect and reconnect. If Windows reports no activity for about two seconds, XCAN starts the live check to wake the connection. If the radio is quiet or scanning is unavailable, XCAN checks the Windows connection before using saved services. XCAN can retry twice. Cancelling stops further attempts. Replacing a saved pairing always requires your confirmation.

To read messages from a previous radio identity, open **Radio → Radios used on this PC → View history**. Check the firmware and last connection time if two entries have the same name. This read-only window shows up to 5,000 recent messages. It leaves the current radio connected and preserves unread counts. **Forget** deletes that identity's local history.

Before updating firmware, check that you have a secure backup of your radio identity. An XCAN chat backup cannot restore the private key. If supported by your radio, **Radio → Advanced → Identity keys** lets you export it separately. Keep the file private. Anyone with the key can impersonate your radio.

**Bluetooth troubleshooting** — Some Windows pairings can drop during setup. XCAN tries up to three times and records the failed step. Close other radio apps and bring the radio close to this PC before reconnecting. Check for a new sync time before relying on the connection.

If Windows connects briefly and drops the link during setup, **Connect** and **Reconnect** can offer **Pair again**. Cancel keeps the current pairing. Before confirming, check the radio name, the last four digits of its Bluetooth address and the saved PIN. XCAN checks that this radio is nearby and disconnected before removing its Windows pairing and trying a new connection. This affects every app on this PC. If pairing fails, use **Connect** to select the radio and enter its current PIN. Background retries never remove a pairing.

The companion clock can only move forward. When the radio is more than five seconds behind the PC at startup, XCAN advances its clock and reads it back. If the radio is ahead, XCAN leaves it alone. **Radio → Advanced → Sync clock to this PC** checks the current difference and reports the outcome. A clock offset can affect comparisons between different receivers.

### When the radio clock is ahead

XCAN checks the radio clock each time you connect or select **Radio → Re-sync**. Re-sync never restarts the radio. It works with a fresh installation and requires no chat history. A radio running behind gets the usual forward time update. Future contact dates cannot move the PC's sync cursor ahead.

When the contact list is full, XCAN checks the entire table on connection. For five minutes after a complete read, background updates can fetch only changed contacts. **Re-sync** still requests a full check.

On the Seeed Tracker T1000-E with **v1.19.0-a292187** or **v1.19.0-a292187-bz**, check your local time, then open **Radio → Review clock fix**. The review only reads the radio. For a small lead, **Restart and sync** keeps all contact dates unchanged. The buzzer build supports only this option.

After you confirm, XCAN may wait up to 61 seconds in total for the latest contact time to pass. You can cancel during the countdown. If a known contact updates during the wait, XCAN checks again up to twice within that same limit. If the contact list changes or the radio stays busy, try again when it is quiet.

On the stock build, a larger lead with future dates may offer **Fix and restart**. This saves a contacts-only backup under `ClockBackups` in the app profile, corrects the affected dates and verifies them before restart. Keep the backup private. If an interruption leaves the list partially corrected, review again.

A confirmed restart briefly pauses reception. Leave XCAN open. It attempts to reconnect to the same radio and verify the identity and contacts even if automatic reconnection is off. It reads the clock again after loading the contacts before reporting success. If it cannot reconnect, use the saved connection. This does not install firmware, change the identity key or clear the radio.

After a power cycle the T1000-E may start behind. Let XCAN reconnect and verify the time before relying on packet timestamps.

## Map tools

| Tool | What to try |
| --- | --- |
| RX heatmap | Select 15 minutes, 1 hour, 24 hours or 7 days and refresh. End at the last RX to inspect an older log. **Relay links** shows directions, distinct packets and repeat counts for adjacent mapped flood relays. Density includes repeated receptions. |
| Antenna A/B | Set two non-overlapping periods using local time. Compare the same final-hop stations, sample sizes, signal medians and ranges. Traffic, movement and logging gaps can affect the result. |
| Regions | Browse up to 800 repeaters per IATA without changing your home region or radio. Filter recent reports or show unlocated repeaters. |
| Repeater details | Select a repeater to compare regional hearing times, neighbour counts, adverts and local reception history when available. |
| Hops & terrain | Open a route from the map or a reception. Inspect short IDs, local candidates and collisions. With no path selected, the map lists up to 40 distinct flood routes from the latest 256 RX entries. |
| Check terrain | Pick two adjacent positions and set antenna heights and frequency. The elevation profile estimates Fresnel clearance and excludes buildings and vegetation. Unplaced points interrupt a route. |

## Privacy and network access

- Visible CartoMini maps and the optional wallpaper connect to [CartoLite](https://carto.canadaverse.org/) for public reception reports. The service sees your network address. XCAN uses the public region centre and keeps your adjusted view on this device. It sends no local messages, contact records or private radio credentials to CartoLite. Full CartoLite loads the live website, which can store its own display preferences.

- Opening the picker requests [the Canadian directory](https://live.meshcore.ca/api/v1/iatas). The public Beacon API is `https://live.meshcore.ca/api/v1/`. An open Public or standard hashtag chat checks the regional packet index periodically when relevant local receptions exist. Manual refresh fetches a fresh sample.
- A hashtag channel must use the standard key derived from its name. XCAN excludes channels with custom keys even when their names start with `#`. Beacon matching does not send the channel name.
- Contact or repeater lookups use a public key. Packet requests use IDs already published by Beacon. These features never upload your message text, RX database, contact list or channel secrets. Private channels and direct messages are excluded from Beacon matching.
- The optional daily release check contacts GitHub. Downloads request a platform-specific package and checksum from GitHub and its asset servers. The requests include your IP address and app version. They contain no radio, message, location or survey data. Disable automatic checks and downloads in **Settings → About**.
- **Suggest by IP** sends a request to [ipwho.is](https://ipwhois.io/privacy) only when you press it. The provider sees your public IP. XCAN compares the approximate location with available Canadian region centres locally. A VPN or mobile connection can make the suggestion inaccurate. No region is applied without your confirmation. The IP and estimated coordinates are not saved by XCAN.
- Map tiles may be requested for the displayed area. **Check terrain** sends sampled coordinates along the selected link to Open-Meteo. Other optional services, such as link previews, are separate from Beacon.
- On Windows, local history is in `%APPDATA%\MeshCore-XCAN`. WebView data uses `%LOCALAPPDATA%\MeshCore-XCAN`. The download contains no user data. To return to a previous client, disconnect and exit XCAN, then reconnect the radio in that client.

## Source and credits

Each package includes **BUILD.txt**, **SHA256SUMS.txt**, the corresponding source archive, GPL-3.0 and third-party notices. To build on Windows with the .NET 10 SDK, extract the source archive and run `.\publish.ps1 -Runtimes win-x64`. The executable is written to `dist`.

Based on [MeshCore-X v1.2.0](https://github.com/Yandi9/Meshcore-X) by YndreW and [MeshCore One](https://github.com/Avi0n/MeshCoreOne) by Avi0n and contributors. XCAN adds a Canadian region picker, Beacon integration, message replay and a Canadaverse interface with original AI-generated artwork. See LICENSE and THIRD-PARTY-NOTICES.md.
