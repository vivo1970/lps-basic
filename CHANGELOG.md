# Changelog

All notable changes to Live Photo Show Basic are documented in this file.

## [1.0.0] - 2027-01-02

The first complete version. New: Live Photo Show Manager for Windows and Linux (all devices on the network, their
state, settings copied between them, also of another kind); Android from version 5.

### Added

- **Live Photo Show Manager** for Windows (`LPS-Manager.exe`) and Linux (`lps-manager`, Python 3), a separate
  download: it finds the Live Photo Show devices on the network by itself (also a device added by its address) and
  shows them in a page of the browser of the PC: kind, version, settings problems, photos, free space, battery, a link
  to each settings page and Restart. **Copy settings** sends the settings you choose from one device to others, also
  of another kind: each device gets only the settings it also has, checks them, and the ones it refuses stay as they
  are there (named in the result). One page password for all devices, a device with its own one asks for it; the
  passwords stay in the page only. The program answers only on the PC and only to the page it opened
  (`docs/MANAGER-USER-GUIDE.md`).
- **Android 5 and later** (was 9): tested on a tablet with Android 5.0.2. Before Android 9 the photos are read with
  BitmapFactory, turned by their EXIF orientation and decoded smaller when memory is short; HEIC photos are shown
  from Android 9 only (set the camera to JPEG). Launcher icons for Android 5 to 7.
- **Settings as text when the WebView is too old**: the settings page needs Android System WebView 86 or later (on
  Android 7 to 9: Chrome); with an older one the plain text editor opens, saying so, and the page still opens from a
  computer on the network.

### Fixed

- **Copy the settings to other devices**: "Full screen" and "Hide the mouse pointer" are no longer copied, like the
  other screen and window settings (copying from a Pi in a window made the other Pi show the photos in a window).
- **Settings page**: the chosen option of a group is highlighted also in older browsers and WebViews; the Restart
  button no longer covers the other buttons on screens 600 to 760 pixels wide (tablets).
- **Android**: the back button and gesture of Android 13 and later on the settings page.
- **Raspberry Pi setup**: at the end it gives the page password `livephotoshow` (not the Wi-Fi password); without a
  USB Wi-Fi adapter it says whether the built-in Wi-Fi has 5 GHz (3 Model B+, 4, 5) instead of always "2.4 GHz".

## [0.3.5] - 2027-01-02

All editions: the Devices list and copying the settings to other devices, Export / Import to another device, Delete
photos also with another FTP program. Android: from Android 9, battery warnings, a Home button. Raspberry Pi: waits
for the screen.

### Added

- **Devices** on the settings page (every edition): the Live Photo Show programs on the same network (other
  Raspberry Pis, Windows PCs, phones with Live Photo Show Basic or Send), each with its name, version and a link to
  its settings page. A device is listed while its settings page is on the network; each page asks for its own
  password. UDP port 48080, local network only (`docs/SETTINGS-DESIGN.md`, section 8).

- **Copy the settings to other devices** (every edition), from the Devices list: the saved settings go to the
  devices of the same kind that you tick (Pi to Pi, Windows to Windows, phone to phone), with their page password.
  Each device checks them and saves them only without errors; the page shows the result for each one (copied,
  already the same, refused with the reason, wrong password, not reached). Not copied: the name of each device,
  where its photos come from, its network and hotspot, its screen or window, and the page settings (the page
  password only if you tick it). `POST /api/copy` (`docs/SETTINGS-DESIGN.md`, section 8).

- **Android: low battery warnings.** While the battery runs down (not while it charges), the settings page warns at
  30% and, at 15%, the screen also shows a blinking box over the photos or the start screen with the battery level,
  the time left when it can be estimated, whether the charger is too weak, and what to do. The box shows for a minute
  every three minutes (always at 5% or below). New section `[Battery]`: `page_warning`, `screen_warning` (percent,
  0 = never); `/api/battery` on the settings page.

- **Windows on a notebook: the same battery warnings** (on battery: the page at 30%, the blinking box at 15%), with
  the time left from Windows. A PC without a battery shows nothing.

- **The settings page shows the name of the device being set up as its title** (every edition, and Live Photo
  Show Send), large at the top, with the program and its version below; it follows a new name after Save.

