# Live Photo Show Basic 0.1.0 for Android - scope and decisions

Status: first field-test release, same functions as [Windows 0.1](WINDOWS-V01-SCOPE.md). Basic edition only (no Show Log).

## Source: DCIM/CameraPort through MediaStore

Camera Port (the FTP server app on the phone) stores uploads in `DCIM/CameraPort`. The app reads that folder through
the MediaStore media library (`RELATIVE_PATH`), read-only, with one runtime permission
(`READ_EXTERNAL_STORAGE` up to API 32, `READ_MEDIA_IMAGES` from API 33). No folder picker, no persisted URI grants.

Observed on the Galaxy A50 (API 30) with Camera Port 1.1.0 receiving Nikon uploads (NEF + JPEG):
- Files appear in MediaStore with their final size and `is_pending = 0`; no partial sizes were seen (5 files, ~0.7 s sampling).
  Camera Port has no storage permission and publishes through MediaStore. MediaStore hides files still pending
  (verified: files written by `adb push` stay invisible to the app until the volume scan publishes them).
- RAW files (NEF) arrive in the same folder: only the configured extensions (default jpg, jpeg, heic, heif, hif) are considered.
- The same stability check, JPEG/HEIC structure validation and "newest valid wins" logic as on Windows remain as a safety net.

Receive order is the MediaStore `_id` (grows with every insertion), which is more reliable than file dates.

## Behaviour

- Starts playing immediately on launch (no Start button); baseline = files present at start are ignored unless
  `show_existing_at_start = true`.
- Decoding with `ImageDecoder`: applies EXIF orientation itself (never applied twice), rejects partial images, subsamples
  large photos to no less than screen size (`scale_to_screen`).
- Fit with black bars, transitions CUT, FADE, SLIDE_LEFT/RIGHT/UP/DOWN, RANDOM (GPU view animations).
- Screen orientation: `screen_orientation` (auto, landscape, portrait, reversed variants) and `match_screen_orientation`
  (turn photos 90 degrees to fill the screen), same meaning as on Windows.
- Backgrounded: polling stops; on return only the newest new photo is shown.
- Configuration: plain text `lps-basic.ini` in the app's external files folder
  (`/sdcard/Android/data/com.andreavivoda.lps.basic/files/`), created with commented defaults on first run; editable from a PC over
  USB / `adb push`, or in the app (long-press the screen).
- Configuration check, same rules as Windows: unknown sections and names (with a suggestion), repeated settings,
  malformed lines and wrong or out-of-range values are blocking errors with line numbers. The editor does not save a
  file with errors; a wrong file found at start (e.g. edited over USB) stops playback, lists the errors on the start
  screen and opens the editor once (after Cancel, long-press opens it again). Verified on the A50 on 27 Dec 2026
  (`tipe` -> "did you mean type?", `duration_ms = 99999`; editor opened, watcher not started).
- Start screen shows the phone's IPv4 address(es) (refreshed every 3 s; also in the title of the configuration editor) so the camera can be pointed at the Camera Port FTP server. Port and credentials are fixed in the server and are not shown. Verified on the A50 both as Wi-Fi client (wlan0) and as hotspot (swlan0, e.g. 192.168.69.120). Listing interfaces requires the INTERNET permission (granted automatically; the app sends nothing).
- Samsung hotspot address is NOT fixed (A50, Android 11): every time the hotspot is switched on it picks a new random /24 subnet and host (observed 192.168.69.120, .130.233, .132.85, .137.6, .81.65 over 4 restarts and 1 reboot). It stays the same while the hotspot stays on. With the phone as hotspot the camera's FTP server address must therefore be re-entered after each hotspot start; a fixed address needs an external access point with a DHCP reservation for the phone (or a future built-in AP).
- `[Services]` flags `external|builtin`: on Android 0.1 all three must be `external` (`builtin` is an error, reserved for
  a future version); an old `ntp_server` line is ignored. Field setup for 0.1: Camera Port as
  FTP server and the phone's hotspot ("Router Wi-Fi" in Italian Samsung menus) as access point; see [ANDROID-USER-GUIDE.md](ANDROID-USER-GUIDE.md).
- Name: the screens show the full name "Live Photo Show Basic"; the label under the launcher icon (and in Settings > Apps)
  is the short "LPS Basic", which fits.
- Launcher icon: adaptive icon (with Android 13 themed-icon layer) built from `assets/LPS logo quadro 256.png` by
  `scripts/make-icons.ps1`.

## Verified on the A50 (API 30), 26 Dec 2026

Real Nikon JPEG from DCIM/CameraPort; EXIF orientations 3 and 6 on pixels; burst of 5 files shows only the newest;
truncated file never shown and retried, corrupt file rejected once, NEF ignored, completed file shown after its revision
changed; `match_screen_orientation` on a portrait phone; forced landscape; permission dialog and status text;
configuration editor. 45 host checks for configuration, validation and watcher logic (`scripts/run-host-checks.ps1`).

## Not verified

- Live arrival of a photo through Camera Port while the player runs (only the earlier passive observation).
- HEIC decoding, API 33+ permission flow (including "selected photos only" on API 34+), other devices.
- Long runs, memory and heat; Smart View mirroring.
- ICC/wide-gamut colour is whatever `ImageDecoder` does by default.
