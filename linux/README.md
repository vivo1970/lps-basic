# Live Photo Show Basic - Raspberry Pi and Linux edition (source)

User guide: [docs/RASPBERRY-PI-USER-GUIDE.md](../docs/RASPBERRY-PI-USER-GUIDE.md).
Scope and decisions: [docs/PHASE-B-SCOPE.md](../docs/PHASE-B-SCOPE.md).

Python 3 (3.11 or later) with pygame, Pillow and pyftpdlib. On the Raspberry Pi these come from the system
packages (`python3-pygame python3-pil python3-pyftpdlib`), installed by `setup/setup-pi.sh`. The same code also
runs on a Linux desktop and, for tests, on Windows.

| Path | Content |
|---|---|
| `lpsbasic/config.py`, `ini.py`, `default_ini.py` | `lps-basic.ini`: format, blocking check (same messages as Windows/Android), default file |
| `lpsbasic/watcher.py`, `imaging.py`, `validation.py` | newest complete photo, JPEG structure check, decoding at screen size, orientation |
| `lpsbasic/display.py`, `app.py` | full screen (SDL2, KMS/DRM on the Pi), transitions, start and error screens, reload on file change |
| `lpsbasic/ftp.py`, `services.py` | built-in FTP server (uploads renamed when complete), start screen lines |
| `lpsbasic/netsetup.py` | Pi only, root service `lps-basic-network`: Wi-Fi access point (hostapd) and DHCP (dnsmasq) |
| `setup/setup-pi.sh` | installation on Raspberry Pi OS Lite, Archer T2U Plus driver, systemd services |
| `package.sh` | release archive `dist/LPS-Basic-<version>-linux.tar.gz` |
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

The access point (hostapd/dnsmasq), the Archer T2U Plus driver build, the KMS/DRM full screen without a desktop
and the speed on a Pi 3B are written but must be checked on the Pi (see the open points in the scope document).