- **Android 9 (Pie)**: the app now runs from Android 9 (before: Android 10). Android 9 has no folder column in its
  photo library, so the photos of Camera Port's folder are found by their file path there; the settings page leaves
  the bars alone (they do not overlap there). Delete photos in Camera Port's folder needs Android 11 or later.
  Tested on a Huawei Y6 2019 (Android 9): photos from a folder, the built-in FTP server, the settings page, Delete
  photos, Home.

### Fixed

- A test of the settings page port failed at random when the system gave a port just below 50000: the FTP passive
  ports 50000 - 50100 left no free candidate. The test now keeps them apart.
- **Devices** listed this device once for each of its networks (a Windows PC with virtual network adapters five
  times): now once, with the address of its main network (every edition, and Live Photo Show Send).
- Raspberry Pi: the settings page service could not read the addresses of the Pi ("ip addr" needs netlink), so the
  Devices list did not mark the Pi as this device and searched only through one network (phones on the Wi-Fi of
  the Pi were missed). `setup-pi.sh` now allows it, and the Pi recognises its own addresses also without it.
- **Raspberry Pi: black screen after a restart of the player** when the screen had stopped answering on HDMI (in
  standby, or on another input): the player failed every few seconds until the screen came back. Now it waits
  calmly for a screen (one line in the log every 5 minutes) and starts by itself, and `setup-pi.sh` keeps the HDMI
  screen on for Linux (`video=HDMI-A-1:<mode>@60D` in `cmdline.txt`, the mode the screen uses during the setup, at
  most 1920x1080; only when a screen answers then; a restart of the Pi is needed).

### Changed

- **One starting page password on every device: `livephotoshow`.** The settings page answers on the network from
  the start (Android too), with this password; the start screen and the form remind you to change it, because
  everyone can know it. The page password may now be 4 to 64 characters of any kind (accented letters, symbols,
  spaces). An empty `[Web] password` means `livephotoshow`: on Android and Windows the page is then on the network,
  on the Raspberry Pi it no longer uses the Wi-Fi password. Windows no longer makes a random password at the first
  start. A password you chose is kept.
- **Export and Import** (every edition): in the Android app, **Send to another device** opens the Android share
  menu (e-mail, Google Drive, another cloud, Bluetooth...) instead of saving in another folder of the same phone;
  in a browser the button is **Save to this device**. Import: **Choose a file on this device**, and a **Delete**
  button next to each copy saved on the device (after a confirmation). In the Android app the questions of the page
  are the app's own dialogs, without the page address above them.
- **Android: a Home button** (a house) at the top left of the settings page closes it and goes back to the main
  screen of the app, after asking when there are changes not saved.
