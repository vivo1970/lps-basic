# Live Photo Show Basic

**The presentation Receiver of your live shooting: the camera sends each photo over Wi-Fi, Live Photo Show Basic receive andh shows the newest one on a screen.**

| | |
|---|---|
| Name | **Live Photo Show** |
| Acronym | **LPS**: used in folder and file names (`LPS-Basic.exe`, `lps-basic.ini`, `Pictures\LPS-Basic`) and where the full name does not fit (the label under the Android icon) |
| Edition | **Basic** (free, open source) |
| Release | **1.0.0** (Android, Windows, Raspberry Pi / Linux; Live Photo Show Manager for Windows and Linux) |

<img src="assets/LPS%20logo%20quadro%20256.png" width="96" alt="Live Photo Show Basic logo">

Live Photo Show (LPS) Basic is a free, open-source application for photographers and events. While you shoot, the camera uploads
each photo by FTP; Live Photo Show Basic picks the newest **completely received** photo and shows it on a monitor, projector, PC, tablet or phone screen:

- never a half-received or corrupt photo (stability check plus JPEG/HEIC structure validation);
- always the newest photo: after a burst it jumps to the last one, no backlog;
- upright according to the camera's orientation data, fitted to the screen with its original proportions;
- transitions CUT, FADE, SLIDE_LEFT, SLIDE_RIGHT, SLIDE_UP, SLIDE_DOWN or RANDOM;
- every setting in one commented text file, `lps-basic.ini`;
- no Internet connection, no account; a small settings page in the browser of your phone (Windows and Raspberry Pi,
  protected by a password, opened with the QR code of the start screen).

**Screen:** at least **720 pixels on the short side** (1280 x 720 or larger, or 720 x 1280 turned). Live Photo Show
Basic is made to show photos: a smaller screen is of no use for a photo show. The start screen (logo, text and the
coloured QR code cards: Wi-Fi, LPS Send, Settings) is laid out in proportion to the short side of the screen, so it
looks the same from 1280 x 720 up to 4K, also turned; on a smaller screen it still runs, with a notice. A PC screen
(Windows) is seen from nearer than a TV: text and QR codes a quarter smaller there; a phone (Android) is read in the
hand: text half again as large, QR codes a quarter smaller. The QR cards form two blocks (Wi-Fi and LPS Send, and
Settings) that also drift sideways, from the middle apart, against burn-in (Raspberry Pi and Windows).

## Platforms

| Platform | Network for the camera | Status | Guide |
| --- | --- | --- | --- |
| Windows 10 / 11 | External Wi-Fi router or access point; Live Photo Show Basic runs the FTP server (and, if needed, a DHCP server) itself | 1.0 | [docs/WINDOWS-USER-GUIDE.md](docs/WINDOWS-USER-GUIDE.md) |
| Android 5+ | Phone hotspot ("Router Wi-Fi") or Wi-Fi network; built-in FTP server (or the Camera Port FTP app, or a NAS) | 1.0 | [docs/ANDROID-USER-GUIDE.md](docs/ANDROID-USER-GUIDE.md) |
| Raspberry Pi 3B and later | Its own Wi-Fi network (USB adapter such as the TP-Link Archer T2U Plus), built-in DHCP and FTP; JPEG only | 1.0 | [docs/RASPBERRY-PI-USER-GUIDE.md](docs/RASPBERRY-PI-USER-GUIDE.md) |
| macOS, Linux (Ubuntu Studio) | | planned ([Phase B](docs/PHASE-B-SCOPE.md)) | |

