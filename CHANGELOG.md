# Changelog

All notable changes to Live Photo Show Basic are documented in this file.

## [0.2.0] - 2026-12-28

### Added

- **Raspberry Pi / Linux** (`linux/`, first release): Python player with the same settings file, blocking check,
  photo selection, validation, orientation and transitions as Windows; JPEG only (HEIC/HEIF is refused on the
  Raspberry Pi until it is shown to work).
  - Raspberry Pi: own Wi-Fi network for the camera (hostapd, USB adapter such as the TP-Link Archer T2U Plus, falls
    back to the built-in Wi-Fi at 2.4 GHz), built-in DHCP (dnsmasq) and FTP server; settings file on the SD card's
    boot partition, errors shown on the screen, checked again by itself when the file is saved.
  - Settings page in the browser (`http://192.168.50.1` on the Pi's Wi-Fi, or the Pi's home address), password =
    the Wi-Fi password or `[Web] password`: Check, Save (never saves a file with errors, keeps the previous file),
    Defaults, Reload. The logo is the icon of the browser tab and of a home-screen shortcut.
    If `[Web] port` (80) is used by another program, the next free port is used and the start screen shows it.
    **Restart** button (the start screen appears again); **Undo changes** (was Reload) is active only after a change.
    QR codes on the start screen open the page: one for phones on the Pi's Wi-Fi, one for phones on the home network
    (the start screen lists the Pi's addresses on all its networks).
    On phones the page fits the visible screen: the buttons are never hidden under the browser bar or cut off.
  - Start screen with the Wi-Fi and FTP passwords and the settings page address; GPU drawing on KMS/DRM (OpenGL ES).
  - `[Second Wi-Fi]` for the Pi's other Wi-Fi adapter (built-in Wi-Fi next to the USB adapter): `off` (left to
    Raspberry Pi OS), `client` (joins a home or venue Wi-Fi through NetworkManager, e.g. to reach a NAS) or
    `access_point` (a second camera network at 2.4 GHz, 192.168.51.x, with its own DHCP range).
  - Only one copy of the player runs at a time (lock file `/run/lock/lps-basic.lock`): a copy started by hand while
    the service runs stops with a message instead of fighting for the screen and the FTP port.
  - Mouse pointer hidden on the Raspberry Pi (`hide_cursor = true`) also with `fullscreen = false`.
  - `setup-pi.sh`: installation on Raspberry Pi OS Lite, Archer T2U Plus driver (morrownr/8821au), start at power-on.
  - Release archive `LPS-Basic-<version>-linux.tar.gz`; tests on GitHub with the packages of Debian 12 and 13.
- **Windows**: the same settings page in the browser (`[Web]` section; its password is created at the first start and
  shown on the start screen), with the QR code on the start screen; Save and Restart start the program again.
- **Windows and Raspberry Pi / Linux**:
  - Settings sections renamed: `[FTP]` is now `[FTP server]`, `[DHCP]` is now `[DHCP server]` (files with the old
    names still work). `[Source]` explains the three ways to receive the photos.
  - `[FTP server] max_connections` (default 8): how many FTP clients may be connected to the built-in FTP server at the
    same time; further connections get "421 Too many connections" and appear on the start screen.
  - Photos from an FTP server on another device, for example a NAS: `[Source] folder = ftp://192.168.1.10/photos`
    with `remote_user` and `remote_password`. Only the newest new photo is downloaded (complete and valid) into a
    local cache folder; MLSD or LIST listings; sub-folders with `include_subfolders` (NAS recycle bins skipped).
- **All start screens** (Windows, Raspberry Pi / Linux, Android): the logo at the top, an empty line between the text
  lines, the contact address info@andreavivoda.com at the bottom; "DHCP server:" and "Password:" labels.
- **Windows**: the check against a second copy now comes first (before the settings file is updated or checked)
  and also covers copies started by other Windows users on the same PC.
- **Windows**: a settings file written by an older version is brought up to date at the first start (new settings
  and comments, all values kept, old file kept as `lps-basic.ini.previous`); a file without `[Web] password` gets
  one, so the settings page in the browser works after an update too.
- Phase B scope (`docs/PHASE-B-SCOPE.md`): Raspberry Pi first, Linux, then macOS in Swift.

## [0.1.0] - 2026-12-28

First field-test release, Basic edition, open source under the MIT License.

### Added

- **Windows** (`windows/`): full-screen player built with the C# compiler included in Windows.
  - Shows the newest completely received JPEG/HEIC photo; stability check, JPEG/HEIC structure validation,
    "newest valid wins" without backlog.
  - EXIF orientation, `screen_rotation`, `match_screen_orientation`, monitor choice, scaling to screen resolution.
  - Transitions CUT, FADE, SLIDE_LEFT, SLIDE_RIGHT, SLIDE_UP, SLIDE_DOWN, RANDOM.
  - Built-in FTP server (passive and active mode, uploads renamed only when complete) and DHCP server (only on an
    adapter with a fixed address); each `builtin` or `external` in `[Services]`. Default: built-in FTP, DHCP from
    the router (`dhcp_server = external`), FTP on every address of the PC (`server_address` empty).
  - Start screen with the camera FTP settings, service states and recent events.
  - `setup-network.ps1`: firewall rule, fixed adapter address.
  - Blocking check of `lps-basic.ini` at start (errors with line numbers and "did you mean" suggestions, window with
    Open / Exit, automatic start once the file is saved correctly); runtime problems before the first photo are
    retried and reported after `startup_timeout_seconds` with Keep waiting / Exit.
- **Android** (`app/`): player for Android 10+ reading `DCIM/CameraPort` (Camera Port FTP app) through MediaStore,
  same display logic and transitions, phone address on the start screen, settings editor (long-press) that refuses
  to save a file with errors; a wrong file found at start stops playback and opens the editor.
- Logo and icons for Windows and Android; step-by-step user guides for both platforms
  (`docs/WINDOWS-USER-GUIDE.md`, `docs/ANDROID-USER-GUIDE.md`).
