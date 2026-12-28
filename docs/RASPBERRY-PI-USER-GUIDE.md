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
- a screen or projector with an **HDMI** input, and the HDMI cable;
- recommended: a **USB Wi-Fi adapter** with an external antenna, for example the **TP-Link Archer T2U Plus**, for
  more range and 5 GHz. Without it the Pi's built-in Wi-Fi is used: 2.4 GHz only, shorter range;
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
2. Download and extract the program (replace `0.2.0` with the newest version on the Releases page):
   ```bash
   wget https://github.com/vivo1970/lps-basic/releases/download/v0.2.0/LPS-Basic-0.2.0-linux.tar.gz
   tar xzf LPS-Basic-0.2.0-linux.tar.gz
   cd LPS-Basic-0.2.0-linux
   ```
   Before the first release you can install from the source instead:
   `sudo apt install -y git && git clone https://github.com/vivo1970/lps-basic.git && cd lps-basic/linux/setup`.
3. Start the installation:
   ```bash
   sudo ./setup-pi.sh
   ```
   It asks for:
   - the **name of the Wi-Fi network** for the camera (Enter = `LPS-Basic`);
   - the **Wi-Fi password**, twice: 8 to 63 characters, without accented letters;
   - the **country code**, for example `IT`. It sets the Wi-Fi rules of your country.
4. The script installs the system packages, the program and the start at power-on. With the **Archer T2U Plus**
   plugged in, it also builds the adapter's driver. On a Pi 3B that takes **20 to 40 minutes**, so leave it running.
5. At the end, if the script says so, restart: `sudo reboot`.

From now on the Pi starts Live Photo Show Basic by itself at every power-on. You do not need the Ethernet cable
any more.

## 3. The start screen

After switching on, the screen shows:

```
Live Photo Show Basic 0.2.0

Waiting for the first photo in /home/<user>/Pictures/LPS-Basic

Wi-Fi network for the camera:  LPS-Basic   (5 GHz, channel 36, wlan1)
DHCP: gives the camera an address from 192.168.50.100 to 192.168.50.199
Camera FTP settings:  server 192.168.50.1   port 21   user camera

Settings: /boot/firmware/lps-basic.ini
```

Without a USB adapter (or when the adapter has no 5 GHz) it says so and uses 2.4 GHz.

## 4. Set up the camera

1. **Wi-Fi:** in the camera's network menu, connect to the Wi-Fi network shown on the screen (`LPS-Basic`), with
   the password you chose. Address: **automatic (DHCP)**.
2. **FTP profile:**
   - server: `192.168.50.1`;
   - port: `21`;
   - user `camera`, password `camera` (change them in `[FTP]` of the settings file, see section 6);
   - plain FTP (no SSL/TLS), **passive mode**;
   - destination folder: any; leave it empty if you can.
3. **What to send:** JPEG only (if the camera records RAW+JPEG, send the JPEG). Choose whether the camera sends
   every photo automatically or only the ones you select.
4. Connect. When the camera is on the Wi-Fi, the start screen shows it under "Connected to the Wi-Fi". When it
   logs in to the FTP server, the screen shows "Camera connected".

**If the camera does not find the network:** some cameras use only 2.4 GHz for Wi-Fi/FTP. Set `band = 2.4` in the
settings file (section 6).

## 5. Shoot

Every new photo appears full screen a moment after the upload ends. During a burst the display jumps to the newest
photo. Photos already in the folder when the Pi starts are not shown (`show_existing_at_start = false`).

The photos stay on the microSD card in `Pictures/LPS-Basic`. Copy them away and delete them from time to time, so
that the card does not fill up.

## 6. Change the settings

All settings are in one text file, `lps-basic.ini`, on the microSD card's **boot partition**. There are two ways to
change it:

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
| `[AccessPoint]` | `band`, `channel` | `5` (channels 36, 40, 44, 48) or `2.4` (channels 1 to 13) |
| `[AccessPoint]` | `country` | two-letter country code |
| `[FTP]` | `user`, `password` | what the camera's FTP profile uses |
| `[Transition]` | `type`, `duration_ms` | CUT, FADE, SLIDE_LEFT, SLIDE_RIGHT, SLIDE_UP, SLIDE_DOWN or RANDOM |
| `[Display]` | `screen_rotation` | 90, 180, 270 for a screen or projector mounted turned |
| `[Display]` | `match_screen_orientation` | turn portrait photos to fill a landscape screen |
| `[Display]` | `background_color` | colour around the photos, e.g. `#000000` |
| `[Display]` | `start_image` | a picture shown until the first photo arrives |

Every setting is explained by comments inside the file.

**Plugged into an existing network instead of its own Wi-Fi:** write `ap_wifi = external` and
`dhcp_server = external` in `[Services]`. Leave `server_address` empty. The camera and the Pi must then be on the
same network, and the start screen shows the Pi's address for the camera's FTP profile.

## 7. Settings errors

If the file contains a mistake (a misspelt name, a wrong value, settings that cannot work together), nothing
starts. The screen lists every error with its **line number**, for example:

```
Line 51: unknown setting 'tipe' in [Transition] (did you mean type?).
Line 52: [Transition] duration_ms = 99999 must be between 0 and 5000.
```

Correct the file (section 6). As soon as it is saved without errors, the program starts.

An error in the network sections (`[Services]`, `[AccessPoint]`, `[Network]`, `[DHCP]`) also keeps the Wi-Fi
network off. Then correct the file on a computer.

## 8. Troubleshooting

| What you see | What to do |
|---|---|
| `Wi-Fi network not running: no Wi-Fi interface found` | Plug the USB adapter in. Without an adapter, check that the built-in Wi-Fi is not switched off. |
| `This Wi-Fi interface has no 5 GHz: using 2.4 GHz` | The USB adapter is missing or its driver is not installed: run `sudo ./setup-pi.sh` again with the adapter plugged in. |
| `the Wi-Fi adapter ... refused the access point settings` | Try `band = 2.4`, or another `channel`. |
| The camera does not see the network | Check the country code. Try `band = 2.4`. Move the camera closer to the adapter's antenna. |
| The camera is connected to the Wi-Fi but FTP fails | Check server `192.168.50.1`, port 21, user and password, passive mode, no SSL/TLS. |
| `FTP login refused for user ...` | User or password in the camera differ from `[FTP]`. |
| A photo does not appear | Only JPEG is shown. Photos larger than `max_megapixels` are refused. |
| Black screen, no text | Check the HDMI cable and the screen's input. The program log tells more: `journalctl -u lps-basic -u lps-basic-network -b` |

## 9. Update or remove

- **Update:** download and extract the new version (section 2) and run `sudo ./setup-pi.sh` again. Your
  settings file is kept.
- **Remove:** `sudo ./setup-pi.sh --remove`. The settings file and the photos are kept.

Live Photo Show Basic is free software under the MIT License. Copyright (c) 2026 Andrea Vivoda.
