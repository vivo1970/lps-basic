# Live Photo Show Basic 1.0.0 for Windows - user guide

Live Photo Show Basic shows, full screen, the newest photo that the camera sends to the PC by FTP.
On Windows the program contains its own **FTP server** (and, when needed, a **DHCP server**); the **Wi-Fi network**
comes from an external device: a Wi-Fi router or an access point.

Requirements:

- a PC with Windows 10 or 11 (64-bit; .NET Framework 4.8 is part of Windows);
- a screen, monitor or projector with at least **720 pixels on the short side** (1280 x 720 or larger); a window
  (`fullscreen = false`) at least 720 x 720, `window_width` x `window_height` being the inside of the window;
- a Wi-Fi router or access point, preferably connected to the PC with an Ethernet cable;
- a camera with FTP upload (for example Nikon Z: network menu, "Connect to FTP server");
- for HEIC/HEIF photos: the Microsoft Store extensions "HEIF Image Extensions" and "HEVC Video Extensions", and
  `heic, heif, hif` added to `[Source] extensions` (the default shows JPEG only).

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

### 1. Install the program

1. Download `LPS-Basic-1.0.0-windows-setup.exe` from the Releases page of the project and open it.
2. Windows may warn: "Windows protected your PC" (the installer is not signed with a paid certificate): click
   **More info**, then **Run anyway**. Then answer **Yes** to "Do you want to allow this app to make changes to your
   device?" (an administrator account is needed: the installer adds the firewall rule).
3. The installer shows each step and asks for confirmation; there is nothing to type:
   - **Welcome** > **Next**;
   - **Select Additional Tasks**: "Allow the camera to connect to this PC (Windows Firewall rule ...)" (keep it
     checked: without it the camera cannot reach the PC) and "Create a desktop shortcut" > **Next**;
   - **Ready to Install**: the list of what will be done > **Install**;
   - **Finish**, with "Launch Live Photo Show Basic".
4. What it does: the program goes to `C:\Program Files\LPS-Basic`; the settings file `lps-basic.ini` is created in
   `C:\ProgramData\LPS-Basic` (one file for all users of the PC); the Windows
   Firewall rule "Live Photo Show Basic" is added; the Start menu gets **Live Photo Show Basic**, **Live Photo Show
   Basic settings file** (opens `lps-basic.ini` in Notepad) and **Live Photo Show Basic user guide**.
5. To update, run the installer of the new version: the settings file is kept (and updated to the new version at the
   first start). To remove the program: Windows Settings > Apps > Installed apps > **Live Photo Show Basic** >
   Uninstall. The settings file and the received photos are kept.

Without installation: `LPS-Basic-1.0.0-windows.zip` holds the same program. Unzip it into a folder of its own, for
example `C:\LPS-Basic`; the settings file is then created next to `LPS-Basic.exe`, and the firewall rule is added with
`setup-network.ps1` (step 3).

### 2. Connect the PC to the router

1. Switch the router on and connect it to the PC with an Ethernet cable (recommended: stable and fast).
   Joining the router's Wi-Fi with the PC also works.
2. The router's DHCP must be **on** (it is on in almost every router by default).
3. Recommended: in the router's settings, reserve a fixed address for the PC ("DHCP reservation", "static lease",
   "address reservation"). Then the PC always gets the same address and the camera's FTP profile stays valid.

### 3. Allow the program through the Windows Firewall (zip copy only, once per PC)

The installer has already done this step (if you kept the firewall task checked). With the zip copy:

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

### 4. The settings file

1. Installed program: `lps-basic.ini` is already there (Start menu > **Live Photo Show Basic settings file**).
   Zip copy: double-click `LPS-Basic.exe`; on the first start it creates `lps-basic.ini` next to the program, says
   so, and closes.
2. Optional: open `lps-basic.ini` with Notepad and change what you need. Every setting is explained in the file.
   The most used ones:

   | Section | Setting | Default | Meaning |
   |---|---|---|---|
   | `[FTP server]` | `user`, `password` | `camera`, `camera` | FTP login the camera must use |
   | `[FTP server]` | `port` | `21` | FTP port |
   | `[Source]` | `location` | empty = `Pictures\LPS-Basic` | where the received photos are stored |
   | `[Display]` | `monitor` | `primary` | `2` = second monitor or projector |
   | `[Display]` | `fullscreen` | `true` | `false` = normal window (`window_width`, `window_height`) |
   | `[Transition]` | `type`, `duration_ms` | `FADE`, `800` | CUT, FADE, SLIDE_..., RANDOM |

