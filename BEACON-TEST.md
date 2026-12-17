# MeshCore · Beacon Test

This x64 Windows test build uses the public Canadaverse Beacon preview. It runs in its own folder with a fresh profile. Leave your regular MeshCore installation and data in place.

## Try Beacon without a radio

1. Run `MeshCore-Beacon-Test-x64.exe`. The local test build is unsigned.
2. Click **Browse Beacon · YKF** on the welcome screen, in the connection window or in **Contacts**. You can keep your regular client connected.
3. Choose a repeater. Compare the YKF and network timestamps, select an advert, and inspect where each receiver heard it. Select **Refresh** to update the sample.

## Compare your own receptions

1. Disconnect the companion from the regular client before connecting that same radio to Beacon Test. If it stays connected in the tray, use the regular client’s Quit action. The test build defaults to manual connection. You can skip radio setup if your radio is already configured.
2. Keep **Record RX log** on and let the radio receive some adverts. Previously logged packets from other installations are excluded.
3. In **Contacts**, choose a contact and click **Load Beacon**. The lookup uses its full public key. The contact's stored outgoing route remains unchanged.
4. **Latest** selects the latest Beacon advert in the sample. **Last shared** selects the newest matching advert in both sources. It becomes available when there is a match. You can also select individual adverts, including local-only receptions. Choose **Show all paths** for longer lists.

## What the results mean

- My RX log shows received adverts for the selected node and radio. YKF and network timestamps are Beacon’s node sightings. A newer sighting elsewhere does not prove your radio missed a transmission.
- A path ends at the named receiver. Signal measurements describe its final hop. Direct means zero recorded repeaters. A question mark flags an unresolved or ambiguous repeater prefix.
- A receiver may have several paths. Duplicate broker reports of the same receiver, path and hop width count once. The comparison uses the first reception on each such path.
- The YKF picker lists up to 50 repeaters. The comparison uses up to 10 adverts from the latest 200 Beacon observations and up to 50 local receptions within seven days, subject to RX log retention. No match in this sample does not establish packet loss.

## Data and isolation

The app makes on-demand, read-only HTTPS requests to `https://canadaverse.org/beacon-dev/api/v1/`. An individual contact lookup sends its public key. Only packet hashes already returned by Beacon are requested. The comparison does not upload messages, logs, contact lists or radio keys. Cached Beacon responses are held in memory during the current session and marked when used after a network error.

The profile is in `%APPDATA%\MeshCore-Beacon-Test`. WebView data, if used, is in `%LOCALAPPDATA%\MeshCore-Beacon-Test`. The test app uses separate process activation and in-app notifications. It leaves protocol registration, Windows startup and the lock screen widget to the regular installation.

Close Beacon Test to exit by default. If you enable minimize to tray, use Quit in its tray menu. To switch back, reopen the regular app and reconnect. The test folder and its two separate profile folders can be removed after exit if you no longer need that history.

## Source and build

The source is based on Yandi9/Meshcore-X v1.2.0. With a .NET 10 SDK on Windows, run `.\publish.ps1 -Runtimes win-x64` from the source root. The self-contained program is written under `dist`. See LICENSE and THIRD-PARTY-NOTICES.md.
