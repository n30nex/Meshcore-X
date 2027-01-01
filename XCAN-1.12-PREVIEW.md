# MeshCore-XCAN 1.12 Preview 4

This branch packages a test version for Windows x64, Linux x64 and ARM64, both Mac architectures and both Android editions. Stable downloads and update channels stay on 1.11.3. Clean builds contain no user history.

## New in Preview 4

**TCP / Wi-Fi** is in the radio menu and the Connect dialog. Choose a companion that accepts MeshCore TCP frames on a trusted network. Enter its IP address or local host name. Port 5000 is the default. A pasted port takes precedence. Examples include `radio.local:5000`, `tcp://192.0.2.10:5000` and `[2001:db8::5]:5000`. Use your actual companion address. A connected session can be saved and reopened from Recent. Reconnecting checks the saved identity. TCP is unencrypted. Keep the service private and do not expose it to the internet.

Android and the F-Droid build use the same ongoing radio notification for TCP and Bluetooth. Android's connected-device service can run for a network radio without Bluetooth access. XCAN does not change Wi-Fi settings or search the network. The radio needs TCP-capable firmware or a compatible bridge. This update leaves Bluetooth and USB available.

1. **Home** shows the radio state, battery and last local packet together. Beacon reports its own region and last check. Saved chats remain available during a retry.
2. **Notifications** group a burst in each chat. The first mention can stand out once. Pause alerts for one hour, limit chat alerts to direct messages and mentions, or hide message text. The per-channel rows show which rule applies. Muting and unread behaviour are independent of the one-hour pause.
3. **Catch up** opens the first unread conversation with mentions first, then direct messages. The next action at the end of a chat names the next conversation and counts the ones remaining. You control when to advance.
4. **Reception** shows a hop diagram if the route has no known coordinates. Open Replay for the full relay list. Only the receiver has an observed timestamp. A question mark means the relay identity is uncertain.
5. **Navigation** moves to the left on wide desktops. Compact windows keep the bottom controls. On phones use Home, Chats, Contacts, Map and More. More also opens radio controls, tools and settings.
6. **Startup** puts a short 650 ms pulse in the header. The app accepts clicks and keyboard input immediately. Reduced motion skips the effect.
7. **Sounds** offers optional in-app samples for mentions, direct messages and a restored radio link. The cues start off. Background alerts use the device's notification settings. Regular channel packets are silent.
8. **Motion** highlights a new arrival or selected reception once. Low power and reduced motion leave the route still. Reading positions are preserved.

The preview prepares the first chat layout while Home is idle and targets the unread line or newest messages. Returning to a packet keeps the reading position separate from the selected packet. Cached Beacon details can populate the panel in one pass.

## Check chat performance

Open Chats from Home. Check that the newest message or first unread row appears in the right conversation. In two channels, open a recorded packet and choose a route. Replay it, return to the chat and switch between channels. Verify the selected message, route and scroll position after each switch. Try again while Beacon refreshes and with the network offline.

## Try the preview

1. Use a fresh folder for the desktop package. Windows, Mac and Linux use the MeshCore-XCAN-112Preview4 data folder. On Android, look for **XCAN 1.12 P4** (.p112p4) or **XCAN FD 1.12 P4** (.fdroid.p112p4). Both need a preview signature to install. Automated builds export unsigned APKs and use a temporary signature in the emulator.
2. For a clean install, use the encrypted profile export in your current app if you want to move history. Verify the imported data before making any changes to the source. Keep private exports out of bug reports.
3. Open Home with unread conversations. Catch up puts mentions first, followed by direct messages and other chats. Recent switches back to the usual list. Choose a chat, read to the end and use Next unread. Muted chats stay out of the queue and the combined count.
4. Open a channel packet. Check the local reception count, Beacon stations and check time. Expand a path to follow individual arrivals or replay the packet. A missing radio capture is labelled separately.
5. Try French in Settings. Check setup, chat navigation, reception, notifications and the transfer prompts at phone width.
6. Export a test profile. Check the estimated file size and contents. If the complete history is too large, check the size without RX logs. Local records stay intact. Importing into an existing profile still requires confirmation.

## Build and verification

Set XcanPatchPreview=true for the isolated build. Directory.Build.props supplies the shared version, profile and Android package names. Standard release flags cannot be combined with the preview. Run the core, protocol and screen checks with the same preview flag as the packages. The F-Droid workflow compiles the pinned runtime components from source and tests a separate APK. A preview never writes to a repository feed.

The 1.11.4 recovery and unread fixes are included here. Forget clears the selected radio’s local data, including quick replies and saved per-radio preferences. Import can recover a backup after an older version left quick replies behind. Only exercise Forget against disposable profiles with a verified backup.
