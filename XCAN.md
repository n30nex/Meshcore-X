# MeshCore-XCAN for Windows

**Public preview · Windows x64 · 1.2.0-xcan.1**

MeshCore-XCAN is a Canadian community edition of [MeshCore-X](https://github.com/Yandi9/Meshcore-X). Browse local repeaters with [MeshCore Canada Beacon](https://live.meshcore.ca/), then connect a companion radio to compare your receptions with public observations. The app is an independent fork by [Canadaverse](https://canadaverse.org/).

## Get started

1. Download **MeshCore-XCAN-x64.zip** and its **.sha256** file from the [XCAN release](https://github.com/n30nex/Meshcore-X/releases/tag/v1.2.0-xcan.1). This community preview is unsigned. You can compare the SHA-256 with `Get-FileHash .\MeshCore-XCAN-x64.zip` in PowerShell.
2. Extract the entire ZIP and run **MeshCore-XCAN-x64.exe**. It starts with a separate empty profile and manual connection.
3. Search by city, province abbreviation or IATA code. Choose the code your local mesh uses, then select **Use** with that code. For example, Toronto uses YYZ, Montréal uses YUL and Vancouver uses YVR. The directory lists regions known to Beacon. Some areas have no active observers.
4. Choose **Browse regional repeaters** to explore without a radio. Select a repeater to compare recent adverts. For a specific saved contact, use **Contacts → Load Beacon**.
5. To use a companion, disconnect that radio from any other client first. Choose **Connect** and use Bluetooth LE, USB or Wi-Fi. Selecting a Beacon region leaves the radio preset, transmit settings and flood scope unchanged.

The app remembers your choice. The top-right region button and **Settings → General → Beacon region** let you change it or turn Beacon off. **Skip for now** keeps it off until you choose a region. The picker uses a built-in directory when the live list is unavailable.

## Démarrage rapide

Décompressez le fichier ZIP et lancez **MeshCore-XCAN-x64.exe**. Choisissez la région IATA de votre réseau local, puis confirmez votre choix. Le bouton en haut à droite permet de changer de région ou de désactiver Beacon. Ce choix ne modifie pas les réglages radio.

La suggestion par IP est facultative. Elle envoie une requête à **ipwho.is**, qui voit votre adresse IP publique. Seul le code régional confirmé est enregistré par XCAN. Vous pouvez aussi choisir votre région manuellement ou ignorer cette étape.

## Compare a Public message

Keep RX logging enabled. In **Chats → Public**, select a receiver count or **Latest match**. **Local paths** opens a recorded packet even when the network has no match. Named relays open a read-only view of their adverts. **Possible** marks a local prefix match. Unresolved relays have no assigned position.

- **Compare paths** shows your radio first. Signal readings are for the final hop at each receiver.
- **Timeline** orders arrivals by the reporting clocks. Differences between clocks can affect that order.
- **Replay map** animates the recorded routes. Hop timing is illustrative. Switch to **Route list** for missing positions. Gaps stay unconnected on the map.

The app checks up to 1,600 channel packets from the last 48 hours in your region. It verifies the Public packet locally and matches a packet hash and nearby reception time. Outgoing messages need a recorded echo. A receiver count includes reporting stations in any region for the same packet. It cannot tell you who read the message. Missing observations alone do not establish packet loss.

## Privacy and network access

- Opening the picker requests [the Canadian directory](https://live.meshcore.ca/api/v1/iatas). The public Beacon API is `https://live.meshcore.ca/api/v1/`. The foreground Public conversation checks its packet index periodically when relevant local receptions exist. Manual refresh fetches a fresh sample.
- Contact or repeater lookups use a public key. Packet requests use IDs already published by Beacon. These features never upload your message text, RX database, contact list or channel secrets. Private channels and direct messages are excluded from Beacon matching.
- **Suggest by IP** sends a request to [ipwho.is](https://ipwhois.io/privacy) only when you press it. The provider sees your public IP. XCAN compares the approximate location with available Canadian region centres locally. A VPN or mobile connection can make the suggestion inaccurate. No region is applied without your confirmation. The IP and estimated coordinates are not saved by XCAN.
- Map tiles may be requested for the displayed area. Other optional services, such as link previews, are separate from Beacon.
- Local history is in `%APPDATA%\MeshCore-XCAN`. WebView data uses `%LOCALAPPDATA%\MeshCore-XCAN`. The download contains no user data. To return to a previous client, disconnect and exit XCAN, then reconnect the radio in that client.

## Source and credits

The ZIP includes **BUILD.txt**, **SHA256SUMS.txt**, the corresponding source archive, GPL-3.0 and third-party notices. To build on Windows with the .NET 10 SDK, extract the source archive and run `.\publish.ps1 -Runtimes win-x64`. The executable is written to `dist`.

Based on [MeshCore-X v1.2.0](https://github.com/Yandi9/Meshcore-X) by YndreW and [MeshCore One](https://github.com/Avi0n/MeshCoreOne) by Avi0n and contributors. XCAN adds a Canadian region picker, Beacon integration, message replay and a Canadaverse interface with original AI-generated artwork. See LICENSE and THIRD-PARTY-NOTICES.md.
