# Live Photo Show Basic for Raspberry Pi - user guide

A Raspberry Pi connected to a screen or projector becomes a self-contained box. It switches on and creates its own
Wi-Fi network. The camera joins that network and uploads each photo by FTP, and the newest photo appears full
screen. No router, no PC, no Internet.

```
 camera ))) Wi-Fi "LPS-Basic" ))) USB Wi-Fi adapter - Raspberry Pi 192.168.50.1 ---- HDMI ---- screen / projector
                                                      (Wi-Fi network, DHCP, FTP)
```

What you need:

- a **Raspberry Pi 3B** (3B+, 4 and 5 work too), a good power supply (2.5 A for a Pi 3B, 3 A for a Pi 4 or 5) and
  a microSD card of 16 GB or more;
- a screen or projector with an **HDMI** input and at least **720 pixels on the short side** (1280 x 720 or
  larger), and the HDMI cable;
- recommended: a **USB Wi-Fi adapter** with an external antenna, for example the **TP-Link Archer T2U Plus**, for
  more range. Without it the Pi's built-in Wi-Fi is used: shorter range, but also 5 GHz on the Raspberry Pi 3 Model
  B+, 4 and 5 (tested on a 3 Model B+); 2.4 GHz only on older models (Raspberry Pi 3 Model B, Zero W, Zero 2 W).
  The settings page shows what the adapters found support;
- a camera with FTP upload, set to send **JPEG** photos. HEIC/HEIF photos are not shown on the Raspberry Pi;
- once, for the installation: an Internet connection for the Pi (Ethernet cable to your router, or your home
  Wi-Fi) and a computer to prepare the microSD card.

## 1. Prepare the microSD card

1. On your computer install **Raspberry Pi Imager** (raspberrypi.com/software).
2. Choose: your Raspberry Pi model; operating system **Raspberry Pi OS (other) > Raspberry Pi OS Lite (64-bit)**;
   your microSD card.
3. When the Imager offers to customise the settings, choose **Edit settings** and set:
   - host name, for example `lps`;
   - user name and password (you need them for the installation);
   - optionally your home Wi-Fi (name, password, country), if the Pi will not use an Ethernet cable for the
     installation;
   - your time zone and keyboard layout;
   - in the **Services** tab: **Enable SSH** with password authentication (so that you can install from your
     computer).
4. Write the card, put it in the Pi, connect screen, Ethernet cable (or rely on your home Wi-Fi), the USB Wi-Fi
   adapter and finally the power supply.

## 2. Install Live Photo Show Basic

1. Wait one or two minutes after switching on. Log in: on the Pi with a keyboard, or from your computer with
   `ssh <user>@lps.local`. On Windows use PowerShell; type the password you chose.
2. Download and extract the program (replace `0.3.4` with the newest version on the Releases page):
   ```bash
   wget https://github.com/vivo1970/lps-basic/releases/download/v0.3.4/LPS-Basic-0.3.4-linux.tar.gz
   tar xzf LPS-Basic-0.3.4-linux.tar.gz
   cd LPS-Basic-0.3.4-linux
   ```
   Or install the newest development version from the source:
   `sudo apt install -y git && git clone https://github.com/vivo1970/lps-basic.git && cd lps-basic/linux/setup`.
3. Start the installation:
   ```bash
   sudo ./setup-pi.sh
   ```
   It asks for:
   - the **name of the Wi-Fi network** for the camera (Enter = `LPS-Basic`);
   - the **Wi-Fi password**, twice: 8 to 63 characters, without accented letters;
   - the **country code**, for example `IT`. It sets the Wi-Fi rules of your country.
4. The script installs the system packages, the program and the start at power-on. A current Raspberry Pi OS
   already contains the driver of the **Archer T2U Plus**. On an older system the script builds the driver itself:
   on a Pi 3B that takes **20 to 40 minutes**, so leave it running.
5. At the end, if the script says so, restart: `sudo reboot`.

From now on the Pi starts Live Photo Show Basic by itself at every power-on. You do not need the Ethernet cable
any more.

## 3. The start screen

After switching on, the screen shows the logo at the top, then (with an empty line between the lines):