3. Save the file. The file is checked at every start: see [Settings errors](#settings-errors).

### 5. Start the program

1. Start **Live Photo Show Basic** from the Start menu or the desktop (zip copy: double-click `LPS-Basic.exe` again).
2. The start screen shows the logo at the top, the version and the device name (`[Display] device_name`, empty =
   the name of the PC) and, until the first photo arrives:
   - **Camera FTP settings: server ... port 21 user camera**: the address(es) of the PC. If two addresses are shown
     (for example cable and Wi-Fi), use the one of the network the camera is on: it begins like the camera's
     address (for example 192.168.1.x);
   - the folder that receives the photos;
   - the latest events ("Camera 192.168.1.23 connected to FTP", "FTP login refused ...", ...);
   - **Settings in the browser**: the address and the password of the settings page, with a **QR code** on the
     right (see [Settings in the browser](#settings-in-the-browser));
   - the settings file in use;
   - below the text, the contact address info@andreavivoda.com: click it to open the website
     https://www.andreavivoda.com/ (where you can also send an e-mail).

   Nothing on the start screen stands still, so that a screen that shows it for hours does not keep a mark of it
   (burn-in): the logo scrolls slowly through the band at the top, and the text and the QR code move up and down in
   small steps with a pause between them, in opposite directions.
3. **Esc** closes the program.
4. With `[Display] fullscreen = false` the program runs in a normal window with a black title bar (Windows 11; dark
   on Windows 10) that shows the device name and the addresses and ports of the FTP server and of the settings page,
   for example `Live Photo Show Basic - Studio PC - FTP 192.168.1.20:21 - Web 192.168.1.20:80`.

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
   | Destination folder | empty (root) or any folder; sub-folders are watched up to 8 levels down (`include_subfolders = true`, the default) |

4. Set the camera to upload only **JPEG** images (if it also records RAW, upload only the JPEG copy). For HEIF
   photos add `heic, heif, hif` to `[Source] extensions` (see the requirements at the top).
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

1. Do steps 1 and 4 of Setup A (installation, settings file).
2. Switch the access point's DHCP **off** (in its settings) and connect it to the PC with an Ethernet cable.
3. Give the PC's Ethernet adapter the fixed address 192.168.50.1: in PowerShell as administrator, in the program
   folder (installed program: `cd "C:\Program Files\LPS-Basic"`), run (the script lists the adapter names if you omit `-Adapter`):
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
  `ftp_server = external` and `[Source] location = ` the upload folder (for example `\\NAS\photos`).
- **FTP server on another device, for example a NAS** (the camera uploads to the NAS): `ftp_server = external` and,
  in `[Source]`:

  ```ini
  location = ftp://192.168.1.10/photos
  remote_user = your-NAS-user
  remote_password = your-NAS-password
  ```

  The program logs in to the NAS, checks the folder every `poll_interval_seconds` and downloads only the newest
  photo; the start screen shows "Photos from the FTP server ... connected". Photos already on the NAS at start are
  not shown (`show_existing_at_start = false`); with `include_subfolders = true` (the default) the sub-folders are checked too, up to 8 levels down
  (not the NAS recycle bin). Nothing is changed on the NAS. The last 10 downloaded photos stay in
  `%LOCALAPPDATA%\LPS-Basic\remote-cache` (emptied at every start).
- **How many FTP clients at the same time**: `[FTP server] max_connections` (default 8). Further connections are refused
  with "421 Too many connections" and shown on the start screen.
- **Another settings file**: `LPS-Basic.exe D:\event\show.ini` (for example one file per event).

## Settings in the browser

The settings can also be changed from a phone, tablet or another computer on the same network: scan the QR code of
the start screen, or open the address shown there (for example `http://192.168.1.20`). The browser asks for a user
name and a password: any user name, and the password shown on the start screen (`[Web] password`). Every Live Photo
Show device starts with **`livephotoshow`**: change it in the form ("This settings page" > Page password, 4 to 64
characters of any kind), because everyone can know it; until then the start screen and the form remind you. On the PC itself, open `http://localhost` (or with the port shown on the
start screen). The page is a **form**, the same as on the Raspberry Pi:

- Every setting has a short explanation and the right field: a switch, a choice of buttons or a list, check boxes, a
  number with a slider, a colour picker for the background, a password with **Show**. The settings used less often
  are folded under **More settings**. A setting that is not used with the other choices is grey and cannot be
  changed, with the reason ("Used only when ...").
- **Photo storage FTP server** first: **Builtin** (the camera sends the photos to this PC; the folder must already
  exist, empty = Pictures\LPS-Basic) or **External - Another FTP server**, with two choices:
  - **FTP server on the network**, such as a NAS: write its name or IP address, the **FTP folder** (for
    `ftp://192.168.1.10/photos`: `192.168.1.10` and `photos`), the user and the password;
  - **Folder of an FTP program on this PC** (another program, or a shared folder): write the folder where it stores
    the photos (for example `D:\FTP\photos` or `\\NAS\photos`).
- **Network services** shows which setup the settings describe: Setup A (the router gives the addresses) or Setup B
  (this PC gives the addresses, with an access point whose own DHCP server is off; the **Addresses for the cameras
  (DHCP server)** card has its settings). See [Setup A](#setup-a---wi-fi-router-with-dhcp-default) and
  [Setup B](#setup-b---access-point-without-dhcp-built-in-dhcp).
- **Checked while you type**, with the same rules as the program. A wrong value is shown in red under its field,
  with what you can write ("Write a port number from 1 to 65535"). Two settings that cannot go together are shown on
  both, with one explanation (for example: the built-in DHCP server needs the address of this PC). All the problems
  are also listed at the top. **Save** stays off until every error is corrected: a wrong setting is **never saved**.
- **Save** saves only what you changed (the comments of the file stay). Live Photo Show Basic then starts again with
  the new settings and shows the start screen (the previous file is kept as `lps-basic.ini.previous`). Without
  changes nothing is saved and the program does not restart. If someone else saved the settings meanwhile (another
  phone or computer), the page says so and shows the new settings, instead of overwriting them.
- **Undo** throws away what you changed and shows the saved settings again.
- **Defaults** loads the default settings (the page password is kept). Nothing changes until you press Save.
- **Expert mode** shows the whole file, with the explanations as comments, as in earlier versions. **Check** lists
  the errors with their line numbers (tap one to jump to its line); **Save** saves only a file without errors.
  **Form** goes back to the form.
- **Restart** (bottom right) starts Live Photo Show Basic again with the saved settings, after a confirmation: useful
  if something seems stuck. The screen shows the start screen until the next photo arrives. Changes not saved yet
  are not used.
- **Delete photos** deletes the photos stored by Live Photo Show Basic, to free space: it shows how many photos and
  how much space, and asks for confirmation. The folder of the photos shown is touched: the folder of the built-in
  FTP server (`[Source] location`, empty = `Pictures\LPS-Basic`), the folder of another FTP program with
  `ftp_server = external`, or, with `location = ftp://...`, the cache of the downloaded photos (nothing is deleted on
  the NAS). Never a main folder (the root of a disk, your user folder). Only photo files (JPEG, HEIC, RAW such as
  NEF, and the types in `extensions`), also in sub-folders; other files are kept. Deleted photos cannot be recovered
  (they do not go to the Recycle Bin); the photo on the screen stays until the next one arrives.
- **Export** saves the saved settings to a text file: **Save to this device** (the phone or computer of the
  browser) suggests the name
  `LPS-Basic_Settings_20261231_153000.ini` (date and time) and, where the browser allows it (Chrome or Edge on a
  computer, also on this PC), asks where to save it; otherwise the file goes to the browser's downloads. **Save a
  copy on** the device puts it in the folder `lps-basic-exports` next to `lps-basic.ini` (the newest 20 copies are
  kept). The file holds the passwords of the settings: keep it safe.
- **Import** reads a settings file: one chosen on this device (**Choose a file on this device**), or one of the copies saved on the device.
  It is checked at once and its settings are shown in the form, with any errors on their fields (a file with
  problems the form cannot show, such as a misspelt name, opens in expert mode). **Delete** next to a copy removes it
  from the device. Nothing changes until Save. If the
  imported file has another `[Web] password`, the browser asks for that one after saving.
- **Devices** lists the Live Photo Show programs found on the same network in a second or two: other Raspberry Pis,
  Windows PCs and phones with Live Photo Show Basic or Send, each with its name, version and a link to its settings
  page (each page asks for its own password). A device is listed while its settings page is on the network (on
  from the start). It uses UDP port 48080 on the local network only.
- **Copy the settings to these devices** (in the Devices list, when it finds other Windows PCs): sends the
  saved settings of this device to the ones you tick, with their page password (one for all; empty =
  livephotoshow). Each device checks them and saves them only without errors; the list says for each one whether
  they were copied, already the same, refused (with the reason) or not reached. Not copied: the name of each
  device, where its photos come from, its network, its screen or window, and its page settings (the page
  password only if you tick "Also give them the page password").
- The line under the title shows the **free space** where the photos are stored. Below "Low space warning below"
  (in GB on the page; `[Web] low_space_warning_mb` in the file, default 2048 MB = 2 GB, about 100 - 200 photos; 0 = off) it turns red and a warning appears over the page, with a
  shortcut to Delete photos. The warning is shown only on this page, never on the display that the guests see.
- **Battery** (only on a notebook): on its charger all is well. On battery, the page warns at 30% (a red line at
  the top and a message once), and at 15% the display also shows a **blinking box** over the photos or the start
  screen, with the battery level, the time left and what to do (connect the charger, lower the brightness). The box
  shows for a minute every three minutes, all the time at 5% or below, and disappears on the charger. Both levels
  are in "Battery of this notebook" (`[Battery] page_warning`, `screen_warning`; 0 = never).
- The title shows the name of the device (`[Display] device_name`, empty = the name of the PC) and the version, to
  tell several devices apart.

The page uses port 80; if another program uses it (for example IIS), the next free port is used and the start
screen shows the address with that port. `[Web] editor = false` switches the page off. If the PC has several
networks, the QR code holds the first address shown: if the phone cannot open it, type the other one.

**Updating from an older version:** at its first start the new version adds the new settings and comments to your
`lps-basic.ini` and keeps all your values (the old file is kept as `lps-basic.ini.previous`; the start screen says
so). A file from before the settings page gets the page password `livephotoshow`; a password you chose is kept.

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
| `LPS-Basic.exe` | `C:\Program Files\LPS-Basic` (installed) or the folder of the zip copy | the program |
| `lps-basic.ini` | `C:\ProgramData\LPS-Basic` (installed) or next to `LPS-Basic.exe` (zip copy) | settings |
| `lps-basic.ini.previous` | next to `lps-basic.ini` | the settings before the last Save in the browser |
| `lps-basic.log` | next to `lps-basic.ini` | what happened: uploads, addresses, photos shown or refused and why (at most 2 x 1 MB) |
| received photos | `Pictures\LPS-Basic` or `[Source] location` | the photos stay there after the show |
| downloaded photos | `%LOCALAPPDATA%\LPS-Basic\remote-cache` | only with `location = ftp://...`: the last 10, emptied at every start |

To remove the installed program: Windows Settings > Apps > Installed apps > **Live Photo Show Basic** > Uninstall (it
also removes the firewall rule; the settings in `C:\ProgramData\LPS-Basic` and the photos stay). To remove the zip
copy: delete its folder, the received photos if you do not need them, and the firewall rule
"Live Photo Show Basic" (Windows Defender Firewall > Advanced settings > Inbound rules). If you used Setup B, set the
adapter back to "Obtain an IP address automatically".

## Troubleshooting

| What you see | What to do |
|---|---|
| "Windows protected your PC" | **More info** > **Run anyway** (the program is not signed with a paid certificate) |
| start screen shows no address, or "(no network)" | the PC is not connected to the router: check cable / Wi-Fi |
| port 21 is already used by another program | run `setup-network.ps1 -StopIisFtp`, or set another `[FTP server] port` and the same port in the camera |
| camera has Wi-Fi but never connects | server address in the camera = PC address on the start screen; firewall rule: run the installer again (keep the firewall task checked), or with the zip copy `setup-network.ps1` (also after moving the program) |
| worked yesterday, not today | the router gave the PC another address: compare the start screen with the camera; reserve a fixed address for the PC in the router |
| FTP login refused | user/password in the camera differ from `[FTP server]` |
| photos arrive but are not shown | the camera sends RAW only: send JPEG or HEIF; check `[Source] extensions` |
| HEIC photos are not shown | add `heic, heif, hif` to `[Source] extensions` (the default is `jpg, jpeg`) and install "HEIF Image Extensions" and "HEVC Video Extensions" from the Microsoft Store |
| window "lps-basic.ini has errors" | correct the lines listed and save: the program starts by itself |
| Setup B: "adapter ... gets its address from another DHCP server" | the adapter has no fixed address: run `setup-network.ps1 -Adapter ...` |
| Setup B: "this PC has no address 192.168.50.1 yet" | access point not connected or switched off, or the fixed address is not set |
| Setup B: camera gets no address | the access point's own DHCP is still on, or the camera is on another Wi-Fi |

More help: [SUPPORT.md](../SUPPORT.md). Scope and technical decisions: [WINDOWS-V01-SCOPE.md](WINDOWS-V01-SCOPE.md).
