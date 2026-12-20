# MeshCore-XCAN 1.5 Preview 3

This Windows x64 preview is based on the optimized 1.4 branch. The preview uses its own settings, database, cache, activation pipe and Start with Windows entry. It never imports an existing profile automatically.

## Preview 3 rendering

The Canadaverse horizon keeps its 24 fps motion target. Chat and map updates can reuse the last frame. The glow and particle positions adapt to the theme, window size and display scale. Hidden progress bars stop animating when their tasks finish.

To test, open Public and #ykf, select a message with a Beacon badge and compare two paths. Leave the comparison open as new reports arrive. Check that the selected path stays in place and that the background keeps moving. Minimize and restore the window, then switch between Still horizon and Canadaverse. Disconnect the companion in any other XCAN window before connecting it here.

## Try the glass interface

- Use the floating tab bar to move between pages. Press Ctrl+B to hide or restore tab labels. Status and Search are at the top.
- Narrow the window to try the single-pane layout. In Chats, open a conversation, then a message. Close Reception to get back to the thread. Tap the selected Chats tab again or use the back arrow to return to the list.
- Open Contacts and select a profile. The directory stays beside it on wider screens. Use the back arrow on smaller screens.
- The sliders button in the top right of Map hides or shows the tools. The map stays in place while you switch.
- Use Settings to try the light and dark themes, change the accent and adjust interface size. Under **Workspace → Appearance → Background** choose Canadaverse for the animated solar horizon, Still horizon to freeze it, or Glass waves for the original background. Ctrl+K also finds “animated background”. The horizon runs locally and respects Windows animation settings. Motion pauses when XCAN is inactive, minimized or hidden, and while Map or CoreScope is open.

## Explore reception

1. Open Chats and pick Public or a standard hashtag channel. A teal radio marks local captures. A blue Beacon icon counts distinct reporting stations. Select the message or its count to open Reception.
2. Select My radio or Beacon to filter reports. Select a timeline entry to highlight its path. Select a known repeater to see its profile. Use Radio details for signal measurements and raw path information.
3. Choose Compare paths when two or more reports are available. Change A or B to compare another pair. Look for the shared repeaters and the reported time difference. Clocks on different receivers can disagree. Unknown hops stay marked as gaps. Replay and terrain are available for suitable paths.
4. Open Map to explore nearby nodes, see live activity, check coverage or inspect paths. Use Layers to combine views. A map needs known coordinates. Background tiles require internet access or an existing tile cache.
5. Open a contact to see its most common route, typical signal and recent receptions. Choose Load Beacon for a regional lookup using the contact's public key.
6. Press Ctrl+K to search messages, contacts, channels and settings. Try Interface size, Compact layout and Advanced mode. Escape closes an open search or connection panel.

## Radio and data

Choose the status control at the top right to check the link, battery, clock and Beacon region. Disconnect any other client before connecting a physical radio. The preview shares the physical radio and its Windows pairing with other clients. Changing a radio setting affects that device. Compatible T1000-E firmware exposes the hardware buzzer control.

Beacon matching for Public and standard hashtag channels needs an exact RX capture and a corresponding regional report. Some older messages may only have local data. Private channels, direct messages and rooms stay outside Beacon matching.

Chat reading positions and selected messages are remembered during the current session. Drafts are stored in the preview profile. The profile under `%APPDATA%\MeshCore-XCAN-15Preview3` can contain messages, contacts and channel secrets. Keep it private.

## Build and checks

Run `./publish.ps1 -Runtimes win-x64` from a preview checkout with the .NET 10 SDK. The output is `dist/MeshCore-XCAN-1.5-Preview-3-x64.exe`. The preview build is unsigned.

```powershell
dotnet test tests/MeshCore.Tests -c Release
dotnet test tests/MC1.Core.Tests -c Release
dotnet run --project tests/MC1.Windows.Screens -c Release -- --check-performance
dotnet run --project tests/MC1.Windows.Screens -c Release --no-build -- ./artifacts/screens Dark workspace
dotnet run --project tests/MC1.Windows.Screens -c Release --no-build -- ./artifacts/screens Light workspace
```

The workspace checks use a simulated radio and synthetic conversations, with no external Beacon or tile requests. No real profiles are bundled.
