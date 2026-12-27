# Live Photo Show Basic 0.1.0 for Windows - scope and decisions

Status: first field-test release.
The Android Basic edition in `app/` is a separate 0.1 port (see [ANDROID-V01-SCOPE.md](ANDROID-V01-SCOPE.md)).

## Why this exists

Version 0.1 proves the product in the field with the simplest thing that works: a Windows PC, a camera that uploads
by FTP, and a screen.

## What 0.1 does

- Polls a folder (the FTP server's upload folder) at a configurable interval.
- Picks the newest new-or-changed JPEG/HEIC/HEIF/HIF file, only when it is completely uploaded and valid.
- Shows it full screen, fitted with the original aspect ratio, EXIF orientation applied.
- Handles screen orientation: extra clockwise `screen_rotation` for a physically turned monitor, and optional
  `match_screen_orientation`.
- Transitions: CUT, FADE, SLIDE_LEFT, SLIDE_RIGHT, SLIDE_UP, SLIDE_DOWN, RANDOM.
- One editable text configuration file (`lps-basic.ini`). No web server, no installer, no Internet.
- The configuration is checked at start and every problem blocks: unknown sections and names (with a "did you mean"
  suggestion), repeated settings, malformed lines, wrong or out-of-range values and settings that do not fit together
  (for example built-in DHCP without `server_address`, FTP port inside the passive range). A window lists the errors
  with line numbers, opens the file in Notepad and starts the program when the file is saved without errors.
- Runtime problems before the first photo (FTP/DHCP not started, folder missing) are retried; after
  `startup_timeout_seconds` (default 60, 0 = never) the same window lists them with **Keep waiting** / **Exit**.
- Built-in network services for the camera (each one `builtin` or `external` in `[Services]`):
  - **FTP server**: one user, plain FTP, passive and active mode, sub-folders, uploads written under a hidden
    temporary name and renamed when complete (the watcher is woken immediately);
  - **DHCP server** (off by default: `dhcp_server = external`, the router gives the addresses): address pool on
    the access point's network, leases kept in memory; it only starts on an adapter with a fixed address, so it
    never competes with an existing DHCP server;

## What 0.1 deliberately does not do

- The Wi-Fi access point: always an external device on Windows. The `ap_wifi` line is not needed; if present, `ap_wifi = builtin` is an error (other platforms keep using it).
- NTP (time synchronisation of the camera): not part of Live Photo Show Basic.
- FTPS/SFTP, several FTP users, DHCP relays and reservations, persistent DHCP leases.
- Show log, ICC/colour management, HDR, iOS.
- Persistent state between runs, a settings UI, a web UI.

## How it works

| Topic | 0.1 behaviour |
|---|---|
| Baseline | Files present at start are ignored unless `show_existing_at_start = true`; a changed file is eligible again |
| Latest image | Newest by created/modified time (`latest_by`); several new files between polls: only the newest valid one is shown, older ones are superseded, no queue |
| Completeness | (1) unchanged size/mtime for `stability_ms`, (2) exclusive read (`FileShare.Read` fails while the FTP server still has the file open), (3) JPEG marker walk to the real EOI / HEIC box walk that must tile the file exactly, (4) unchanged again after reading |
| One snapshot | Validation and decoding use the same in-memory bytes; the original file is only ever opened read-only |
| Failures | Incomplete: retried each poll, given up on after 60 s unchanged. Corrupt/oversized/undecodable: rejected once per revision. The previous image stays on screen |
| Newest incomplete | The preceding complete candidate is tried (up to 4 per poll) |
| Transitions | One at a time; the next image is not decoded while one is running |
| Resolution | Photos larger than the screen are reduced to screen resolution at decode time (`scale_to_screen`, default true) (differs from showing the original resolution: chosen to bound memory/GPU on a PC; set `false` for original size) |
| Pixel cap | `max_megapixels`, default 100 |
| Orientation | EXIF 1-8 (mirrors included) applied once |

## Technology

WPF on .NET Framework 4.8 (part of Windows 10/11), compiled with the C# compiler that ships with Windows:
no SDK, no NuGet, no installer; the result is one `LPS-Basic.exe` plus `lps-basic.ini`. HEIC decoding relies on the
Microsoft "HEIF Image Extensions" and "HEVC Video Extensions" from the Microsoft Store (already installed on the
development PC). The code is C# 5 for that reason; moving to a newer SDK later is straightforward.

## Open points for the field test

1. HEIC: no HEIC sample was available during development. Container validation is unit-tested with synthetic files;
   real decoding and rotation are not. `heic_orientation` (`wic` / `exif` / `none`) exists to correct rotation if
   the Windows decoder and the file disagree.
2. Colour: embedded ICC profiles are not applied (WPF shows pixel values as sRGB). Adobe RGB / Display P3 photos will
   look slightly desaturated.
3. `latest_by = either` assumes the FTP server sets the creation time to the receive time. Check with the real server.
4. Long-run behaviour (hours, thousands of photos), memory and heat are not yet measured.
5. Multi-monitor: `monitor = N` was written but only the primary monitor was exercised.
6. Network services: FTP is tested with the .NET FTP client and Windows `ftp.exe` (passive and active), DHCP with
   unit tests. Not yet tested with a real camera, a real access point and the Windows Firewall prompt: check DHCP
   broadcasts on the Ethernet adapter and the camera's FTP dialect.