- **Delete photos also with another FTP program** (`ftp_server = external`, every edition): the photos in the folder
  where the other program stores them (Camera Port's `DCIM/CameraPort` on Android) are deleted too, with the same
  rules (only photo files, also in sub-folders) and after the same confirmation. On Android those photos belong to
  the other app: Android asks once more on the phone, so they are deleted from the settings page on the phone only
  (Android 11 and later); a computer's page says so. Never in a main folder (the root of a disk, the home folder;
  on Android `DCIM`, `Pictures`... and the camera's `DCIM/Camera`). When nothing can be deleted, the reason now
  appears in a box instead of the status line.

## [0.3.4] - 2026-12-31

All editions: the settings page is a form on Android, Windows and the Raspberry Pi / Linux.

### Added

- **Android: the settings page is a form**, the same as on Windows and the Raspberry Pi: long-press the screen. Each
  setting with an explanation and the right field, checked while typing, problems shown on their fields, Save only
  when everything is correct (only the changed values are written, comments kept), then the player starts again.
  Expert mode (the whole file), Defaults, Restart, Delete photos and the free space. **Export** uses the Android Save
  dialog, **Import** the file chooser; Back asks before leaving with changes not saved.
- The settings page **from a computer or another phone** on the same network, with a page password (new `[Web]`
  section: `editor`, `password`, `port` (default 8081, because 8080 is the page of Live Photo Show Send),
  `low_space_warning_mb`). The start screen shows its address and an orange **Settings** QR code. Without a password
  the page opens only in the app.
- The form on Android: "Photo storage FTP server" first (External - Camera Port or another FTP app, the default;
  Builtin; or another FTP server such as a NAS), the hotspot name and password for the Wi-Fi QR code, the screen
  orientation, HEIC / HEIF in the photo types.
- Design of the settings through a web form for all editions and Live Photo Show Send (`docs/SETTINGS-DESIGN.md`):
  settings schema, problems attached to their setting, the same HTTP API and form page everywhere, expert mode kept.
- **Raspberry Pi / Linux: the settings page is a form.** Each setting with an explanation and the right field
  (switch, list, check boxes, number, password with Show), the less used ones folded under "More settings", settings
  not used with the other choices greyed out with the reason. Checked while typing with the rules of the program: a
  wrong value is shown on its field with what can be written, two settings that cannot go together are shown on both
  with one explanation, and Save stays off until every error is corrected. Save writes only the changed values
  (comments kept); a save by someone else meanwhile is detected instead of overwritten. Expert mode shows the whole
  file as before (Check, Save, errors that jump to their line). Defaults, Delete photos and the free space stay.
- Settings form for photographers: "Photo storage FTP server" first, as a choice Builtin / External, with the name or
  IP address and the FTP folder of the external FTP server as two fields (written as `ftp://name/folder`); with
  "External - Another FTP server", a choice between "FTP server on the network" and "Folder of an FTP program on
  this PC / computer / Raspberry Pi" (another FTP program on the same device: its folder is read directly); sliders next
  to the numbers (window size, transition, start problems, address time, low space, file check, largest photo);
  a colour picker for the background (saturation and brightness square, hue bar); menus for the screen
  (Primary / Secondary) and the gateway (Self / None / Other, with its address); explanations on separate lines;
  "Hide the mouse pointer" next to Full screen and only with Full screen on; settings not in use cannot be changed.
  The low space warning is shown in GB.
- **Export** suggests the file name `LPS-Basic_Settings_YYYYMMDD_HHMMSS.ini` and asks where to save it where the
  browser allows (otherwise the browser's downloads). **Import** checks the file and shows its settings in the
  form with any errors on their fields (in expert mode when the form cannot show a problem); nothing is saved
  until Save.
- Raspberry Pi: **an external access point with the Pi's DHCP server** (`ap_wifi = external`,
  `dhcp_server = builtin`): the access point on the Ethernet port, the Pi gives the addresses there (address
  `server_address`, empty = 192.168.50.1), but only when no other DHCP server (a router) answers on that port.
- Raspberry Pi settings page: the setup given by the network choices (the Pi alone, a router, an access point
  without DHCP) with what it needs; the Wi-Fi adapters found now, and a warning when a choice needs one that is
  missing (for example a second network with only the internal Wi-Fi). With an external Wi-Fi the second Wi-Fi
  block is called "Wi-Fi of the Pi: join a router or access point" (with only the internal Wi-Fi it is the only
  one), otherwise "Other Wi-Fi adapter of the Pi". The list of adapters shows what each one supports (5 GHz or not,
  read from the adapter: the internal Wi-Fi of a Raspberry Pi 3 B+, 4 or 5 has 5 GHz too, and makes the network for
  the cameras at 5 GHz without a USB adapter - tested on a 3 B+) and what it does now,
  with a Check again button after plugging an adapter in. Channel and Wi-Fi adapter are lists (Auto first and the
  channels of the chosen band; auto, wlan0, wlan1 with what they are now, or Write your own). With only one Wi-Fi
  adapter, which makes the network for the cameras, the block of the other adapter cannot be changed. The guide explains the three setups and what works with the internal Wi-Fi only.
- **Windows: the settings page is the same form** as on the Raspberry Pi (embedded in the program with the schema),
  with Windows texts, its built-in DHCP server (Setup A / Setup B shown by the choice, the DHCP card and its rules),
  HEIC types, Export / Import, Restart, expert mode. `Config.cs` gives each problem with its section, key, line and
  code (`Config.Check`); `SettingsSchema.cs` reads the schema like `settings_schema.py`, and `windows/tests/SchemaTests.cs`
  keeps the schema and the Windows parser in agreement. Schema attribute `overrides` for what differs on one platform.
- Settings schema `linux/lpsbasic/settings-schema.json` (every setting: type, range, default per platform,
  explanation, examples; 17 rules between settings) and the API `/api/info`, `/api/schema`, `/api/values`,
  `/api/validate`, `/api/save`, `/api/text`, `/api/save-text`. `config.check` gives each problem with its section,
  key, line and a code (the id of the rule for problems between settings); tests keep the schema and the parser in
  agreement (defaults, ranges, choices, every rule).

### Changed

- Android: the plain text editor of the settings is used only when the settings page cannot start.
- With the built-in FTP server, `[Source] location` must be a folder that already exists (before, any path was
  accepted and created at start). Empty is still the LPS-Basic folder inside the Pictures folder.
- The settings page has Save instead of "Save & Restart", and a separate **Restart** button (bottom right): the
  program starts again with the saved settings, the Wi-Fi network stays on (`/api/restart`). Save in expert mode
  without changes writes nothing (before, it restarted the program and the Wi-Fi network). POST requests of the
  page are accepted with the header `X-LPS: 1` too.
- `[DHCP server] router` defaults to `none` (was `self`), on the Raspberry Pi and Windows: phones on the camera network
  keep using their mobile data for the Internet. An empty `router` is now an error.
- Windows: Save without changes writes nothing and does not restart the program (before, "Save & Restart" always
  restarted it).

### Removed

- `linux/lpsbasic/settings.html`, the text-editor page of 0.3.3 (expert mode of the form replaces it).
- `[Transition] duration_ms` up to 10000 (was 5000), on all editions.
- Raspberry Pi texts: the two Wi-Fi blocks are "Wi-Fi network for the cameras (made by the Pi)", made by the USB
  adapter (external) when plugged in, otherwise by the internal Wi-Fi, and "Other Wi-Fi adapter of the Pi".

## [0.3.3] - 2026-12-30

### Added

- Start screen: coloured QR code cards, each with its title and captions, side by side and moving against burn-in
  like the rest: **Wi-Fi** (blue, standard Wi-Fi QR code: Raspberry Pi access point; Android: the new optional
  `[Hotspot] ssid` and `password`), **LPS Send** (green, `ftp://` with the built-in FTP server's address, port, user
  and password, read by Live Photo Show Send) and **Settings** (orange, the settings page).
- Minimum screen: **720 pixels on the short side** (1280 x 720, or 720 x 1280 turned). A smaller screen shows a
  notice on the start screen; `window_width` and `window_height` are at least 720.

### Changed

- The start screen is laid out in proportion to the short side of the screen on all three editions (text, logo,
  QR codes from a third down to a fifth of the short side on the Raspberry Pi): the same look from 1280 x 720 up,
  also turned. Windows: text, QR codes and card text a quarter smaller (a PC screen is seen from near). Android:
  text half again as large, QR codes a quarter smaller, card text as on the Pi; the phone's font size setting no
  longer changes it.
- Raspberry Pi and Windows: the QR cards form two blocks (Wi-Fi and LPS Send, and Settings) that also move
  sideways against burn-in, from the middle one to the right and the other to the left.
- Windows: the note "The settings file was updated to this version" goes to the log only, no longer on the start
  screen (a failed update is still shown).
- A text taller than its band scrolls inside the band only, never over the logo or behind the QR codes.
- Windows: `window_width` x `window_height` is the inside of the window (as on Linux), the frame comes around it.

## [0.3.2] - 2026-12-28

### Added

- Raspberry Pi, `[Second Wi-Fi]` with `mode = client`: `address` empty = the address comes from the DHCP server of
  the joined network (as before, now explained in the settings file); a fixed address there instead (without using
  that network for the Internet).
- Raspberry Pi, `[Second Wi-Fi]` with `mode = access_point`: new setting `fallback_address = 192.168.51.1`, the Pi's
  address on the second network while `address` is empty (before: a fixed 192.168.51.1).

### Changed

- **Android: `ftp_server = external` is the default** (Camera Port on the phone); `location` empty with
  `ftp_server = external` now means `DCIM/CameraPort`, the folder of Camera Port (before: an error asking for a
  location). The app's own FTP server stays available with `ftp_server = builtin`.
- Raspberry Pi: `[Second Wi-Fi] ssid` default `LPS-WiFi-2` (the name of the second network with `mode =
  access_point`; with `mode = client` write your network's name).

## [0.3.1] - 2026-12-28

### Added

- **Windows installer** `LPS-Basic-<version>-windows-setup.exe` (Inno Setup): guided installation that shows each
  step and asks for confirmation, with nothing to type; the first page has links to the project on GitHub, the
  e-mail address and the website. It installs the program in `C:\Program Files\LPS-Basic`,
  creates the settings file in `C:\ProgramData\LPS-Basic` (one file for all users of the PC, writable by them), adds
  the Windows Firewall rule (task, checked by default), and Start menu shortcuts for the program, the settings file
  and the user guide (desktop shortcut optional). Updating keeps the settings; uninstalling (Windows Settings > Apps)
  removes the program, the shortcuts and the firewall rule and keeps the settings and the photos. The zip without
  installation stays available.

- **`[Display] device_name`** (all platforms): a name to tell several devices apart, at most 40 characters; empty = the
  name of the PC, the Pi's host name or the phone's name. Shown on the start screen and on the settings page.
- **Settings page (Windows, Raspberry Pi / Linux): Export and Import** of the settings file. Export: download to the
  phone or computer that shows the page, or a copy saved on the device (folder `lps-basic-exports` next to
  `lps-basic.ini`, the newest 20 are kept). Import: a file of the phone or computer, or one of the copies saved on the
  device, loaded into the editor and checked; nothing changes until Save & Restart.
- **Settings page: free space** where the photos are stored, and a warning over the page (only there, never on the
  display) below `[Web] low_space_warning_mb` (default 2048 = 2 GB; 0 = off), with a shortcut to Delete photos.
- **Window title** with `fullscreen = false`: the device name and the addresses and ports of the FTP server and of the
  settings page, for example `Live Photo Show Basic - Studio PC - FTP 192.168.1.20:21 - Web 192.168.1.20:80`. On
  Windows the title bar is black with white text (Windows 11; dark on Windows 10). On a Linux desktop the colours of
  the title bar are chosen by the desktop.
- **Moving start screen** (all platforms), against burn-in of screens that show it for a long time: the logo
  scrolls without stopping through the band at the top (it leaves on the right and comes back on the left, about
  40 seconds across); the text with the contact address and the QR codes move up and down to the ends of their space
  in steps (8 seconds still, 4 seconds of slow movement, 4 steps from one end to the other), text and QR codes in
  opposite directions. A text taller than the screen scrolls the same way, so its hidden part shows too. It stops
  while photos are shown.
- Android: the phone's name on its own line below the program name on the start screen.
- **Raspberry Pi: `channel = auto`** (new default for `[AccessPoint]` and `[Second Wi-Fi]`; also an empty
  `channel`): at every start of the Wi-Fi network the Pi scans the networks around and takes the least busy channel
  (signal strength of each network and how much its channel overlaps: 1, 6 or 11 at 2.4 GHz, 36 - 48 at 5 GHz, no
  radar channels); the second network keeps away from the first. The start screen shows "channel N chosen
  automatically", the log the measurements; if the scan fails, channel 36 or 6 as before. A number still fixes the
  channel.
- JPEG photos with an HDR gain map (Ultra HDR, MPO) are shown as their normal (SDR) image on every platform, also
  while the gain map is still uploading (checked by new tests).
- **Raspberry Pi: the system log is kept across restarts** (`setup-pi.sh`; Raspberry Pi OS keeps it in memory only),
  so the cause of an unexpected restart can be read afterwards with `journalctl -b -1` (power cut, low voltage, freeze
  and watchdog restart). It never takes more than 50 MB, leaves at least 500 MB free and keeps at most 3 months; the
  system deletes the oldest part by itself. `setup-pi.sh --remove` goes back to the Raspberry Pi OS setting. The user
  guide explains how to read it.

### Changed

- Windows: an installed program (under Program Files) uses `C:\ProgramData\LPS-Basic\lps-basic.ini`; a settings file
  next to `LPS-Basic.exe` still wins (zip copy). The log file `lps-basic.log` is written next to the settings file.
- **`[Source] folder` is now `[Source] location`** (all platforms): it can be a folder or an `ftp://` address. Files
  of 0.3.0 and earlier keep working: `folder` is read as `location`, and on Windows and the Raspberry Pi / Linux the
  settings file is rewritten with the new name at the next start. Both names in one file are an error that says which
  one to keep.
- **`include_subfolders = true` is the new default** (all platforms), for cameras that upload into folders they
  create (one per day, `DCIM/100XXXXX`, ...). Sub-folders are watched up to 8 levels down on every platform and for
  every photo source (before: no limit for a folder of the PC/device and for Camera Port); folders whose name starts
  with "." are skipped; a sub-folder that cannot be read no longer stops the whole scan. Existing settings files keep
  their value.
- Android: `stability_ms` default 500 (was 300), as on Windows and the Raspberry Pi.
- `extensions` default `jpg, jpeg` on every platform (Windows and Android had `jpg, jpeg, heic, heif, hif`): add
  `heic, heif, hif` to show HEIC/HEIF photos. Existing settings files keep their value.
- Settings file: `[Web] editor` explains what `true` (settings page on) and `false` (no page) mean.

## [0.3.0] - 2026-12-28

### Added

- **Android: built-in FTP server** (`[Services] ftp_server = builtin`, now the default for new settings files): the
  camera uploads directly to Live Photo Show Basic, no other app needed. `[FTP server]` section as on Windows and the
  Raspberry Pi (`port` 2121 - Android apps cannot use ports below 1024 -, `user`, `password`, `passive_ports`,
  `max_connections`). Photos are written under a hidden temporary name and get their real name only when complete;
  they are stored in `Android/data/com.andreavivoda.lps.basic/files/Received`. The start screen shows the camera's
  FTP settings (phone address, port, user, password) and the last FTP events. The server runs while the app is on
  the screen; no photo permission is needed in this mode.
- **Android: photos from another FTP server** (`[Source] folder = ftp://host[:port]/path` with `remote_user` and
  `remote_password`, for example a NAS), as on Windows and the Raspberry Pi: the newest new photo is downloaded,
  checked and shown; nothing is changed on the server.
- Android: Camera Port stays available (`ftp_server = external`, `folder = DCIM/CameraPort`); the photo permission
  is asked for in this mode only. Settings files of version 0.2.0 keep working unchanged.
- Android: a test build (`assembleDebug`) installs next to the real app as "LPS Basic test" with its own settings.
- **All platforms: "Delete photos"** (settings page in the browser on Windows and the Raspberry Pi / Linux, settings
  screen on Android): after a confirmation that shows how many photos and how much space, deletes the photos stored
  by Live Photo Show Basic, to free space. Only the program's own folders (the built-in FTP server's folder, or the
  cache of the photos downloaded with `folder = ftp://...`) and only photo files (JPEG, HEIC, RAW and the types in
  `extensions`), also in sub-folders; other files, uploads in progress and the folder of another FTP program are
  never touched. On the Raspberry Pi the deletion runs as the player's user (`lps-basic-photos@.service`), because
  the settings page service cannot open the home folders.

### Changed

- Settings page in the browser (Windows, Raspberry Pi / Linux): the logo in the header, before the name and the
  path of the settings file.
- The contact address info@andreavivoda.com is a link to the website https://www.andreavivoda.com/ (where one can
  also send an e-mail): on the start screen on Windows (click) and Android (tap), and at the top right of the
  settings page in the browser (Windows, Raspberry Pi / Linux). The Raspberry Pi's screen has no pointer: there the
  address stays plain text.
