# Live Photo Show Basic - Raspberry Pi and Linux edition (source)

User guide: [docs/RASPBERRY-PI-USER-GUIDE.md](../docs/RASPBERRY-PI-USER-GUIDE.md).
Scope and decisions: [docs/PHASE-B-SCOPE.md](../docs/PHASE-B-SCOPE.md).

Python 3 (3.11 or later) with pygame, Pillow and pyftpdlib. On the Raspberry Pi these come from the system
packages (`python3-pygame python3-pil python3-pyftpdlib`), installed by `setup/setup-pi.sh`. The same code also
runs on a Linux desktop and, for tests, on Windows.

| Path | Content |
|---|---|
| `lpsbasic/config.py`, `ini.py`, `default_ini.py` | `lps-basic.ini`: format, blocking check (same messages as Windows/Android; `config.check` gives each problem with its setting and a code), default file |
| `lpsbasic/settings-schema.json`, `settings_schema.py` | every setting described for the form (type, range, default, explanation, examples) and the rules between settings; kept in agreement with `config.py` by `tests/test_settings_schema.py` (`docs/SETTINGS-DESIGN.md`) |
| `lpsbasic/watcher.py`, `imaging.py`, `validation.py` | newest complete photo, JPEG structure check, decoding at screen size, orientation |
| `lpsbasic/display.py`, `app.py` | full screen (SDL2, KMS/DRM on the Pi), transitions, start and error screens, reload on file change |
| `lpsbasic/ftp.py`, `services.py` | built-in FTP server (uploads renamed when complete, `max_connections`), start screen lines |
| `lpsbasic/remote.py` | `location = ftp://...`: downloads the newest photo from another FTP server (NAS) into a cache folder |
| `lpsbasic/netsetup.py` | Pi only, root service `lps-basic-network`: Wi-Fi access point (hostapd) and DHCP (dnsmasq) |
| `lpsbasic/webedit.py`, `settings-form.html` | Pi only, root service `lps-basic-web`: the settings form (also embedded by the Windows edition, with `settings-schema.json`) in the browser (password, checked while typing, never saved with an error, expert mode, defaults, Export / Import, Delete photos) and its API (`/api/schema`, `/api/values`, `/api/validate`, `/api/save` ...) |
| `lpsbasic/photos.py` | "Delete photos": the folders of the photos shown (never a main folder), count and delete (only photo files); on the Pi run by `lps-basic-photos@count` / `@delete` as the player's user |
| `lpsbasic/qr.py` | QR code of the settings page on the start screen (same encoder as `windows/src/QrCode.cs`) |
| `lpsbasic/single.py` | only one copy of the player at a time (flock on `/run/lock/lps-basic.lock`) |
| `setup/setup-pi.sh` | installation on Raspberry Pi OS Lite, Archer T2U Plus driver, systemd services, system log kept across restarts |
| `package.sh` | release archive `dist/LPS-Basic-<version>-linux.tar.gz` |
| `lpsbasic/manager.py`, `manager.html`, `manager/lps-manager`, `package-manager.sh` | Live Photo Show Manager for Linux and its archive `dist/LPS-Manager-<version>-linux.tar.gz` ([guide](../docs/MANAGER-USER-GUIDE.md)); `manager.html` is also the page of `LPS-Manager.exe` |
| `tests/` | automated tests (`python3 -m unittest discover -s tests -t .`) |

## Run on a desktop

```bash
cd linux
python3 -m lpsbasic                 # settings in ~/.config/lps-basic/lps-basic.ini (created on first start)
python3 -m lpsbasic my.ini          # another settings file
python3 -m lpsbasic my.ini --check  # only check the file
```

On Windows (tests only): create a virtual environment and install `pygame-ce pillow pyftpdlib` with pip, then
`python -m lpsbasic my.ini`. Set `fullscreen = false` and an FTP `port` above 1023 for a test on a desktop.

## Tests

`python3 -m unittest discover -s tests -t .` from this folder. GitHub runs them with the packages of Debian 12 and
13 (the bases of Raspberry Pi OS): `.github/workflows/linux-tests.yml`.

## Not yet verified on real hardware

Checked on a Pi 3B+ (Raspberry Pi OS Lite, Debian 13): the access point on the Archer T2U Plus (5 GHz channel 36,
in-kernel driver), the KMS/DRM full screen with the GPU (FADE at 60 fps, 1080p), 24 MP JPEGs on screen 1 to 1.6 s
after the upload, the settings page. Still open: the field test with a real camera.
