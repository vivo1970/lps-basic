# Live Photo Show Basic - Phase B scope and decisions

Status: in progress. Phase A (Android, Windows) was released as 0.1.0; 0.2.0 added the Raspberry Pi edition; 0.3.0 adds the built-in FTP server on Android and "Delete photos"; 0.3.1 adds the Windows installer, Export / Import of the settings, the moving start screen and the automatic Wi-Fi channel on the Pi; 0.3.2 sets the defaults (Android: Camera Port); 0.3.3 adds the QR code cards on the start screen (Wi-Fi, LPS Send, Settings) and the 720-pixel minimum screen; 0.3.4 makes the settings page a form on the Raspberry Pi, Linux and Windows (Android follows).

## Phase B platforms

| Platform | Code base | Network for the camera | Photo formats |
|---|---|---|---|
| **Raspberry Pi 3B** (first) | `linux/` - Python | Built-in Wi-Fi access point (USB adapter), built-in DHCP and FTP | JPEG only |
| Linux (Ubuntu Studio) | `linux/` - same code as the Pi | Like Windows: external access point or router, built-in FTP | JPEG only (HEIC later, see below) |
| macOS | `macos/` - Swift, native | Like Windows: external access point or router, built-in FTP | JPEG and **HEIC/HEIF (essential)**, decoded by macOS (ImageIO) |

Decisions already taken:

- Two code bases: macOS native in Swift; Raspberry Pi and Linux share one Python program.
- The Python program is written so that it can also run on Windows. After the field test on the Pi it is compared
  with the current Windows app; if it holds up, Windows moves to it and the desktop apps become one.
- Android stays in Kotlin.
- On every platform: the same `lps-basic.ini` (sections, names, values), the same blocking check with line numbers
  and "did you mean" suggestions, the same transitions and the same rules for choosing and validating photos
  (see [WINDOWS-V01-SCOPE.md](WINDOWS-V01-SCOPE.md)). No NTP.

## Raspberry Pi - what the first release does

A Raspberry Pi connected to a screen or projector by HDMI becomes a self-contained box: it switches on, creates its
own Wi-Fi network, the camera joins it and uploads by FTP, the newest photo appears full screen. No router, no PC,
no Internet.

- **Hardware:** Raspberry Pi 3B (3B+, 4 and 5 should work too), 2.5 A power supply (3 A for Pi 4/5), HDMI screen.
  Wi-Fi access point on the **TP-Link Archer T2U Plus** (USB, external antenna, 2.4 or 5 GHz); the Pi's built-in
  Wi-Fi (short range; 2.4 GHz only on the Pi 3B, also 5 GHz on the 3B+, 4 and 5 - tested on a 3B+) is the fallback
  when no adapter is plugged in.
- **System:** Raspberry Pi OS Lite 64-bit (no desktop). The program starts by itself at power-on and shows the
  photos directly on the HDMI output.
- **Formats:** JPEG only. HEIC/HEIF is not offered on the Pi until it is shown to work fast enough on real files:
  `heic`, `heif` or `hif` in `extensions` is a blocking error on the Pi.
- **Display:** full screen on HDMI, EXIF orientation, `screen_rotation`, `match_screen_orientation`, background
  colour, optional start image, status text; transitions CUT, FADE, SLIDE_*, RANDOM. Large JPEGs are decoded
  directly at reduced size (JPEG scaling 1/2, 1/4, 1/8), which is what makes a Pi 3B fast enough.
- **Services (`[Services]`):**
  - `ap_wifi = builtin`: the Pi creates the Wi-Fi network (name, password, band, channel, country from
    `[AccessPoint]`) with a fixed address, default `192.168.50.1`;
  - `dhcp_server = builtin`: the Pi gives the addresses to the camera on that network;
  - `ftp_server = builtin`: one user, plain FTP, passive mode, uploads stored under a temporary name and renamed
    when complete;
  - each can be `external` instead, for example when the Pi is plugged into an existing network.
- **Settings file:** `lps-basic.ini` on the SD card's boot partition (`/boot/firmware/lps-basic.ini`). That
  partition opens on any Windows or Mac PC, so the settings can be changed by putting the SD card into a PC; SSH
  works too.