- **Save & Restart** replaces Save and Restart on the settings page (Windows, Raspberry Pi / Linux) and Save on
  Android: saving always started the program again; pressed without changes it simply restarts.

### Update notes

- Raspberry Pi: extract the new version and run `sudo ./setup-pi.sh` again (it installs the new
  `lps-basic-photos@.service` used by "Delete photos"); the settings file and the photos are kept.
- Android: settings files of 0.2.0 keep using Camera Port; to use the built-in FTP server, press **Defaults** in the
  settings (or set `ftp_server = builtin` and leave `folder` empty).

## [0.2.0] - 2026-12-28

### Added

- **Raspberry Pi / Linux** (`linux/`, first release): Python player with the same settings file, blocking check,
  photo selection, validation, orientation and transitions as Windows; JPEG only (HEIC/HEIF is refused on the
  Raspberry Pi until it is shown to work).
  - Raspberry Pi: own Wi-Fi network for the camera (hostapd, USB adapter such as the TP-Link Archer T2U Plus, falls
    back to the built-in Wi-Fi at 2.4 GHz), built-in DHCP (dnsmasq) and FTP server; settings file on the SD card's
    boot partition, errors shown on the screen, checked again by itself when the file is saved.
  - Settings page in the browser (`http://192.168.50.1` on the Pi's Wi-Fi, or the Pi's home address), password =
    the Wi-Fi password or `[Web] password`: Check, Save (never saves a file with errors, keeps the previous file),
    Defaults, Reload. The logo is the icon of the browser tab and of a home-screen shortcut.
    If `[Web] port` (80) is used by another program, the next free port is used and the start screen shows it.
    **Restart** button (the start screen appears again); **Undo changes** (was Reload) is active only after a change.
    QR codes on the start screen open the page: one for phones on the Pi's Wi-Fi, one for phones on the home network
    (the start screen lists the Pi's addresses on all its networks).
    On phones the page fits the visible screen: the buttons are never hidden under the browser bar or cut off.
  - Start screen with the Wi-Fi and FTP passwords and the settings page address; GPU drawing on KMS/DRM (OpenGL ES).
  - `[Second Wi-Fi]` for the Pi's other Wi-Fi adapter (built-in Wi-Fi next to the USB adapter): `off` (left to
    Raspberry Pi OS), `client` (joins a home or venue Wi-Fi through NetworkManager, e.g. to reach a NAS) or
    `access_point` (a second camera network at 2.4 GHz, 192.168.51.x, with its own DHCP range).
  - Only one copy of the player runs at a time (lock file `/run/lock/lps-basic.lock`): a copy started by hand while
    the service runs stops with a message instead of fighting for the screen and the FTP port.
  - Mouse pointer hidden on the Raspberry Pi (`hide_cursor = true`) also with `fullscreen = false`.
  - `setup-pi.sh`: installation on Raspberry Pi OS Lite, Archer T2U Plus driver (morrownr/8821au), start at power-on.
  - Release archive `LPS-Basic-<version>-linux.tar.gz`; tests on GitHub with the packages of Debian 12 and 13.