Ready-made files for Windows, Android and the Raspberry Pi: see [Download](#download).

**Live Photo Show Manager** (Windows and Linux PC): finds all Live Photo Show devices on the network (Basic on every
platform, and Send), shows their state (settings problems, photos, free space, battery) and copies the settings you
choose from one device to the others, also to devices of another kind, with one page password for all of them. Guide:
[docs/MANAGER-USER-GUIDE.md](docs/MANAGER-USER-GUIDE.md).

## Quick start (Windows)

1. Connect a Wi-Fi Router (using its external DHCP server*) to the PC (better by cable).
2. Run `LPS-Basic-<version>-windows-setup.exe`: a guided installation that asks for confirmation at each step and
   adds the firewall rule; nothing to type.
3. Start **Live Photo Show Basic** from the Start menu.
4. In the camera's FTP profile enter the server address, port, user and password shown on the Live Photo Show Basic screen.
5. Shoot: every new photo appears on the screen. **Esc** quits.

\* If there is no DHCP server on your network (for example an access point with its DHCP off), enable the DHCP server
inside Live Photo Show Basic (`dhcp_server = builtin`, with a fixed PC address): see Setup B in the guide.

Step by step instructions in the [Windows guide](docs/WINDOWS-USER-GUIDE.md).

## Quick start (Android)

Install the APK, connect camera and phone to the same Wi-Fi (or the camera to the phone's hotspot) and open
**LPS Basic**: its built-in FTP server receives the photos; enter the address, port, user and password shown on the
start screen in the camera's FTP profile. An FTP server app such as
[Camera Port](https://play.google.com/store/apps/details?id=com.mbjztech.cameraport) or a NAS can be used instead.
Step-by-step instructions in the [Android guide](docs/ANDROID-USER-GUIDE.md#how-to-use).

## Download

Ready-made files are on the [Releases](../../releases) page: `LPS-Basic-<version>-windows-setup.exe` (installer),
`LPS-Basic-<version>-windows.zip` (the same program without installation), `LPS-Basic-<version>-android.apk` and `LPS-Basic-<version>-linux.tar.gz` (Raspberry Pi);
Live Photo Show Manager as `LPS-Manager-<version>-windows.zip` and `LPS-Manager-<version>-linux.tar.gz`; each with a `.sha256`
checksum. They are built from this repository by GitHub
Actions (`.github/workflows/release.yml`).

The Android APK is signed with the release key of Andrea Vivoda; certificate SHA-256 fingerprint:
`50:4D:92:CF:91:28:05:0B:8B:1E:13:69:4C:E4:56:2C:9E:F5:2D:25:68:4E:9E:09:E8:A5:D2:F3:22:61:1E:88`
(check with `apksigner verify --print-certs`). Android application id: `com.andreavivoda.lps.basic`.
An APK built by yourself has another signature: uninstall it before installing a release APK (the settings file is
removed with it). Test builds made before 0.1.0 (id `local.lpsbasic.poc`) are a separate app: uninstall them.

## Build from source

- **Windows:** `windows\build.ps1` (add `-Test` for the automated checks). Uses only the C# compiler included in
  Windows; output `windows\dist\`. Installer: `windows\build-installer.ps1` (needs
  [Inno Setup 6](https://jrsoftware.org/isinfo.php)), output `windows\dist\LPS-Basic-<version>-windows-setup.exe`.
- **Android:** JDK 17 and Android SDK (platform 36, build tools 36.0.0); then `.\gradlew.bat :app:assembleDebug`;
  output `app/build/outputs/apk/debug/app-debug.apk` (a test build: it installs next to the real app as
  "LPS Basic test", with its own settings). Host-side logic checks, including the FTP server and client:
  `scripts\run-host-checks.ps1`.
- **Raspberry Pi / Linux:** Python 3.11+ with pygame, Pillow, pyftpdlib; tests `python3 -m unittest discover -s tests -t .`
  in `linux/`; release archive `linux/package.sh`. See [linux/README.md](linux/README.md).
- **Signed Android release:** set `LPS_KEYSTORE_FILE`, `LPS_KEYSTORE_PASSWORD`, `LPS_KEY_ALIAS`, `LPS_KEY_PASSWORD` and run
  `assembleRelease`; without them the release APK is unsigned. The release key is not part of the repository.
- **Icons:** `scripts\make-icons.ps1` builds the Windows and Android icons from `assets/LPS logo quadro 256.png`.

## Source layout

- `windows/` - Windows player (WPF, .NET Framework 4.8) with FTP and DHCP servers, tests, setup script.
- `app/` - Android player (Kotlin, native Views); `app/src/test` holds host-side logic checks.
- `linux/` - Raspberry Pi / Linux player (Python: pygame, Pillow, pyftpdlib), Wi-Fi access point service, installer, tests.
- `docs/` - user guides and scope documents per platform; `docs/legal/` - privacy, terms, disclaimer, third-party notices.
- `assets/` - logo; `scripts/` - icon generator and host-side check runner.

## Development and acknowledgements

Live Photo Show Basic was conceived, designed and directed by Andrea Vivoda.

The software was developed with the assistance of artificial intelligence tools, including:

- Anthropic Claude — software development, architecture, debugging, testing and distribution.
- OpenAI Codex — software development, feature implementation and code analysis.

Project direction, design decisions, functional validation and release approval remain under the responsibility of
Andrea Vivoda.

## Documentation, support and legal information

- [Windows guide](docs/WINDOWS-USER-GUIDE.md) and [scope](docs/WINDOWS-V01-SCOPE.md)
- [Android guide](docs/ANDROID-USER-GUIDE.md) and [scope](docs/ANDROID-V01-SCOPE.md)
- [Raspberry Pi guide](docs/RASPBERRY-PI-USER-GUIDE.md) and [Phase B scope](docs/PHASE-B-SCOPE.md) (macOS, Raspberry Pi, Linux)
- [Changelog](CHANGELOG.md)
- [Support](SUPPORT.md) · [Security](SECURITY.md) · [Privacy](docs/legal/PRIVACY.md) · [Terms of use](docs/legal/TERMS.md)
- [Disclaimer](docs/legal/DISCLAIMER.md) · [Third-party notices](docs/legal/LICENSE-NOTICE.md)

Live Photo Show Basic is distributed under the [MIT License](LICENSE). Copyright (c) 2026 Andrea Vivoda.
