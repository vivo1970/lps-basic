# Live Photo Show Basic 0.3.0 for Windows - user guide

Live Photo Show Basic shows, full screen, the newest photo that the camera sends to the PC by FTP.
On Windows the program contains its own **FTP server** (and, when needed, a **DHCP server**); the **Wi-Fi network**
comes from an external device: a Wi-Fi router or an access point.

Requirements:

- a PC with Windows 10 or 11 (no installation: .NET Framework 4.8 is part of Windows);
- a Wi-Fi router or access point, preferably connected to the PC with an Ethernet cable;
- a camera with FTP upload (for example Nikon Z: network menu, "Connect to FTP server");
- for HEIC/HEIF photos: the Microsoft Store extensions "HEIF Image Extensions" and "HEVC Video Extensions".

## Choose your setup

| | Setup A - router with DHCP (default) | Setup B - access point without DHCP |
|---|---|---|
| Who gives the addresses | the router (its DHCP server is on) | Live Photo Show Basic (built-in DHCP) |
| Typical device | home router, travel router in router mode | access point, travel router in access point mode with DHCP off |
| `lps-basic.ini` | nothing to change | `dhcp_server = builtin`, `server_address = 192.168.50.1` |
| Camera's FTP server address | the PC's address, shown on the start screen | 192.168.50.1 |

```
 Setup A:  camera ))) Wi-Fi ))) router (DHCP on) ---- cable ---- PC: FTP server
           the router gives addresses to the camera and to the PC

 Setup B:  camera ))) Wi-Fi ))) access point (DHCP off) ---- cable ---- PC 192.168.50.1: FTP + DHCP server
           the PC gives the camera 192.168.50.100 ... 192.168.50.199
```

If you are not sure: use Setup A. Never use the built-in DHCP on a network that already has one (for example your
home or office network): two DHCP servers disturb every device on that network.

## Setup A - Wi-Fi router with DHCP (default)

### 1. Put the program on the PC

1. Download `LPS-Basic-0.3.0-windows.zip` from the Releases page of the project.
2. Unzip it into a folder of its own, for example `C:\LPS-Basic`. It contains `LPS-Basic.exe`,
   `setup-network.ps1`, this guide and the licence.
3. Windows may warn when you start the program for the first time ("Windows protected your PC"): the program is not
   signed with a paid certificate. Click **More info**, then **Run anyway**.

### 2. Connect the PC to the router

1. Switch the router on and connect it to the PC with an Ethernet cable (recommended: stable and fast).
   Joining the router's Wi-Fi with the PC also works.
2. The router's DHCP must be **on** (it is on in almost every router by default).
3. Recommended: in the router's settings, reserve a fixed address for the PC ("DHCP reservation", "static lease",
   "address reservation"). Then the PC always gets the same address and the camera's FTP profile stays valid.

### 3. Allow the program through the Windows Firewall (once per PC)

1. Open the folder `C:\LPS-Basic` in File Explorer.
2. Start PowerShell **as administrator**: Start menu > type `PowerShell` > right-click **Windows PowerShell** >
   **Run as administrator**. Then go to the folder:
   ```powershell
   cd C:\LPS-Basic
   ```
