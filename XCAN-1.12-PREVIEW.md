# MeshCore-XCAN 1.12 Preview 1

This branch packages a test version for Windows x64, Linux x64 and ARM64, both Mac architectures and both Android editions. Stable downloads and update channels stay on 1.11.3. Clean builds contain no user history.

## Try the preview

1. Use a fresh folder for the desktop package. Windows, Mac and Linux use the MeshCore-XCAN-112Preview1 data folder. On Android the GitHub preview ends in .p112p1 and the F-Droid edition ends in .fdroid.p112p1. Both need a preview signature to install. Automated builds export unsigned APKs and use a temporary signature in the emulator.
2. For a clean install, use the encrypted profile export in your current app if you want to move history. Verify the imported data before making any changes to the source. Keep private exports out of bug reports.
3. Open Home with unread conversations. Catch up puts mentions first, followed by direct messages and other chats. Recent switches back to the usual list. Choose a chat, read to the end and use Next unread. Muted chats stay out of the queue and the combined count.
4. Open a channel packet. Check the local reception count, Beacon stations and check time. Expand a path to follow individual arrivals or replay the packet. A missing radio capture is labelled separately.
5. Try French in Settings. Check setup, chat navigation, reception, notifications and the transfer prompts at phone width.
6. Export a test profile. Check the estimated file size and contents. If the complete history is too large, check the size without RX logs. Local records stay intact. Importing into an existing profile still requires confirmation.

## Build and verification

Set XcanPatchPreview=true for the isolated build. Directory.Build.props supplies the shared version, profile and Android package names. Standard release flags cannot be combined with the preview. Run the core, protocol and screen checks with the same preview flag as the packages. The F-Droid workflow compiles the pinned runtime components from source and tests a separate APK. A preview never writes to a repository feed.

The 1.11.4 recovery and unread fixes are included here. Forget clears the selected radio’s local data, including quick replies and saved per-radio preferences. Import can recover a backup after an older version left quick replies behind. Only exercise Forget against disposable profiles with a verified backup.
