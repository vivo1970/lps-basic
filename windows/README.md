# Live Photo Show Basic 0.1.0 for Windows

Live photo player: the camera sends each photo by FTP and Live Photo Show Basic shows the newest one full screen.
On Windows, Live Photo Show Basic can run the **FTP and DHCP servers** itself; the **Wi-Fi access point** is an external device.
Scope and decisions: [../docs/WINDOWS-V01-SCOPE.md](../docs/WINDOWS-V01-SCOPE.md).

## What you need

- A Windows 10 or 11 PC (no installation, no .NET download: .NET Framework 4.8 is part of Windows).
- A Wi-Fi access point (a small travel router or any router set to **access point mode**), connected to the PC by
  an Ethernet cable. Its own **DHCP server must be switched off**: Live Photo Show Basic gives out the addresses.
- The camera with an FTP upload function (for example Nikon Z: network menu, "Connect to FTP server").
- For HEIC/HEIF photos: the Microsoft Store extensions "HEIF Image Extensions" and "HEVC Video Extensions".

```
 camera ))) Wi-Fi ))) access point ---- Ethernet cable ---- PC with Live Photo Show Basic
 gets 192.168.50.100   (DHCP off)                            192.168.50.1 fixed
 from the PC                                                 FTP + DHCP
```

## First setup (once per PC)

1. Copy the `LPS-Basic` folder (`LPS-Basic.exe`, `setup-network.ps1`, `README.md`) to the PC, for example
   to `C:\LPS-Basic`.
2. Connect the access point to the PC's Ethernet port and switch it on.
3. Open PowerShell **as administrator** in that folder and run, with the name of the Ethernet adapter
   (the script lists the adapters if you omit `-Adapter`):
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\setup-network.ps1 -Adapter "Ethernet"
   ```
   It allows Live Photo Show Basic through the Windows Firewall and gives the adapter the fixed address 192.168.50.1. If another FTP server (Windows IIS FTP) uses
   port 21, it tells you; add `-StopIisFtp` to stop it.
4. Run `LPS-Basic.exe`. On first start it creates `lps-basic.ini` next to the program and stops. The defaults
   already match the setup above; open the file to change the FTP user and password, the photo folder,
   the transition, and so on (every setting is commented). Start `LPS-Basic.exe` again.

## Camera FTP profile

Use the values shown on the Live Photo Show Basic start screen:

| Camera setting | Value |
|---|---|
| Wi-Fi network | the access point's network name and password |
| IP address | obtain automatically (DHCP) |
| Server type | FTP (not SFTP / FTPS) |
| Server address | 192.168.50.1 (`server_address`) |
| Port | 21 |
| Passive mode | on (active mode works too) |
| User / password | `camera` / `camera` unless changed in `[FTP]` |
| Destination folder | empty (root) or any folder; sub-folders are fine with `include_subfolders = true` |

## Use

- Start `LPS-Basic.exe`. Until the first photo arrives the screen shows the camera FTP settings, the DHCP
  state and the last events (camera got an address, camera connected, login refused). The last line names the
  settings file in use: edit that one (normally `lps-basic.ini` next to `LPS-Basic.exe`).
- `lps-basic.ini` is checked at every start. A misspelt name (for example `tipe = FADE`), a wrong value, a setting
  that appears twice or settings that do not fit together are errors: the program does not start, and a window lists
  the errors with their line numbers. **Open lps-basic.ini** opens the file in Notepad; as soon as it is saved
  without errors the program starts by itself. **Exit** closes it.
- Problems that can solve themselves (access point not yet connected, FTP port busy, photo folder missing) are
  retried every few seconds. If one is still there after `[Services] startup_timeout_seconds` (default 60; 0 = never)
  and no photo has arrived yet, the same window lists it, with a third button **Keep waiting**. Once the first photo
  is shown the window does not appear any more.
- Press **Esc** to quit.
- Photos are stored in `Pictures\LPS-Basic` (or the `[Source] folder`). They are written under a hidden temporary
  name and renamed when complete, so a photo is never shown half-received.
- Details (uploads, addresses given, what was shown or refused and why) go to `lps-basic.log` next to the program.
- Another configuration file can be given as the first argument: `LPS-Basic.exe D:\event\show.ini`.

### Other setups

- **Router with its own DHCP** (for example a home router): set `dhcp_server = external` and give the PC a fixed
  address outside the router's DHCP range (or leave `server_address` empty: FTP then answers on every address of the
  PC, all shown on the start screen).
- **External FTP server** (another program or a NAS writing into a folder): `ftp_server = external` and set
  `[Source] folder` to the upload folder.

### Troubleshooting

| Start screen says | What to do |
|---|---|
| this PC has no address 192.168.50.1 yet | access point not connected or switched off, or the fixed address is not set (step 3) |
| adapter ... gets its address from another DHCP server | the access point's DHCP is on: switch it off, or use `dhcp_server = external` |
| port 21 is already used by another program | stop the other FTP server (`setup-network.ps1 -StopIisFtp`) or change `[FTP] port` (and in the camera) |
| FTP login refused | user/password in the camera differ from `[FTP]` |
| camera got an address but never connects | Windows Firewall: run `setup-network.ps1` again (also after moving the program) |
| window "lps-basic.ini has errors" | correct the lines listed (each message names the line and, for misspelt names, the likely right one) and save |

## Build

```powershell
.\build.ps1          # builds dist\LPS-Basic.exe (uses the C# compiler included in Windows)
.\build.ps1 -Test    # also runs the automated checks (configuration, JPEG/HEIC validation, EXIF orientation 1-8
                     # on real pixels, watcher with slow/partial/corrupt uploads, FTP uploads in passive and active
                     # mode, DHCP leases and packets)
```

The icon `app.ico` is built from `..\assets\LPS logo quadro 256.png` by `..\branding\make-icons.ps1`.

## Field-test checklist

- Camera gets its address from Live Photo Show Basic (start screen event "DHCP: ... got 192.168.50.x").
- Photos from the camera: shown only when complete, never half-drawn.
- Wi-Fi lost during an upload, then back: no broken photo shown, uploads resume.
- Portrait and landscape shots, camera held both ways: always upright. Try `match_screen_orientation`.
- Each transition type, `RANDOM`, and `duration_ms` from 0 to 2000.
- Burst: 10 photos in a few seconds: the newest wins, no backlog replays afterwards.
- Rotated monitor: Windows rotation (leave `screen_rotation = 0`) versus `screen_rotation = 90/270`.
- Second monitor / projector: `monitor = 2`.
- HEIC photos (Nikon HEIF): upright and with correct colours? If rotated, try `heic_orientation = exif` or `none`.
- Run for several hours; watch memory in Task Manager and the size of `lps-basic.log`.