3. Run:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\setup-network.ps1
   ```
   It adds the firewall rule "Live Photo Show Basic" and lists the network adapters with their addresses. It changes
   nothing else. If another FTP server (Windows IIS FTP) already uses port 21, it tells you: run it again with
   `-StopIisFtp` to stop that service, or use another port (step 4).
4. Run it again whenever you move `LPS-Basic.exe` to another folder.

### 4. First start: the settings file

1. Double-click `LPS-Basic.exe`. On the first start it creates `lps-basic.ini` next to the program, says so, and
   closes.
2. Optional: open `lps-basic.ini` with Notepad and change what you need. Every setting is explained in the file.
   The most used ones:

   | Section | Setting | Default | Meaning |
   |---|---|---|---|
   | `[FTP server]` | `user`, `password` | `camera`, `camera` | FTP login the camera must use |
   | `[FTP server]` | `port` | `21` | FTP port |
   | `[Source]` | `folder` | empty = `Pictures\LPS-Basic` | where the received photos are stored |
   | `[Display]` | `monitor` | `primary` | `2` = second monitor or projector |
   | `[Display]` | `fullscreen` | `true` | `false` = normal window (`window_width`, `window_height`) |
   | `[Transition]` | `type`, `duration_ms` | `FADE`, `800` | CUT, FADE, SLIDE_..., RANDOM |

3. Save the file. The file is checked at every start: see [Settings errors](#settings-errors).

### 5. Start the program

1. Double-click `LPS-Basic.exe` again.
2. The start screen shows the logo at the top and, until the first photo arrives:
   - **Camera FTP settings: server ... port 21 user camera**: the address(es) of the PC. If two addresses are shown
     (for example cable and Wi-Fi), use the one of the network the camera is on: it begins like the camera's
     address (for example 192.168.1.x);
   - the folder that receives the photos;
   - the latest events ("Camera 192.168.1.23 connected to FTP", "FTP login refused ...", ...);
   - **Settings in the browser**: the address and the password of the settings page, with a **QR code** in the
     bottom right corner (see [Settings in the browser](#settings-in-the-browser));
   - the settings file in use;
   - at the bottom, the contact address info@andreavivoda.com: click it to open the website
     https://www.andreavivoda.com/ (where you can also send an e-mail).
3. **Esc** closes the program.

### 6. Set up the camera

1. Connect the camera to the router's Wi-Fi network (network name and password of the router).
2. Camera IP address: **obtain automatically (DHCP)**.
3. Create an FTP profile with the values shown on the start screen:

   | Camera setting | Value |
   |---|---|
   | Server type | FTP (not SFTP / FTPS) |
   | Server address | the PC's address from the start screen |
   | Port | 21 (or `[FTP server] port`) |
   | Passive mode | on (active mode works too) |
   | User / password | `camera` / `camera`, or your `[FTP server]` values |
   | Destination folder | empty (root) or any folder; sub-folders need `include_subfolders = true` |

4. Set the camera to upload only **JPEG or HEIF** images (if it also records RAW, upload only the JPEG/HEIF copy).
5. Choose whether the camera sends every photo automatically or only the photos you select.

### 7. Connect and shoot

1. Connect the camera to the FTP server. The start screen shows "Camera ... connected to FTP" with the camera's
   address; a refused login is shown too ("FTP login refused from ... (check user and password)").
2. Take photos and send them, as your camera allows. Each complete photo replaces the previous one on the screen with
   the chosen transition. A photo still being received is never shown.

### 8. Show on a projector or external monitor

1. Connect the projector or monitor to the PC (HDMI, DisplayPort, ...).
2. Windows display settings: **Extend** the desktop to the second screen.
3. In `lps-basic.ini` set `monitor = 2`, save, and start the program again. If the photos appear on the wrong
   screen, try `monitor = 1` or `3` (the order can differ from the numbers shown by Windows under Identify).

## Setup B - access point without DHCP (built-in DHCP)

Use it when the Wi-Fi device does not give out addresses, for example a travel router in access point mode.

1. Do steps 1 and 4 of Setup A (program folder, first start).
2. Switch the access point's DHCP **off** (in its settings) and connect it to the PC with an Ethernet cable.
3. Give the PC's Ethernet adapter the fixed address 192.168.50.1: in PowerShell as administrator, in the program
   folder, run (the script lists the adapter names if you omit `-Adapter`):
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\setup-network.ps1 -Adapter "Ethernet"
   ```
   This also adds the firewall rule. The adapter gets 192.168.50.1/24 without gateway; to undo it, set the adapter
   back to "Obtain an IP address automatically" in the Windows network settings.
4. In `lps-basic.ini`, section `[Services]` and `[Network]`:
   ```ini
   dhcp_server = builtin
   server_address = 192.168.50.1
   ```
5. Start `LPS-Basic.exe`. The start screen shows "DHCP server: gives the camera an address from 192.168.50.100 to
   192.168.50.199".
6. Camera: join the access point's Wi-Fi, IP address automatic, FTP server address **192.168.50.1**, the rest as in
   step 6 of Setup A. The start screen shows "DHCP server: ... got 192.168.50.x" and then "Camera 192.168.50.x connected
   to FTP".

The built-in DHCP refuses to start on an adapter that itself gets its address by DHCP: this protects networks that
already have a DHCP server.

## Other setups

- **External FTP server on this PC or in a shared folder** (another program, or a NAS whose share the PC can open):
  `ftp_server = external` and `[Source] folder = ` the upload folder (for example `\\NAS\photos`).
- **FTP server on another device, for example a NAS** (the camera uploads to the NAS): `ftp_server = external` and,
  in `[Source]`:

  ```ini
  folder = ftp://192.168.1.10/photos
  remote_user = your-NAS-user
  remote_password = your-NAS-password
  ```

  The program logs in to the NAS, checks the folder every `poll_interval_seconds` and downloads only the newest
  photo; the start screen shows "Photos from the FTP server ... connected". Photos already on the NAS at start are
  not shown (`show_existing_at_start = false`); with `include_subfolders = true` the sub-folders are checked too
  (not the NAS recycle bin). Nothing is changed on the NAS. The last 10 downloaded photos stay in
  `%LOCALAPPDATA%\LPS-Basic\remote-cache` (emptied at every start).
- **How many FTP clients at the same time**: `[FTP server] max_connections` (default 8). Further connections are refused
  with "421 Too many connections" and shown on the start screen.
- **Another settings file**: `LPS-Basic.exe D:\event\show.ini` (for example one file per event).

## Settings in the browser

The settings can also be changed from a phone, tablet or another computer on the same network: scan the QR code of
the start screen, or open the address shown there (for example `http://192.168.1.20`). The browser asks for a user
name and a password: any user name, and the password shown on the start screen (`[Web] password`, created at the
first start; change it there if you like). The page shows the whole `lps-basic.ini`:

- **Check** lists the errors with their line numbers; tap an error to jump to its line.
- **Save & Restart** checks the file first: a file with errors is **never saved**. After saving, Live Photo Show
  Basic starts again with the new settings and shows the start screen (the previous file is kept as
  `lps-basic.ini.previous`). Pressed without changes, it simply restarts the program.
- **Defaults** loads the default settings into the editor (the page password is kept); nothing changes until
  Save & Restart.
- **Undo changes** throws away what you typed and shows the saved file again.
- **Delete photos** deletes the photos stored by Live Photo Show Basic, to free space: it shows how many photos and
  how much space, and asks for confirmation. Only the program's own folders are touched: the folder of the built-in
  FTP server (`[Source] folder`, empty = `Pictures\LPS-Basic`) or, with `folder = ftp://...`, the cache of the
  downloaded photos (nothing is deleted on the NAS). Only photo files (JPEG, HEIC, RAW such as NEF, and the types in
  `extensions`), also in sub-folders; other files are kept. With `ftp_server = external` and a folder of another FTP
  program, nothing is deleted. Deleted photos cannot be recovered (they do not go to the Recycle Bin); the photo on
  the screen stays until the next one arrives.

The page uses port 80; if another program uses it (for example IIS), the next free port is used and the start
screen shows the address with that port. `[Web] editor = false` switches the page off. If the PC has several
networks, the QR code holds the first address shown: if the phone cannot open it, type the other one.

**Updating from an older version:** at its first start the new version adds the new settings and comments to your
`lps-basic.ini` and keeps all your values (the old file is kept as `lps-basic.ini.previous`; the start screen says
so). A file from before the settings page also gets its own `[Web] password`.

## Settings errors

`lps-basic.ini` is checked at every start. A misspelt name (for example `tipe = FADE` instead of `type = FADE`),
a wrong value, a setting written twice or settings that do not fit together (for example `dhcp_server = builtin`
without `server_address`) are errors: the program does not start and a window lists them with their line numbers,
with a suggestion for misspelt names.

- **Open lps-basic.ini** opens the file in Notepad. As soon as you save it without errors, the program starts by
  itself.
- **Exit** closes the program.

## Startup problems

Problems that can solve themselves (router not yet connected, FTP port busy, photo folder missing) are retried every
few seconds. If one is still there after `[Services] startup_timeout_seconds` (default 60 seconds; 0 = never) and no
photo has arrived yet, a window lists it with **Open lps-basic.ini**, **Keep waiting** and **Exit**. After the first
photo this window no longer appears.

## Files

| File | Where | Content |
|---|---|---|
| `lps-basic.ini` | next to `LPS-Basic.exe` | settings |
| `lps-basic.ini.previous` | next to `LPS-Basic.exe` | the settings before the last Save in the browser |
| `lps-basic.log` | next to `LPS-Basic.exe` | what happened: uploads, addresses, photos shown or refused and why (at most 2 x 1 MB) |
| received photos | `Pictures\LPS-Basic` or `[Source] folder` | the photos stay there after the show |
| downloaded photos | `%LOCALAPPDATA%\LPS-Basic\remote-cache` | only with `folder = ftp://...`: the last 10, emptied at every start |

To remove the program: delete its folder, the received photos if you do not need them, and the firewall rule
"Live Photo Show Basic" (Windows Defender Firewall > Advanced settings > Inbound rules). If you used Setup B, set the
adapter back to "Obtain an IP address automatically".

## Troubleshooting

| What you see | What to do |
|---|---|
| "Windows protected your PC" | **More info** > **Run anyway** (the program is not signed with a paid certificate) |
| start screen shows no address, or "(no network)" | the PC is not connected to the router: check cable / Wi-Fi |
| port 21 is already used by another program | run `setup-network.ps1 -StopIisFtp`, or set another `[FTP server] port` and the same port in the camera |
| camera has Wi-Fi but never connects | server address in the camera = PC address on the start screen; firewall rule: run `setup-network.ps1` again (also after moving the program) |
| worked yesterday, not today | the router gave the PC another address: compare the start screen with the camera; reserve a fixed address for the PC in the router |
| FTP login refused | user/password in the camera differ from `[FTP server]` |
| photos arrive but are not shown | the camera sends RAW only: send JPEG or HEIF; check `[Source] extensions` |
| HEIC photos are not shown | install "HEIF Image Extensions" and "HEVC Video Extensions" from the Microsoft Store |
| window "lps-basic.ini has errors" | correct the lines listed and save: the program starts by itself |
| Setup B: "adapter ... gets its address from another DHCP server" | the adapter has no fixed address: run `setup-network.ps1 -Adapter ...` |
| Setup B: "this PC has no address 192.168.50.1 yet" | access point not connected or switched off, or the fixed address is not set |
| Setup B: camera gets no address | the access point's own DHCP is still on, or the camera is on another Wi-Fi |

More help: [SUPPORT.md](../SUPPORT.md). Scope and technical decisions: [WINDOWS-V01-SCOPE.md](WINDOWS-V01-SCOPE.md).
