# MeshCore-XCAN 1.12

For Short (S4), private transfers and automatic repairs, see [XCAN 1.12.1](XCAN-1.12.1.md).

[Downloads](https://github.com/n30nex/Meshcore-X/releases/tag/1.12) · [Install and update](XCAN.md#updating-xcan)

## Sharing pictures

Use **Tools → SSTV**. On phones, open **More → Tools → SSTV**. Connect one MeshCore companion per app with matching radio settings and companion protocol 11 or newer. Join **#sstv** when prompted. This adds the standard public picture hashtag to an empty slot and keeps it on the radio. A duplicate, renamed or mismatched channel must be resolved first.

### Public pictures

1. In [Mesh SSTV 95](https://canadaverse.org/sstv/?broadcast=receive) or Canadaverse SSTV on the other radio, choose **Public #sstv → Receive**.
2. XCAN defaults to **Local mesh · regional**. Check the region before sending. For Waterloo Region, use **ykf**. Each packet temporarily sets the regional scope, then restores the radio default. A failed scope check stops the transfer. If restoration cannot be confirmed, restart the companion before reconnecting.
3. For an explicitly direct send, choose **Nearby · zero hops**. This never changes the flood scope and has no relay fallback. Leaving the page resets the route to regional. In the other programs select **Public #sstv → Send** and choose **Local mesh · #ykf** or **Nearby** before connecting. The region sets forwarding. Everyone listening on #sstv can save public pictures and read the station name.
4. XCAN ignores optional public sender proofs and thumbnail packets. A station name does not identify a verified sender. Choose a still JPG, PNG or WebP under 24 MB. On Android, share one image to XCAN or use **Camera** for a small snapshot. A draft cannot transmit on import. Choose a crop, adjust the position and add a short caption if needed. Press **Apply edits** to see the encoded picture before sending.
5. Start with **Small**. **Classic** works with older listeners. **Recovery v3.2** can use replacement packets and up to four extra repair batches. Confirm your station, route and packet count before sending. Airtime is a conservative estimate for your transmitter. The total includes gaps and may increase with other traffic. **Stop** cancels remaining packets.
6. The receiver stays silent. The radio accepting packets does not confirm delivery. Check the receiving screen for progress and repairs. XCAN can resume interrupted public pictures for 20 minutes after the last useful packet, on the same radio and #sstv slot. It keeps up to twelve recent public pictures locally by default. Turn off history to stop retaining completed pictures between sessions. **Clear** also discards partial transfers for this channel. Exported images remain on your device.
7. Enable **Alert on new public pictures** to receive a generic alert after a verified picture completes. App and system notification preferences still apply.

### One-to-one pictures

Choose **One-to-one · Binary S5** on XCAN and **One-to-one → Binary** with **Mesh flood** and **Local mesh · #ykf** on the other station. Use **ykf** on XCAN. The regional scope must agree. S5 needs another empty slot on both radios. Private mode only appears when the platform supports its authentication format.

Start **Listen privately** on the receiving side first. The sending side uses **Offer privately** with a prepared picture. Discovery is public and reveals the station name. Compare the displayed codes through a trusted separate channel before approving either end. Decline if the codes differ. A station name alone cannot verify identity. An approved session exchanges control packets and delivery acknowledgements for one image. Private pictures stay in memory only. Save a received picture before disconnecting.

The temporary slot is checked before removal. If the radio disconnects unexpectedly, check for a leftover **SSTV temporary** channel before pairing again. Do not remove an unfamiliar channel. XCAN supports regional Binary S5 WebP transfers. Short, directed private paths, Turbo, file and voice transfers remain in the standalone programs.

## Connecting over Wi-Fi

**TCP / Wi-Fi** is in the radio menu and the Connect dialog. Choose a companion that accepts MeshCore TCP frames on a trusted network. Enter its IP address or local host name. Port 5000 is the default. A pasted port takes precedence. Examples include `radio.local:5000`, `tcp://192.0.2.10:5000` and `[2001:db8::5]:5000`. Use your actual companion address. A connected session can be saved and reopened from Recent. Reconnecting checks the saved identity. TCP is unencrypted. Keep the service private and do not expose it to the internet.

Android and the F-Droid build use the same ongoing radio notification for TCP and Bluetooth. Android's connected-device service can run for a network radio without Bluetooth access. XCAN does not change Wi-Fi settings or search the network. The radio needs TCP-capable firmware or a compatible bridge. This update leaves Bluetooth and USB available.

## Getting around XCAN

1. **Home** shows the radio state, battery and last local packet together. Beacon reports its own region and last check. Saved chats remain available during a retry.
2. **Notifications** group a burst in each chat. The first mention can stand out once. Pause alerts for one hour, limit chat alerts to direct messages and mentions, or hide message text. The per-channel rows show which rule applies. Muting and unread behaviour are independent of the one-hour pause.
3. **Catch up** opens the first unread conversation with mentions first, then direct messages. The next action at the end of a chat names the next conversation and counts the ones remaining. You control when to advance.
4. **Reception** shows a hop diagram if the route has no known coordinates. Open Replay for the full relay list. Only the receiver has an observed timestamp. A question mark means the relay identity is uncertain.
5. **Navigation** moves to the left on wide desktops. Compact windows keep the bottom controls. On phones use Home, Chats, Contacts, Map and More. More also opens radio controls, tools and settings.
6. **Startup** puts a short 650 ms pulse in the header. The app accepts clicks and keyboard input immediately. Reduced motion skips the effect.
7. **Sounds** offers optional in-app samples for mentions, direct messages and a restored radio link. The cues start off. Background alerts use the device's notification settings. Regular channel packets are silent.
8. **Motion** highlights a new arrival or selected reception once. Low power and reduced motion leave the route still. Reading positions are preserved.

XCAN prepares the first chat layout while Home is idle and targets the unread line or newest messages. Returning to a packet keeps the reading position separate from the selected packet. Cached Beacon details can populate the panel in one pass.