- **Settings errors:** the screen lists them with line numbers and the path of the file. Nothing starts until the
  file is corrected; the program checks the file again by itself when it changes (no restart needed).
- **Startup problems** (adapter missing, FTP port busy, ...): retried, then listed on screen after
  `startup_timeout_seconds`.
- **Installation:** one script, `setup-pi.sh`, run once on a fresh Raspberry Pi OS Lite with Internet: installs the
  system packages, builds the Archer T2U Plus driver when the adapter is found, installs the program and the
  start-at-boot services, turns off screen blanking. The release asset is `LPS-Basic-<version>-linux.tar.gz`.
- **Guide:** `docs/RASPBERRY-PI-USER-GUIDE.md`, step by step like the Windows guide (prepare the SD card, install,
  settings, camera FTP profile, connect, troubleshooting).

## New settings (Linux only)

```ini
[Services]
ap_wifi = builtin          ; builtin = the Pi creates the Wi-Fi network; external = existing network

[AccessPoint]
interface = auto           ; auto = USB adapter if present, otherwise the built-in Wi-Fi; or wlan0, wlan1
ssid = LPS-Basic
password = (8-63 characters, required)
band = 5                   ; 5 or 2.4 (the built-in Wi-Fi of the Pi 3B: 2.4 only)
channel = 36               ; 5 GHz: 36, 40, 44, 48 (no radar/DFS channels); 2.4 GHz: 1-13
country = IT               ; two-letter country code, required by Wi-Fi rules
```

`[Network] server_address` defaults to `192.168.50.1` when `ap_wifi = builtin`. Windows keeps refusing
`ap_wifi = builtin`; Android keeps requiring `external` for all three services.

## Technology

- Python 3 as shipped by Raspberry Pi OS, with packages from the system repository only (no pip): pygame (SDL2,
  draws directly on the screen without a desktop), Pillow (JPEG decoding at reduced size, EXIF), pyftpdlib (FTP).
- Access point and DHCP: hostapd and dnsmasq, configured from `lps-basic.ini` at every boot by a small root
  service, before the program starts. The program itself runs as a normal user, allowed to use FTP port 21.
- Archer T2U Plus (Realtek RTL8821AU): community driver morrownr/8821au, built with DKMS (rebuilt automatically
  after kernel updates). If a system update ever breaks it, the built-in Wi-Fi takes over (at 5 GHz where it has it).
- Tests: the ini check, photo selection and validation, FTP upload and the start screen run on GitHub (Ubuntu) on
  every release, like the Windows and Android checks.

## What the first release deliberately does not do

- HEIC/HEIF on the Pi (see above), ICC/colour management, HDR.
- Internet sharing through the Pi, several Wi-Fi networks, WPA3, radar (DFS) channels.
- A settings UI on the screen, persistent state between runs. (Added after the first Pi test: a settings page in
  the browser, `lps-basic-web`, password = the Wi-Fi password or `[Web] password`; it checks the file like the
  program and never saves a file with errors.)
- A ready-made SD card image (possible later; first the install script).

## Open points to measure on the real Pi

1. Time from upload complete to photo on screen, for 24 MP and larger JPEGs, and smoothness of FADE/SLIDE at
   1920x1080 on a Pi 3B.
2. Archer T2U Plus as access point: 5 GHz channel 36 with the camera, range, stability over hours, power draw.
3. Camera behaviour on 5 GHz: some cameras upload by FTP only on 2.4 GHz.
4. The Pi has no clock battery and no Internet in the field: log times are wrong; photo order uses the upload time
   as seen by the Pi, which is consistent.
5. HEIC decoding speed (libheif) on the Pi 3B: decides whether HEIC is ever enabled on the Pi.

## Order of work

1. `linux/`: ini check, photo selection/validation, display and transitions, built-in FTP; tests on GitHub; first
   runs on Ubuntu and in a window on Windows.
2. Raspberry Pi: `setup-pi.sh`, access point and DHCP services, Archer driver, start at boot; field test by the
   user.
3. Release job for `LPS-Basic-<version>-linux.tar.gz`, Raspberry Pi guide.
4. macOS (Swift).
