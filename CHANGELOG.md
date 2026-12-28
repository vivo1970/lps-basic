# Changelog

All notable changes to Live Photo Show Basic are documented in this file.

## [Unreleased]

### Added

- **Raspberry Pi / Linux** (`linux/`, in development): Python player with the same settings file, blocking check,
  photo selection, validation, orientation and transitions as Windows; JPEG only (HEIC/HEIF is refused on the
  Raspberry Pi until it is shown to work).
  - Raspberry Pi: own Wi-Fi network for the camera (hostapd, USB adapter such as the TP-Link Archer T2U Plus, falls
    back to the built-in Wi-Fi at 2.4 GHz), built-in DHCP (dnsmasq) and FTP server; settings file on the SD card's
    boot partition, errors shown on the screen, checked again by itself when the file is saved.
  - `setup-pi.sh`: installation on Raspberry Pi OS Lite, Archer T2U Plus driver (morrownr/8821au), start at power-on.
  - Release archive `LPS-Basic-<version>-linux.tar.gz`; tests on GitHub with the packages of Debian 12 and 13.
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
