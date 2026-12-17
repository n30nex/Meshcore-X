# MeshCore · MX4 Beacon

An unofficial, unsigned Windows x64 test build with Public chat reception details and the YKF repeater browser.

## Try one message

1. Run `MeshCore-MX4-Beacon-x64.exe`. You can leave the radio connected to your regular app while you browse copied history.
2. Open **Chats → Public**. After the YKF check, choose **Latest match** or click the receiver count under a message. **Local paths** opens a captured packet without a current Beacon match. You can also right-click a message and choose **Beacon paths and timing**.
3. **Compare paths** puts your radio first. Each card shows its receiver, arrival time, recorded hops and final signal. Select a named repeater to see its Beacon history and compare adverts. A **Possible** label identifies a local contact with a matching prefix. Ambiguous and unknown hops remain unresolved.
4. **Timeline** sorts arrivals by the receivers’ clocks and shows offsets from the earliest report. Clock differences can affect this ordering.
5. **Replay map** plays receptions in order. Pause, drag the slider or select a receiver. Use **Route list** to follow unplaced hops. Return with **Show map** when positions are available. The map draws only consecutive known positions. A question mark marks missing coordinates. Movement between hops is illustrative.

**Receiver counts** show stations that reported a packet to Beacon. They cannot tell you who read the message. The badge uses the latest available index count. Details show validated paths, so the numbers can differ when a report changes or a path is incomplete. Signal readings describe the final hop at each receiver.

## Which messages can match?

- Only the built-in Public channel key qualifies. Each packet must authenticate locally and match the message’s sender label, wire time, text type and contents. Outgoing messages need a logged echo. Gaps in RX history are normal.
- The app checks the loaded conversation against up to 1,600 recent YKF channel packets from the past 48 hours. It requires the same packet hash and a reception within two minutes of the first Beacon report. For a YKF match, receivers can be in any region. An absent report does not establish packet loss.
- The foreground Public chat refreshes periodically. Use the refresh arrow for an immediate check. Keep **Record RX log** enabled to capture future paths. Local history stays available when Beacon is offline.
- Under **Chats**, **Archived DMs** appears only when messages refer to contacts no longer in the database. These threads are grouped by their original contact IDs and are read-only.

## Contacts and adverts

Choose **Contacts → Browse Beacon · YKF** to inspect recent repeaters without a radio, or open a contact and choose **Load Beacon** for a full public key lookup. **Latest** selects the latest Beacon advert. **Last shared** selects the newest advert captured by both sources. These comparisons leave the radio’s outgoing routes unchanged.

## Data and isolation

MX4 uses `%APPDATA%\MeshCore-MX4-Beacon` for local data and `%LOCALAPPDATA%\MeshCore-MX4-Beacon` for WebView data. It has its own process activation and in-app notifications. The portable ZIP contains no user profile. A separately copied local history is a snapshot. Later messages in other installations do not sync automatically.

The history copy excludes device credentials, private channel keys and saved radio connections. Private channel history is viewable offline. For live testing, disconnect the same radio from your other app first, connect manually in MX4, then sync channels from the radio. To return to the other app, disconnect MX4 first.

Beacon comparisons read from `https://canadaverse.org/beacon-dev/api/v1/`. Public chat retrieves a regional index. Packet details request only hashes already listed by Beacon. Opening a repeater or contact can send its public key. No chat text, private channel keys, contact lists or RX logs are uploaded by these features. The map can request tiles from the map provider for the displayed area.

## Source and build

Based on Yandi9/Meshcore-X v1.2.0. With the .NET 10 SDK on Windows, run `.\publish.ps1 -Runtimes win-x64` from the source root. The self-contained program is written under `dist`. See LICENSE and THIRD-PARTY-NOTICES.md.