```
Live Photo Show Basic 0.3.4   -   <device name>

Waiting for the first photo in /home/<user>/Pictures/LPS-Basic

Wi-Fi network for the camera:  LPS-Basic   Password: <Wi-Fi password>   (5 GHz, channel 36 chosen automatically, wlan1)

DHCP server: gives the camera an address from 192.168.50.100 to 192.168.50.199

Camera FTP settings:  server 192.168.50.1   port 21   user camera   password camera

Settings in the browser:  http://192.168.50.1  (Wi-Fi LPS-Basic)  or  http://192.168.1.20   (Password: livephotoshow, still the default: change it in the settings)

Settings: /boot/firmware/lps-basic.ini
```

and the contact address info@andreavivoda.com below them. On the settings page in the browser the same address,
top right, opens the website https://www.andreavivoda.com/ (where you can also send an e-mail).

Without a USB adapter it uses the built-in Wi-Fi: 5 GHz on the 3 Model B+, 4 and 5. When the Wi-Fi used has no
5 GHz, it says so and uses 2.4 GHz.

**QR codes** open the settings page (section 6). On the left, "Settings - Wi-Fi LPS-Basic": for a phone connected
to `LPS-Basic`. On the right, with the Pi's address on your home network (shown only when the Pi is connected to
it, by cable or Wi-Fi): for a phone on your home Wi-Fi. Point the phone's camera at the code that matches the
network the phone is on.

Nothing on the start screen stands still, so that a screen that shows it for hours does not keep a mark of it
(burn-in): the logo scrolls slowly through the band at the top, and the text and the QR codes move up and down in
small steps with a pause between them, in opposite directions.

The passwords are on the screen so that you can set up the camera without a computer. Anyone who can see the
screen can read them: if the screen is in a public place, show a start picture over it once the camera is set up
(`start_image` in `[Display]`), or change the passwords afterwards.

## 4. Set up the camera

1. **Wi-Fi:** in the camera's network menu, connect to the Wi-Fi network shown on the screen (`LPS-Basic`), with
   the password you chose. Address: **automatic (DHCP)**.
2. **FTP profile:**
   - server: `192.168.50.1`;
   - port: `21`;
   - user `camera`, password `camera` (change them in `[FTP server]` of the settings file, see section 6);
   - plain FTP (no SSL/TLS), **passive mode**;
   - destination folder: any; leave it empty if you can.
3. **What to send:** JPEG only (if the camera records RAW+JPEG, send the JPEG). Choose whether the camera sends
   every photo automatically or only the ones you select.
4. Connect. When the camera is on the Wi-Fi, the start screen shows it under "Connected to the Wi-Fi". When it
   logs in to the FTP server, the screen shows "Camera connected".

**If the camera does not find the network:** some cameras use only 2.4 GHz for Wi-Fi/FTP. Set the band to 2.4 GHz
on the settings page ("Wi-Fi network for the cameras", `[AccessPoint] band = 2.4`; section 6).

## 5. Shoot

Every new photo appears full screen a moment after the upload ends. During a burst the display jumps to the newest
photo. Photos already in the folder when the Pi starts are not shown (`show_existing_at_start = false`).

The photos stay on the microSD card in `Pictures/LPS-Basic`. Copy them away and delete them from time to time, so
that the card does not fill up.

## 6. Change the settings

All settings are in one text file, `lps-basic.ini`, on the microSD card's **boot partition**. There are three ways
to change it:

- **In a browser (smartphone, tablet, laptop):** connect to the Pi's Wi-Fi network (`LPS-Basic`) and open
  `http://192.168.50.1`. From your home network, open the Pi's home address, shown on the start screen (for example
  `http://192.168.1.20`). The browser asks
  for a user name and a password: any user name, and the **page password** (`[Web] password`). Every Live Photo
  Show device starts with **`livephotoshow`**: change it in the form ("This settings page" > Page password, 4 to 64
  characters of any kind), because everyone can know it; until then the start screen and the form remind you. Quicker: scan the QR code of the start screen for the phone's network. The page is a
  **form**:
  - Every setting has a short explanation and the right field: a switch, a choice of buttons or a list, check
    boxes, a number with a slider, a colour picker for the background, a password with **Show**. The settings used
    less often are folded under **More settings**. A setting that is not used with the other choices is grey and
    cannot be changed, with the reason ("Used only when ...").
  - **Photo storage FTP server** first: **Builtin** (the camera sends the photos to the Pi; the folder must already
    exist, empty = Pictures/LPS-Basic) or **External - Another FTP server**, with two choices:
    - **FTP server on the network**, such as a NAS: write its name or IP address, the **FTP folder** (for
      `ftp://192.168.1.10/photos`: `192.168.1.10` and `photos`), the user and the password;
    - **Folder of an FTP program on the Raspberry Pi** (or on this computer): write the folder where it stores the
      photos.
  - **Checked while you type**, with the same rules as the program. A wrong value is shown in red under its field,
    with what you can write ("Write a port number from 1 to 65535"). Two settings that cannot go together are shown
    on both, with one explanation (for example: the page port is one of the ports of the FTP server).
    All the problems are also listed at the top. **Save** stays off until every error is corrected: a wrong
    setting is **never saved**.
  - **Save** saves only what you changed (the comments of the file stay). Live Photo Show Basic then starts again
    with the new settings: the display shows the start screen with its addresses and the QR codes. The previous
    file is kept as `lps-basic.ini.previous`. If someone else saved the settings meanwhile (another phone or
    computer), the page says so and shows the new settings, instead of overwriting them.
  - **Undo** throws away what you changed and shows the saved settings again.
  - **Defaults** loads the default settings (keeping the Wi-Fi name, the Wi-Fi password, the country and the page
    password). Nothing changes until you press Save.
  - **Expert mode** shows the whole file, with the explanations as comments, as in earlier versions. **Check** lists
    the errors with their line numbers (tap one to jump to its line); **Save** saves only a file without errors.
    **Form** goes back to the form.
  - **Restart** (bottom right) starts Live Photo Show Basic again with the saved settings, after a confirmation:
    useful if something seems stuck. The display shows the start screen until the next photo arrives; the Wi-Fi
    network stays on, so the phones and the camera stay connected. Changes not saved yet are not used.
  - **Delete photos** deletes the photos stored by Live Photo Show Basic, to free space on the microSD card: it
    shows how many photos and how much space, and asks for confirmation. The folder of the photos shown is touched:
    the folder of the built-in FTP server (`[Source] location`, empty = `~/Pictures/LPS-Basic`), the folder of
    another FTP program with `ftp_server = external`, or, with `location = ftp://...`, the cache of the downloaded
    photos (nothing is deleted on the NAS). Never a main folder (`/`, the home folder). Only photo files (JPEG, HEIC,
    RAW such as NEF, and the types in `extensions`), also in sub-folders; other files are kept. Deleted photos cannot
    be recovered; the photo on the display stays until the next one arrives.
  - **Export** saves the saved settings to a text file: **Save to this device** (the phone or computer of the
    browser) suggests the name
    `LPS-Basic_Settings_20261230_153000.ini` (date and time) and, where the browser allows it (Chrome or Edge on a
    computer), asks where to save it; otherwise the file goes to the browser's downloads. **Save a copy on** the
    device puts it in the folder `lps-basic-exports` next to `lps-basic.ini` (the newest 20 copies are kept). The
    file holds the passwords of the settings: keep it safe.
  - **Import** reads a settings file: one chosen on this device (**Choose a file on this device**), or one of the copies saved on the
    device. It is checked at once and its settings are shown in the form, with any errors on their fields (a file
    with problems the form cannot show, such as a misspelt name, opens in expert mode). Nothing changes until Save.
    If the imported file has another page password, the browser asks for that one after saving. **Delete** next to
    a copy removes it from the device.
  - **Devices** lists the Live Photo Show programs found on the same network in a second or two: other Raspberry Pis,
    Windows PCs and phones with Live Photo Show Basic or Send, each with its name, version and a link to its settings
    page (each page asks for its own password). A device is listed while its settings page is on the network (on
    from the start). It uses UDP port 48080 on the local network only.
  - **Copy the settings to these devices** (in the Devices list, when it finds other Raspberry Pis): sends the
    saved settings of this device to the ones you tick, with their page password (one for all; empty =
    livephotoshow). Each device checks them and saves them only without errors; the list says for each one whether
    they were copied, already the same, refused (with the reason) or not reached. Not copied: the name of each
    device, where its photos come from, its network, its screen or window, and its page settings (the page
    password only if you tick "Also give them the page password").
  - The line under the title shows the **free space** where the photos are stored. Below "Low space warning below"
    (in GB on the page; `[Web] low_space_warning_mb` in the file, default 2048 MB = 2 GB = about 100 - 200 photos;
    0 = off) it turns red and a warning
    appears over the page, with a shortcut to Delete photos. The warning is shown only on this page, never on the
    display that the guests see.
  - The title shows the name of the device (`[Display] device_name`, empty = the Pi's host name) and the version,
    to tell several devices apart.

  After a change of the Wi-Fi name or password your phone loses the connection: connect again to the new network.
- **On a computer:** switch the Pi off, put the microSD card into your computer and open the drive called
  `bootfs`. Edit `lps-basic.ini` with a text editor (Notepad, TextEdit), save, put the card back.
- **Over SSH:** `sudo nano /boot/firmware/lps-basic.ini`, then save with Ctrl+O, Enter and exit with Ctrl+X. You
  can also do this in the field: connect your laptop to the Pi's Wi-Fi network (`LPS-Basic`), then
  `ssh <user>@192.168.50.1`.

The program checks the file again by itself a few seconds after it is saved. You do not need to restart.

The settings you may want to change:

| Section | Setting | Meaning |
|---|---|---|
| `[AccessPoint]` | `ssid`, `password` | name and password of the Wi-Fi network for the camera |
| `[AccessPoint]` | `band`, `channel` | `5` (channels 36, 40, 44, 48) or `2.4` (channels 1 to 13). `channel = auto` (the default): the least busy channel, see below |
| `[AccessPoint]` | `country` | two-letter country code |
| `[Second Wi-Fi]` | `mode`, `ssid`, `password` | the Pi's other Wi-Fi adapter: `off`, `client` (joins your home or venue Wi-Fi) or `access_point` (a second camera network at 2.4 GHz); see below |
| `[FTP server]` | `user`, `password` | what the camera's FTP profile uses |
| `[FTP server]` | `max_connections` | how many FTP clients may be connected at the same time (default 8) |
| `[Transition]` | `type`, `duration_ms` | CUT, FADE, SLIDE_LEFT, SLIDE_RIGHT, SLIDE_UP, SLIDE_DOWN or RANDOM |
| `[Display]` | `screen_rotation` | 90, 180, 270 for a screen or projector mounted turned |
| `[Display]` | `match_screen_orientation` | turn portrait photos to fill a landscape screen |
| `[Display]` | `background_color` | colour around the photos, e.g. `#000000` |
| `[Display]` | `start_image` | a picture shown until the first photo arrives |
| `[Web]` | `editor`, `port`, `password` | the settings page in the browser: on/off, port (80; if another program uses it, the next free port, shown on the start screen), its password (`livephotoshow` until changed; empty = `livephotoshow`) |

Every setting is explained by comments inside the file.

**Who makes the network for the cameras.** Three setups, chosen in "Network services" (`[Services]`); the page
shows under the two choices which setup they give:

| Setup | Wi-Fi for the cameras | Addresses for the cameras | Settings |
|---|---|---|---|
| 1. The Pi alone (default) | the Pi | the Pi | `ap_wifi = builtin`, `dhcp_server = builtin` |
| 2. A router | the router | the router | `ap_wifi = external`, `dhcp_server = external` |
| 3. An access point without DHCP | the access point | the Pi | `ap_wifi = external`, `dhcp_server = builtin` |

```
 1:  camera ))) Wi-Fi ))) Pi
 2:  camera ))) Wi-Fi ))) router ---- cable ---- Pi        (or: router ))) Wi-Fi ))) Pi)
 3:  camera ))) Wi-Fi ))) access point (DHCP off) ---- cable ---- Ethernet port of the Pi
```

- **2. A router:** the router makes the Wi-Fi and gives the addresses to the cameras and to the Pi. Connect the Pi to
  the router with a cable, or let the Pi join the router's Wi-Fi: on the page "Wi-Fi of the Pi: join a router or
  access point" (`[Second Wi-Fi] mode = client`, with the name and password of that Wi-Fi), or `mode = off` to keep
  the Wi-Fi chosen when the microSD card was written. Leave "Address of this device" (`server_address`) empty: the
  start screen shows the Pi's address for the camera's FTP profile. The router may give the Pi another address after
  a restart: reserve the Pi's address in the router (DHCP reservation).
- **3. An access point without DHCP**, for example a more powerful one: connect it to the Ethernet port of the Pi
  and switch off the access point's own DHCP server. The Pi takes the address `server_address` (empty =
  `192.168.50.1`) on its Ethernet port and gives the addresses to the cameras and phones through the access point.
  For safety the Pi first checks whether another DHCP server (a router) already answers on the Ethernet port: then it
  gives no addresses and the start screen says so, because two DHCP servers on one network give conflicting
  addresses. Never connect the Pi to a router in this setup (use setup 2 for that).

