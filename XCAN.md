# MeshCore-XCAN for Windows

**Windows x64 · 1.4 workspace preview · stable release 1.3.1**

**New in 1.3.1** — Standard hashtag channels such as **#ykf** now show the same Beacon receiver counts, timelines and path maps as Public. XCAN checks existing RX captures when you open the chat.

MeshCore-XCAN is a Canadian community edition of [MeshCore-X](https://github.com/Yandi9/Meshcore-X). Browse local repeaters with [MeshCore Canada Beacon](https://live.meshcore.ca/), then connect a companion radio to compare your receptions with public observations. The app is an independent fork by [Canadaverse](https://canadaverse.org/).

## 1.4 workspace preview

**Preview 7** checks the radio clock each time you connect. It works with a fresh installation and requires no chat history. A radio running behind gets the usual forward time update. Future contact dates cannot move the PC's sync cursor ahead.

On a Seeed Tracker T1000-E running the verified Bluetooth build **v1.19.0-a292187**, open **Radio → Review clock fix** if the clock is ahead. Check the time in Windows first. Reviewing reads the current radio without changing it. **Fix and restart** saves a contacts-only JSON copy under the preview profile's `ClockBackups` folder, corrects future modification times, checks the result and requests a normal reboot. With no future dates, the only action offered is **Restart**.

Keep XCAN open and the radio powered until it reconnects. If automatic reconnect is off, choose **Reconnect**. Look for confirmation of the clock, radio identity and contact count. A lost connection may leave a partially corrected list. Review again before retrying. The radio may miss traffic during restart. This feature does not change the identity key, clear the radio or install firmware. The contact file contains names and positions, so keep it private.

**Preview 6** tries a fresh Windows service lookup when reconnecting a saved Bluetooth radio. This second attempt starts without the background connection loop. The last attempt still waits for a steady link. Cancelling stops the retries. A new pairing always requires your confirmation before XCAN removes a saved one.

To read messages from a previous radio identity, open **Radio → Radios used on this PC → View history**. Check the firmware and last connection time if two entries have the same name. This read-only window shows up to 5,000 recent messages. It leaves the current radio connected and preserves unread counts. **Forget** deletes that identity's local history.

Before updating firmware, check that you have a secure backup of your radio identity. An XCAN chat backup cannot restore the private key. If supported by your radio, **Radio → Advanced → Identity keys** lets you export it separately. Keep the file private. Anyone with the key can impersonate your radio.

In **Public** or a standard hashtag channel, click a message or its receiver badge to open the reception panel.

1. **Heard by** lists the final repeaters heard by your radio, plus the stations that reported the packet to Beacon over MQTT. A question mark marks an uncertain relay. Station counts say nothing about who read the message.
2. **Paths** maps known positions. Green marks your radio and blue marks Beacon stations. Missing positions leave gaps. Click the map for replay.
3. **Timeline** shows each recorded arrival in local time, with the repeaters in path order. Intermediate repeaters have no individual timestamps unless they also report a reception. Receiver clocks can differ.

Use **Compare paths** to pick two arrivals. Select **Details** for signal readings, relay history and terrain. Compact windows put the panel below the chat.

**Bluetooth troubleshooting** — Some Windows pairings can drop during setup. XCAN tries up to three times and records the failed step. Close other radio apps and bring the radio close to this PC before reconnecting. Check for a new sync time before relying on the connection.

If Windows connects briefly and drops the link during setup, **Connect** and **Reconnect** can offer **Pair again**. Cancel keeps the current pairing. Before confirming, check the radio name, the last four digits of its Bluetooth address and the saved PIN. XCAN checks that this radio is nearby and disconnected before removing its Windows pairing and trying a new connection. This affects every app on this PC. If pairing fails, use **Connect** to select the radio and enter its current PIN. Background retries never remove a pairing.

The companion clock can only move forward. When the radio is more than five seconds behind the PC at startup, XCAN advances its clock and reads it back. If the radio is ahead, XCAN leaves it alone. **Radio → Sync clock to this PC** checks the current difference and reports the outcome. A clock offset can affect comparisons between different receivers.

The executable built with `-p:WorkspacePreview=true` uses `%APPDATA%\MeshCore-XCAN-WorkspacePreview` and a separate activation pipe. It starts empty, with no personal data or paired radio settings. Your regular XCAN installation keeps its own profile. Disconnect your companion from other clients before connecting it here. To go back, disconnect the preview and exit it, then use your previous app.

To build this preview from source with the .NET 10 SDK, run the following in the repository root.

```powershell
dotnet publish src/MC1.Windows/MC1.Windows.csproj -c Release -f net10.0-windows10.0.19041.0 -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:WorkspacePreview=true -o preview
```

- **Home** opens by default. See traffic totals, active final-hop repeaters, routes and the local activity map. The totals cover the last 24 hours. Choose **Settings → General → Open Home on startup** to start in Chats instead. **Ctrl+0** opens Home. The existing Ctrl+1 through Ctrl+6 shortcuts are unchanged.
- **Connect → Demo → Start demo radio** lets you try the interface with simulated activity while another installation uses your hardware.
- **Ctrl+K** searches pages, settings, contacts, known repeaters, channels, rooms and up to 5,000 recent messages per visible conversation. Use the arrow keys and Enter to jump to a result. Esc clears the search. Typing does not query Beacon.
- **Chats** groups pinned chats, channels, direct messages and rooms. Click a group heading to collapse it. Right-click a channel message for replay, relay inspection or diagram export when enough data is available.
- **Contacts** shows the latest three incoming advert paths and up to 24 SNR readings from the last 50 local receptions over seven days. Select **Load Beacon** to check the public record. An unresolved relay is marked with a question mark.
- **Map** combines 24-hour RX heat, recent live traffic, two selected routes and regional Beacon repeaters. **Fit layers** frames the visible data. Compare two receptions of the same message from Chats when you need an exact packet match.
- **Settings → Workspace** controls Advanced mode, text size, spacing, compact layout, sidebar and accent colour. Resize panels by dragging their divider. The app remembers window size, position and map view. **Settings → Notifications** includes per-channel levels, mentions, favourite contacts and quiet hours in local time.
- The **status bar** shows your radio, battery, latest sync in this session and most recent Beacon response. Hover for details. Reconnect uses the selected radio’s last saved connection. Connect lets you pick a different one.

Home and the regional map layer can fetch a regional repeater sample while open, with a five-minute refresh interval. The activity map follows the map preview preference. Local contact history and search stay on this PC. The network and privacy notes below apply to the preview too.

## Get started with the stable release

1. Download **MeshCore-XCAN-x64.zip** and its **.sha256** file from the [XCAN release](https://github.com/n30nex/Meshcore-X/releases/tag/v1.3.1-xcan.1). This community build is unsigned. Compare the SHA-256 with `Get-FileHash .\MeshCore-XCAN-x64.zip` in PowerShell.
2. Extract the entire ZIP and run **MeshCore-XCAN-x64.exe**. A first installation starts with an empty profile and manual connection.
3. Search by city, province abbreviation or IATA code. Choose the code your local mesh uses, then select **Use** with that code. For example, Toronto uses YYZ, Montréal uses YUL and Vancouver uses YVR. The directory lists regions known to Beacon. Some areas have no active observers.
4. Choose **Browse regional repeaters** to explore without a radio. Select a repeater to compare recent adverts. For a specific saved contact, use **Contacts → Load Beacon**.
5. To use a companion, disconnect that radio from any other client first. Choose **Connect** and use Bluetooth LE, USB or Wi-Fi. Selecting a Beacon region leaves the radio preset, transmit settings and flood scope unchanged.

The app remembers your choice. The top-right region button and **Settings → General → Beacon region** let you change it or turn Beacon off. **Skip for now** keeps it off until you choose a region. The picker uses a built-in directory when the live list is unavailable.

## Upgrade from an earlier XCAN version

Exit XCAN completely, including the tray icon. Back up the entire `%APPDATA%\MeshCore-XCAN` folder and extract the new ZIP into a fresh application folder. Open the new executable. It reuses the regular XCAN profile, including your contacts, chats and RX log. Legacy MeshCore and Map Lab profiles stay separate. Keep the previous application folder and backup in case you need to roll back.

## Démarrage rapide

Décompressez le fichier ZIP et lancez **MeshCore-XCAN-x64.exe**. Choisissez la région IATA de votre réseau local, puis confirmez votre choix. Le bouton en haut à droite permet de changer de région ou de désactiver Beacon. Ce choix ne modifie pas les réglages radio.

La suggestion par IP est facultative. Elle envoie une requête à **ipwho.is**, qui voit votre adresse IP publique. Seul le code régional confirmé est enregistré par XCAN. Vous pouvez aussi choisir votre région manuellement ou ignorer cette étape.

Pour mettre à jour XCAN, fermez l’application, sauvegardez le dossier `%APPDATA%\MeshCore-XCAN` et décompressez la nouvelle version dans un autre dossier. Votre profil XCAN sera réutilisé. Depuis la version 1.3.1, les canaux à mot-clic comme **#ykf** offrent les mêmes outils Beacon que **Public**. Sélectionnez le nombre de stations réceptrices pour voir les trajets ou choisissez **Find A/B** puis **A/B map** pour comparer deux réceptions du même message.

## Compare messages in Public and hashtag channels

Keep RX logging enabled. Open **Chats** and choose **Public** or a standard hashtag channel such as **#ykf**, **#test** or **#sstv**. Select a receiver count or **Latest match**. **Local paths** opens a recorded packet even when the network has no match. Named relays open a read-only view of their adverts. **Possible** marks a local prefix match. Unresolved relays have no assigned position.

- **Compare paths** shows your radio first. Signal readings are for the final hop at each receiver.
- **Timeline** orders arrivals by the reporting clocks. Differences between clocks can affect that order.
- **Replay map** animates the recorded routes. Hop timing is illustrative. Switch to **Route list** for missing positions. Gaps stay unconnected on the map.
- **Find A/B** favours loaded messages with multiple local arrivals and adjacent repeater positions. Choose **A/B map** or **Compare as B**. Solid blue and dashed orange distinguish the paths. Verified shared links appear in green. Local estimates are optional and never count as verified matches.
- **Preview Discord PNG** creates a diagram with temporary relay numbers. It omits positions, station names, keys, exact timestamps and chat text. You can include a rounded arrival difference. Check whether the hop pattern is recognizable before sharing. The app saves the PNG locally.

XCAN uses your selected Beacon region for every eligible channel. Opening **#ykf** leaves that setting unchanged. The app checks up to 1,600 channel packets from the last 48 hours in your region. It verifies each packet locally using the current channel key and matches a packet hash and nearby reception time. Messages need a matching RX capture, including an echo for outgoing messages. A receiver count includes reporting stations in any region for the same packet. It cannot tell you who read the message. Missing observations alone do not establish packet loss.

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

- Opening the picker requests [the Canadian directory](https://live.meshcore.ca/api/v1/iatas). The public Beacon API is `https://live.meshcore.ca/api/v1/`. An open Public or standard hashtag chat checks the regional packet index periodically when relevant local receptions exist. Manual refresh fetches a fresh sample.
- A hashtag channel must use the standard key derived from its name. XCAN excludes channels with custom keys even when their names start with `#`. Beacon matching does not send the channel name.
- Contact or repeater lookups use a public key. Packet requests use IDs already published by Beacon. These features never upload your message text, RX database, contact list or channel secrets. Private channels and direct messages are excluded from Beacon matching.
- **Suggest by IP** sends a request to [ipwho.is](https://ipwhois.io/privacy) only when you press it. The provider sees your public IP. XCAN compares the approximate location with available Canadian region centres locally. A VPN or mobile connection can make the suggestion inaccurate. No region is applied without your confirmation. The IP and estimated coordinates are not saved by XCAN.
- Map tiles may be requested for the displayed area. **Check terrain** sends sampled coordinates along the selected link to Open-Meteo. Other optional services, such as link previews, are separate from Beacon.
- Local history is in `%APPDATA%\MeshCore-XCAN`. WebView data uses `%LOCALAPPDATA%\MeshCore-XCAN`. The download contains no user data. To return to a previous client, disconnect and exit XCAN, then reconnect the radio in that client.

## Source and credits

The ZIP includes **BUILD.txt**, **SHA256SUMS.txt**, the corresponding source archive, GPL-3.0 and third-party notices. To build on Windows with the .NET 10 SDK, extract the source archive and run `.\publish.ps1 -Runtimes win-x64`. The executable is written to `dist`.

Based on [MeshCore-X v1.2.0](https://github.com/Yandi9/Meshcore-X) by YndreW and [MeshCore One](https://github.com/Avi0n/MeshCoreOne) by Avi0n and contributors. XCAN adds a Canadian region picker, Beacon integration, message replay and a Canadaverse interface with original AI-generated artwork. See LICENSE and THIRD-PARTY-NOTICES.md.
