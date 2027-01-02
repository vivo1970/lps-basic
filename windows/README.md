# Live Photo Show Basic 0.3.5 for Windows - source folder

This folder holds the Windows program: WPF on .NET Framework 4.8, built with the C# compiler included in Windows,
with its own FTP server and optional DHCP server.

- **Using the program:** [WINDOWS-USER-GUIDE.md](../docs/WINDOWS-USER-GUIDE.md) (step by step; also inside the release zip).
- **Scope and decisions:** [WINDOWS-V01-SCOPE.md](../docs/WINDOWS-V01-SCOPE.md).

| Path | Content |
|---|---|
| `src/` | program sources (C# 5) |
| `manager/` | Live Photo Show Manager (`LPS-Manager.exe`, [guide](../docs/MANAGER-USER-GUIDE.md)): its own sources; it also uses `src/Discovery.cs`, `src/DeviceHttp.cs`, `src/Support.cs` and the page `linux/lpsbasic/manager.html` |
| `tests/` | automated checks |
| `lps-basic.default.ini` | settings file written on first start (embedded in the exe) |
| `setup-network.ps1` | firewall rule; optional fixed adapter address for the built-in DHCP |
| `app.ico`, `app.manifest` | icon and DPI/OS manifest |
| `build.ps1` | build script; output in `dist\` (not in the repository) |
| `installer/lps-basic.iss`, `build-installer.ps1` | Windows installer (Inno Setup 6): `dist\LPS-Basic-<version>-windows-setup.exe` |

## Build

```powershell
.\build.ps1          # builds dist\LPS-Basic.exe and dist\LPS-Manager.exe (uses the C# compiler included in Windows)
.\build.ps1 -Test    # also runs the automated checks (configuration, JPEG/HEIC validation, EXIF orientation 1-8
                     # on real pixels, watcher with slow/partial/corrupt uploads, FTP uploads in passive and active
                     # mode, connection limit, photos from another FTP server, QR code, settings page in the browser,
                     # DHCP leases and packets)
```

```powershell
.\build-installer.ps1  # after build.ps1: builds the installer with Inno Setup 6 (winget install JRSoftware.InnoSetup)
```

The installer puts the program in `C:\Program Files\LPS-Basic`; there the program uses
`C:\ProgramData\LPS-Basic\lps-basic.ini` (a file next to the exe still wins, as in the zip copy). It adds the
firewall rule and creates the settings file with `LPS-Basic.exe --create-config`. Uninstalling keeps the settings.

The icon `app.ico` is built from `..\assets\LPS logo quadro 256.png` by `..\scripts\make-icons.ps1`.

## Field-test checklist

- Setup A (router DHCP, default): start screen shows the PC address; camera connects ("Camera ... connected to FTP").
- Setup B (built-in DHCP): camera gets its address from the PC (start screen event "DHCP server: ... got 192.168.50.x").
- Photos from the camera: shown only when complete, never half-drawn.
- Wi-Fi lost during an upload, then back: no broken photo shown, uploads resume.
- Portrait and landscape shots, camera held both ways: always upright. Try `match_screen_orientation`.
- Each transition type, `RANDOM`, and `duration_ms` from 0 to 2000.
- Burst: 10 photos in a few seconds: the newest wins, no backlog replays afterwards.
- Rotated monitor: Windows rotation (leave `screen_rotation = 0`) versus `screen_rotation = 90/270`.
- Second monitor / projector: `monitor = 2`.
- HEIC photos (Nikon HEIF): upright and with correct colours? If rotated, try `heic_orientation = exif` or `none`.
- Run for several hours; watch memory in Task Manager and the size of `lps-basic.log`.