- **Windows**: the same settings page in the browser (`[Web]` section; its password is created at the first start and
  shown on the start screen), with the QR code on the start screen; Save and Restart start the program again.
- **Windows and Raspberry Pi / Linux**:
  - Settings sections renamed: `[FTP]` is now `[FTP server]`, `[DHCP]` is now `[DHCP server]` (files with the old
    names still work). `[Source]` explains the three ways to receive the photos.
  - `[FTP server] max_connections` (default 8): how many FTP clients may be connected to the built-in FTP server at the
    same time; further connections get "421 Too many connections" and appear on the start screen.
  - Photos from an FTP server on another device, for example a NAS: `[Source] folder = ftp://192.168.1.10/photos`
    with `remote_user` and `remote_password`. Only the newest new photo is downloaded (complete and valid) into a
    local cache folder; MLSD or LIST listings; sub-folders with `include_subfolders` (NAS recycle bins skipped).
- **All start screens** (Windows, Raspberry Pi / Linux, Android): the logo at the top, an empty line between the text
  lines, the contact address info@andreavivoda.com at the bottom; "DHCP server:" and "Password:" labels.
- **Windows**: the check against a second copy now comes first (before the settings file is updated or checked)
  and also covers copies started by other Windows users on the same PC.
- **Windows**: a settings file written by an older version is brought up to date at the first start (new settings
  and comments, all values kept, old file kept as `lps-basic.ini.previous`); a file without `[Web] password` gets
  one, so the settings page in the browser works after an update too.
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