**The Wi-Fi adapters.** The Pi has its internal Wi-Fi (built into the board); a USB Wi-Fi adapter can be added. The
page lists the adapters found now, what each supports (2.4 and 5 GHz, or 2.4 GHz only) and what each one does now,
and warns when a choice needs one that is missing. After plugging or unplugging an adapter press **Check again**
next to the list: the Pi needs about 20 seconds to start using it.

| What | Internal Wi-Fi only | Internal Wi-Fi + USB adapter |
|---|---|---|
| The Pi makes the network for the cameras (setup 1) | yes, also at 5 GHz on the Raspberry Pi 3 Model B+, 4 and 5 | yes, with the USB adapter (5 GHz if it supports it) |
| The Pi joins the Wi-Fi of a router or access point (setup 2) | yes | yes |
| A router or access point on the cable (setups 2 and 3) | yes | yes |
| Setup 1 and, at the same time, the Pi in your home or venue Wi-Fi | no (only by cable) | yes: `[Second Wi-Fi] mode = client` |
| Two networks for the cameras (5 GHz and 2.4 GHz) | no | yes: `[Second Wi-Fi] mode = access_point` |

**The camera uploads to a NAS (or another FTP server) instead:** write `ftp_server = external` in `[Services]` and,
in `[Source]`, `location = ftp://192.168.1.10/photos` (the NAS address and folder) with `remote_user` and
`remote_password`. The Pi logs in to the NAS, checks the folder every `poll_interval_seconds` and downloads only the
newest photo (the last 10 stay in `~/.cache/lps-basic/remote`, emptied at every start). Nothing is changed on the
NAS. The Pi must reach the NAS: connect it to the home network with a cable, or with its built-in Wi-Fi (see
`[Second Wi-Fi]` below).

