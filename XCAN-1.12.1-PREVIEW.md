# MeshCore-XCAN 1.12.1 Preview 3

A separate test build for Windows, macOS, Linux, Android and the F-Droid edition. It uses a new profile. Your regular install, history and update channel stay in place. Preview 3 also keeps its test data separate from earlier previews. Only one app should connect to the same companion at a time.

## Connect

* **Bluetooth** — Select the advertising companion and follow the system pairing prompt. Let setup finish before trying again. If another app owns the connection, disconnect there first. A temporary failure during setup can retry. A reported pairing refusal stops the reconnect loop. Check Bluetooth permissions and pairing in system settings before trying again. On Windows, an unconfirmed write times out after 12 seconds and the affected connection closes. Check the message status before sending again.
* **Wi-Fi** — Choose **TCP / Wi-Fi** and use the address and port (default 5000) of a companion or bridge that offers the MeshCore TCP service. TCP is unencrypted. Use it on a trusted network. Connecting a computer or phone to Wi-Fi alone does not create this service. The Android preview can use TCP without a Bluetooth adapter.
* **Android** — Use a complete, signed preview APK. Do not remove an existing installation to test this version. If Android refuses the package, note the installer message, Android version and file size. Keep your security settings enabled. Choose the signed APK from the **android-installable** or **fdroid-installable** preview artifact. The builds use disposable test certificates, so keep the same download when sharing test results. Unsigned build artifacts are for inspection only. The source-built F-Droid preview has its own app ID. It is separate from the published repository and from the regular preview.

## Exchange pictures

Open **Tools → SSTV**. Join **#sstv** if prompted. Do not rename another channel or replace a saved key. XCAN verifies the channel before sending.

### Public #sstv

1. Choose **Local mesh** and the same region on both ends, or choose **Nearby** for a zero-hop transmission. XCAN starts on Local mesh. When comparing with another app, check its selected route first.
2. Choose a picture. **Recovery** can use any sufficient combination of distinct packets. Classic can request specific missing packets. A small preview can arrive before the full picture if its own packets make it through.
3. To answer requests automatically, select **Auto-repair for 20 minutes** for this picture and confirm the send. Leave the sender connected. **Stop auto-repair** revokes permission.
4. If the picture stalls, the receiver shows useful packets, how many are missing and the last reception. Open the details to check the route. When the channel is quiet, tap **Request missing** once to send one public request on the displayed route. Listening alone never sends a request.
5. If the matching sender hears the request, it can return up to 12 packets without another prompt. Requests are spaced by at least 30 seconds and limited to four rounds. Unknown or mixed routes stay receive-only. If the sender is offline, the window has expired, or the original broadcast used older software, ask for a fresh broadcast.

Sending all packets does not prove anyone received a public broadcast. The receiver checks the full image before showing it as complete. You cannot turn an old incomplete transfer into a new auto-repair session.

### One-to-one

1. Both operators select **One-to-one**, the same region and **Short · S4** (the default) or **Binary · S5**. Short needs companion protocol 8 or newer. Binary and public pictures require protocol 11 or newer.
2. Leave one additional empty channel slot on each companion. The receiver taps **Receive privately** first. The sender chooses a picture and taps **Offer privately**.
3. Discovery on #sstv is public. Compare the displayed code with the intended station over a trusted channel before accepting. The picture travels in an encrypted one-to-one exchange using regional flooding.
4. Leave the transfer open while waiting for replies. A lost response can cause a short pause and a bounded retry. Check the progress and wait timer. If retries run out, start a new exchange. If the link drops, the last packet count helps identify the interruption. A fresh session needs both operators’ approval. A private draft stays private when you switch screens. Save received private pictures before disconnecting.

If the link drops while XCAN is using a temporary channel, let it reconnect. For up to 20 minutes, that automatic reconnect can remove only the unchanged temporary slot XCAN created on that same companion. XCAN checks the channel list and reads the slot again before clearing it. If the app restarted, the slot changed, or the check failed, review the slot yourself. A reconnect never restarts a private exchange. Diagnostic frame logs record the direction, command number and size without the frame contents.

## Compatibility checks

The public format remains MCB/1 Classic or Recovery. Optional type 7 carries a thumbnail. Type 8 is a 36-byte public repair request with a versioned body, picture ID, size, format, description flag, missing count, Classic bitmap, request nonce, route tag and checksum. It carries no picture text or contact list. It provides no proof of identity. A reply requires an existing, unexpired sender opt-in for that picture and route. Legacy receivers can ignore both extensions.

See [synthetic requests](tests/MC1.Core.Tests/broadcast-repair-vectors.json), [loss and repair tests](tests/MC1.Core.Tests/SstvRepairTests.cs) and [private session tests](tests/MC1.Core.Tests/PrivatePictureTests.cs). The automated checks use simulated companions. Range, congestion and the reliability of a particular radio link still need field testing.
