# MeshCore-XCAN 1.9 Preview 4

Install this test build alongside the stable app. Extract Windows and Linux archives into a new directory. On macOS, copy the separately named preview app into Applications. Android uses a separate app ID and needs a signed preview APK. The CI Android artifact is unsigned. Keep the stable app installed.

Desktop uses the **MeshCore-XCAN-19Preview4** data folder. Android uses **org.canadaverse.meshcore.xcan.preview19**. The desktop profile is separate from earlier desktop previews. The signed Android APK updates the 1.9 preview in place. Both keep stable app data separate. A Bluetooth companion can usually serve only one client at a time. Disconnect the other client before connecting here.

## Changes in Preview 4

- **Windows Bluetooth** follows the session for the radio’s serial service. If Windows briefly shows the device as disconnected while that session is still active, XCAN pauses new writes and checks that the same subscription is receiving notifications. A closed session or failed check triggers normal recovery. XCAN never resends an interrupted command.
- **Recovery** starts one second after an unexpected Bluetooth loss on Windows. XCAN still verifies the device identity before syncing and checks a full contact list for removals. The log distinguishes device, session and subscription failures using a local connection number.
- **Retest** with your saved pairing. Leave the app listening for at least 30 minutes. Open previously received Public and hashtag messages, verify the reception map and timeline, and play their recorded arrivals. Check for unexpected interruptions separately from deliberate restarts. Report elapsed times and the failure category without sharing raw logs.

## Changes in Preview 3

- **Bluetooth on Windows** checks a brief disconnect signal against the same active notification subscription. Writes wait during the check. If the subscription is gone, XCAN follows the normal reconnect process. The log now distinguishes lost sessions, failed writes and failed notification checks.
- **Clock repair** checks the current offset before offering a restart on supported T1000-E firmware. For a small lead, choose **Radio → Review clock fix → Restart and sync**. If a recent contact time is ahead, XCAN can wait up to 61 seconds after confirmation. You can cancel the countdown. The app checks the radio and contacts again before restarting and verifies the result after reconnecting.
- **Contact updates** can request just the changes after a complete read of a full contact list. Reconnecting or choosing **Re-sync** still checks the full list at capacity.
- **Chats** prepares the saved conversation when a radio finishes syncing on Home, without marking it read. Switching channels reuses message rows and skips controls for absent reception data.

## Changes in Preview 2

- Select a Public or hashtag message that has local packet evidence. For older messages the reception panel can request a short interval from the regional Beacon archive. The app checks packet identity, time and channel before accepting a route. Some observers and older data may be unavailable.
- Chat lists reuse visible message layouts. Desktop backgrounds reuse the static artwork and reduce redraws while reading. Full-map trail timing remains unchanged.
- Repeater Studio clears password drafts after cancellation or dismissal. Compact Bluetooth and Wi-Fi controls fit smaller windows.
- CartoMini draws observed hops from flood paths. Directed packets can include planned hops, so those no longer appear as observed links. GPX export handles invalid control characters in names.

## What to try

1. **Home** shows unread conversations, mentions, quick replies, local activity, regional changes and radio status. The battery estimate needs at least 30 minutes of readings and a drop of three percentage points. Charging or switching radios resets the estimate.
2. **Chats** adds saved messages, mentions, thread navigation, quick replies and emoji. A local thread can infer replies from mentions when the radio protocol has no reply ID. Check the sender and context. Bookmarks and reply associations stay on this device unless exported.
3. **Mesh insights** explains local signal rankings, relay activity, the busiest hour and changes between two 24-hour periods. A relayed signal measures the final hop. Recording gaps and movement can change the results.
4. **CartoMini** can follow the regional feed or your radio. Try named views, trails, terrain and satellite backgrounds, day/night shading, filters and a replay scrubber. Regional history depends on feed availability. Channel filters and seven-day playback use local RX data. Save offline map areas before leaving coverage. Live feeds and uncached maps need internet access.
5. **Repeater Studio** brings managed repeaters, notes, configuration snapshots and maintenance tools together. Review proposed changes before applying them. Remote commands still need the appropriate access on the repeater.
6. **Field mode** lives in Coverage. Choose a fixed position or device GPS, record readings and optionally enable signal tones. Android can keep the GPS survey active with a visible notification when permission is granted. Stop recording when finished. Save a survey to compare it later. Export temporary note pins before switching radios or closing the app. CSV and GPX contain real positions.
7. **Share cards** save a PNG from a reception, station or coverage survey. Names, message content and locations start hidden. Review the preview, region and time before sharing.
8. **Radio profiles** support distinct labels, connection choices and an encrypted transfer file in Settings. Disconnect first. Choose a unique passphrase of at least 12 characters. The file includes private messages, channel keys, contacts, sender blocks, saved replies, bookmarks, RX history and selected appearance preferences for one radio. Keep the file private. Only open your own trusted exports. The limit is 64 MiB. Importing over an existing profile replaces its local history. Export that profile first. Pairings, login credentials, device identity keys, maps, surveys and maintenance records stay on the original device. Import does not write to a companion.

## Interface and performance

Try the larger reception map and collapsible timeline on narrow and wide screens. Check Standard and Advanced settings, keyboard navigation, touch gestures and reduced motion. Saved messages and mentions load in pages. Search waits until typing pauses. Replay filtering runs in the background and discards superseded results. SQLite can refresh query statistics at shutdown. Settings can save a diagnostic summary without message text, raw logs or location data.

Report the platform, steps to reproduce, expected outcome and observed behaviour. Remove identifying details from screenshots. Never attach a profile, radio backup, credentials or private logs to a public issue.