**Two Wi-Fi adapters (built-in Wi-Fi + USB adapter such as the TP-Link Archer T2U Plus / AC600):** the USB adapter
makes the camera's network of `[AccessPoint]`; `[Second Wi-Fi]` decides what the built-in Wi-Fi does:

- `mode = off` (default): it is left to Raspberry Pi OS, for example connected to the Wi-Fi network chosen when
  the SD card was written.
- `mode = client`: it joins the Wi-Fi network in `ssid` and `password` (your home Wi-Fi, or the venue's). Use it to
  reach a NAS on that network, and to open the settings page from that network (the start screen shows the
  address). To change venue, change `ssid` and `password`: no SSH needed. If the network cannot be joined (wrong
  name or password, out of range), the start screen says so and the Pi stays on another saved network, if any.
  `address` empty (default): the Pi gets its address from the DHCP server of that network (its router), as any
  phone or computer does. A fixed address instead, for example `address = 192.168.1.50` (one of that network that
  its router does not give out): the settings page and the FTP server are always at that address there; the Pi
  then does not use that network to reach the Internet.
- `mode = access_point`: a second network for cameras at 2.4 GHz (for cameras without 5 GHz), with its own `ssid`
  (different from `[AccessPoint]`) and `password`. The cameras on it get addresses from 192.168.51.100 to .199 and
  use **192.168.51.1** as FTP server address: that is `fallback_address`, used while `address` is empty; write
  another address in `address` (or change `fallback_address`) to use another network. `channel` auto or 1 - 13;
  auto keeps away from the channel of `[AccessPoint]`. The start screen shows both networks. The Pi then has no Wi-Fi connection to your home network: use a cable for that.

## 7. Settings errors

If the file contains a mistake (a misspelt name, a wrong value, settings that cannot work together), nothing
starts. The screen lists every error with its **line number**, for example:

```
Line 51: unknown setting 'tipe' in [Transition] (did you mean type?).
Line 52: [Transition] duration_ms = 99999 must be between 0 and 10000.
```

Correct the file (section 6). As soon as it is saved without errors, the program starts.

The browser page never saves a file with errors, so these errors can only come from a change made on a computer
or over SSH. An error in the network sections (`[Services]`, `[AccessPoint]`, `[Second Wi-Fi]`, `[Network]`, `[DHCP server]`) also keeps
the Wi-Fi network off. Then correct the file on a computer, or open the page from your home network.
**`channel = auto`** (the default, also when `channel` is empty): every time the Wi-Fi network starts (power-on,
Save on the settings page) the Pi first listens for a few seconds to the Wi-Fi networks around it and takes the channel where
they disturb least: the closer and stronger a network, the more it counts; at 2.4 GHz also networks on nearby
channels and the wide (40 MHz) ones. It chooses among 1, 6 and 11 at 2.4 GHz (the channels that do not overlap) and
36, 40, 44 and 48 at 5 GHz (no radar channels). The start screen says "chosen automatically" after the channel; the
log has the measurements (`journalctl -u lps-basic-network | grep "Channel auto"`). If the scan fails, channel 36
(5 GHz) or 6 (2.4 GHz) is used and the start screen says so. The choice is made at the start only: if the Wi-Fi
around changes during the event, Save on the settings page chooses again (in expert mode Save works also without
changes). A number instead of `auto` fixes
the channel.

## 8. Troubleshooting

| What you see | What to do |
|---|---|
| `Wi-Fi network not running: no Wi-Fi interface found` | Plug the USB adapter in. Without an adapter, check that the built-in Wi-Fi is not switched off. |
| `This Wi-Fi interface has no 5 GHz: using 2.4 GHz` | The built-in Wi-Fi of this Pi has only 2.4 GHz, or the USB adapter is missing or its driver is not installed: run `sudo ./setup-pi.sh` again with the adapter plugged in. |
| `the Wi-Fi adapter ... refused the access point settings` | Try `band = 2.4`, or another `channel`. |
| The camera loses the connection often, photos arrive slowly | Too many networks around on the same channel: with `channel = auto` open Expert mode on the settings page and press Save to choose again; or try the other `band`. |
| The camera does not see the network | Check the country code. Try `band = 2.4`. Move the camera closer to the adapter's antenna. |
| The camera is connected to the Wi-Fi but FTP fails | Check server `192.168.50.1`, port 21, user and password, passive mode, no SSL/TLS. |
| `FTP login refused for user ...` | User or password in the camera differ from `[FTP server]`. |
| A photo does not appear | Only JPEG is shown. Photos larger than `max_megapixels` are refused. |
| The browser page does not open | Check that the phone is on `LPS-Basic` (some phones leave a Wi-Fi without internet: allow it to stay). Type `http://`, not `https://`. The page is off when `[Web] editor = false`. Use the address of the start screen: if port 80 is busy it has a port number, for example `http://192.168.50.1:81`. |
| Black screen, no text | Check the HDMI cable and the screen's input. Without a screen the program waits and starts by itself when the screen answers again (log: "No screen ... waiting for one"). The program log tells more: `journalctl -u lps-basic -u lps-basic-network -b` |
| The Pi restarted by itself | See [The system log](#the-system-log) below: it tells what happened before the restart. |

### The system log

The Pi keeps its system log across restarts (set up by `setup-pi.sh`), so after an unexpected restart you can
still read what happened before it. Connect with SSH (or a keyboard) and type:

| Command | Shows |
|---|---|
| `journalctl --list-boots` | Every start of the Pi kept in the log, with its first and last entry. The last entry of a start is about when it stopped. |
| `journalctl -b -1 -e` | The end of the previous start (`-b -2` the one before, and so on). |
| `journalctl -b -1 -p warning` | Only the warnings and errors of the previous start. |
| `journalctl -k -b -1 \| grep -iE "voltage\|watchdog\|panic"` | Power and freeze messages of the previous start. |
| `vcgencmd get_throttled` | `throttled=0x0`: no power problem since this start. Any other value: the power supply was too weak at some point (`0x50000` = low voltage happened). |

What the end of the previous start tells:

- **It ends in the middle of normal messages, with no shutdown:** the power went away for a moment. Check that
  the cable is pushed in well and use a good power supply (the official 5.1 V 2.5 A one for a Pi 3, 5.1 V 3 A for a Pi 4).
- **`Undervoltage detected`:** the power supply or its cable is too weak.
- **Nothing for a while, then a new start:** the Pi froze and its watchdog restarted it after one minute.
- **`Stopping` messages and a shutdown:** someone restarted it (`sudo reboot`, the settings page does not do this).

The log stays small: the system deletes its oldest part by itself, so it never takes more than 50 MB of the card,
always leaves 500 MB free and keeps at most 3 months. It needs no cleaning.

## 9. Update or remove

- **Update:** download and extract the new version (section 2) and run `sudo ./setup-pi.sh` again. Your
  settings are kept: the file gets the comments and the new settings of the new version, with your values (the
  file as it was is saved as `lps-basic.ini.previous`).
- **Remove:** `sudo ./setup-pi.sh --remove`. The settings file and the photos are kept. The system log goes back to
  the Raspberry Pi OS setting (in memory only, lost at every restart).

Live Photo Show Basic is free software under the MIT License. Copyright (c) 2026 Andrea Vivoda.
