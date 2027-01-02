# MeshCore-XCAN 1.12.1 for Linux and Mac

These community builds include the .NET runtime, a matching source archive and licences. They use the same Home, chat, Beacon, reception map and route timeline as the Windows edition. The first launch asks for your Canadian region. To explore without a radio, select **Demo** in the connection dialog.

Upgrading from earlier public versions uses the existing public profile. Quit the app before replacing it. Test previews keep separate profiles. Select a message and choose **Replay** to follow its recorded arrivals. Use **Map → Coverage → Heard & Reach** to save a survey on this device or match a timestamped GPX file to your RX log.

## Linux updates

After installing 1.12.1, open **Settings → About → Updates** to check for new releases. Choose **Download** and then **Show download**. XCAN checks the package against the GitHub release and its SHA-256 file. Quit XCAN and install the downloaded package as described below.

## Mac

Open **Apple menu → About This Mac**. Choose the ZIP for your processor. Both downloads below are the current public 1.12.1 builds and require macOS 14 or later.

| About This Mac | Download | Checksum |
| --- | --- | --- |
| Apple M-series chip | [Apple silicon · ARM64](https://github.com/n30nex/Meshcore-X/releases/download/1.12.1/MeshCore-XCAN-1.12.1-osx-arm64.zip) | [SHA-256](https://github.com/n30nex/Meshcore-X/releases/download/1.12.1/MeshCore-XCAN-1.12.1-osx-arm64.zip.sha256) |
| Intel processor | [Intel · x64](https://github.com/n30nex/Meshcore-X/releases/download/1.12.1/MeshCore-XCAN-1.12.1-osx-x64.zip) | [SHA-256](https://github.com/n30nex/Meshcore-X/releases/download/1.12.1/MeshCore-XCAN-1.12.1-osx-x64.zip.sha256) |

Extract the ZIP and drag **MeshCore-XCAN.app** into Applications. Keep the app bundle intact. GitHub also lists identical unversioned ZIPs for the updater.

These builds have a local ad hoc signature only. Apple has not notarized them. Check the ZIP against its SHA-256 file before opening it. If Gatekeeper blocks the app, follow [Apple’s guidance on opening apps](https://support.apple.com/guide/mac-help/open-a-mac-app-from-an-unknown-developer-mh40616/mac). Keep system security enabled.

## Linux

[Download Linux 1.12.1](https://github.com/n30nex/Meshcore-X/releases/tag/1.12.1).

Choose **linux-x64** for an Intel or AMD desktop or **linux-arm64** for 64-bit ARM. Use a glibc desktop with X11 or XWayland. The test environment is Ubuntu 24.04.

- **Debian or Ubuntu** — Open the matching `.deb` with your package installer or run `sudo apt install ./MeshCore-XCAN-linux-x64.deb` in the download folder, substituting the arm64 file if needed. Launch MeshCore-XCAN from the applications menu or run `meshcore-xcan`.
- **Portable** — Extract the `.tar.gz`, open the extracted folder and run `./MeshCore-XCAN` as your normal user. Keep the native libraries and Bluetooth helper beside it. See the Debian package metadata for runtime libraries.
- **Bluetooth** uses BlueZ and the system Python package `python3-bleak` (0.21 or newer). On Ubuntu 24.04, install both with `sudo apt install bluez python3-bleak`. USB, Wi-Fi and Demo work independently.
- **USB** needs read and write access to the selected serial device. Check your distribution’s serial group (often `dialout`) if access is denied. Sign out and back in after a group change. Avoid running the app as root.

## Connect a radio

Native builds have automated startup and simulated Bluetooth checks. Hardware pairing, reconnect and USB still need field testing on Mac and Linux. Keep your previous install and back up your profile before upgrading.

Choose the connection that matches your companion firmware. For USB use a data cable and pick the radio’s serial port. For Wi-Fi enter its address and port. For Bluetooth turn on the radio, disconnect other clients, allow Bluetooth access, scan and select your radio. Enter its PIN in the system prompt. If needed, pair in Linux Bluetooth settings first. Pairing management belongs to the operating system.

Choose **Remember password on this device** at sign-in to keep a repeater or room login. On Mac, allow access to your login Keychain when prompted. On Linux this needs an unlocked Secret Service keyring and `/usr/bin/secret-tool` from the `libsecret-tools` package on Debian or Ubuntu. Without a usable keyring, XCAN keeps the password only until you quit. Use **Forget** to remove a login.

Closing the main window quits the app. Windows startup, tray, taskbar and lock-screen features are unavailable. Profiles are local to your account, usually under `~/Library/Application Support/MeshCore-XCAN` on Mac or `~/.config/MeshCore-XCAN` on Linux. Treat saved chats, keys, RX logs and backups as private. See XCAN.md for Beacon privacy and feature details. Its Windows installation instructions apply only to Windows.

To remove the app, quit the app and delete the extracted folder or Mac app, or remove the Debian package with `sudo apt remove meshcore-xcan`. Your profile stays in place.

## Build and verify

Use a clean Git checkout with .NET 10, Python 3 and the native build tools for the target computer. Mac builds require Xcode command line tools. Debian packages use dpkg-deb. Run `python3 packaging/unix/package.py linux-x64`, substituting the matching runtime above. Packages and checksums go to `dist/`. Use a fresh build directory for each run.

Check a download with `shasum -a 256 -c MeshCore-XCAN-osx-arm64.zip.sha256` on macOS or `sha256sum -c MeshCore-XCAN-linux-x64.deb.sha256` on Linux, substituting the file you chose. The checksum and download should be in the same directory.
