# Live Photo Show Manager - user guide

Live Photo Show Manager is a small program for a PC with **Windows** or **Linux**. It finds the Live Photo Show
devices on the network by itself and shows them in one page of the browser of that PC:

- every **Live Photo Show Basic** (Raspberry Pi, Windows, Linux, Android) and **Live Photo Show Send** (Android);
- for each one: its name, kind and version, whether its settings have errors or warnings, the photos received, the
  free space and the battery (Android, notebooks), a link to its settings page, **Restart** (Raspberry Pi, Android);
- **Copy settings**: the settings you choose, from one device to the others, also to devices of another kind (for
  example from a Raspberry Pi to a Windows PC and to an Android tablet): each device gets only the settings that it
  also has, checks them and saves them only without errors;
- **one page password** for all devices, written once; a device with its own password asks for it in its card.

Nothing needs to be installed on the devices: the Manager uses their settings pages, the same ones that open in the
browser. A device is found while its settings page is open to the network (on from the start).

## Download and start

On the Releases page of the project:

- Windows 10 or 11: `LPS-Manager-<version>-windows.zip`. Unzip it into a folder of its own, for example
  `C:\LPS-Manager`, and open **LPS-Manager.exe**. Windows may warn "Windows protected your PC" (the program is not
  signed with a paid certificate): **More info** > **Run anyway**. No administrator rights and no firewall rule are
  needed.
- Linux (any distribution with Python 3.8 or later, for example Ubuntu, Debian, Fedora, Raspberry Pi OS with a
  desktop): `LPS-Manager-<version>-linux.tar.gz`. Unpack it and start `lps-manager`:

  ```
  tar xzf LPS-Manager-<version>-linux.tar.gz
  LPS-Manager-<version>-linux/lps-manager
  ```

The page opens in the default browser. On Windows an icon next to the clock (in the hidden icons, **^**) opens the page
again (double-click, or right-click > **Open the page**) and stops the program (**Quit**). On Linux the terminal shows
the address of the page (copy it into the browser if it did not open) and Ctrl+C stops the program. **Quit** in the
page stops it on both, and it stops by itself about 15 minutes after the page is closed.

The PC must be on the same network as the devices: for example the network of the Wi-Fi router, or the Wi-Fi network
of the Raspberry Pi (its name is on its start screen).

## The page

- **Search the network**: looks for the devices again (it also runs when the page opens). A device on another network,
  where the search does not reach, can be added with **Add a device by address**: its address, for example
  `192.168.1.50`, or the address and the port of its settings page, for example `192.168.1.50:8081`. The browser
  remembers the devices added this way (only their addresses).
- **Page password**: the password of the settings pages. Empty = `livephotoshow`, the password that every device
  starts with. Write it once and press **Use this password**: it is used for all devices. A device with another
  password shows "It has its own page password" (or "Wrong page password") with a box for its own one. The
  passwords are kept only while the page is open: they are never saved.
- Each device has a card. The coloured bar on the left: green = all right; yellow = a warning (settings, little free
  space, low battery); red = errors in its settings, wrong password or not reachable. **Open its settings page**
  opens the page of that device (it asks for its password); **Refresh** asks it again (the page does it by itself
  every minute); **Restart** starts the program on that device again with its saved settings.

## Copy settings

1. **Copy from**: choose the device whose settings you want to copy.
2. Tick the settings to copy (**Select all**, **Select none**). Each one shows its value on that device (passwords
   as "(hidden)"). What belongs to each device is not offered: its name, where its photos come from, its network,
   its screen or window and its settings page (on or off, port).
   **Also give them the page password of this device**: after the copy their pages ask for that password (the Manager
   uses it for them from then on).
3. **To these devices**: each device shows how many of the ticked settings it also has. Devices of the same kind are
   ticked at first; a device with none of them (for example Live Photo Show Send for the settings of the screen)
   cannot be chosen.
4. **Copy**. For each device the result: the settings copied, "already the same", or why not. A setting that a device
   refuses stays as it is there and is named in the result: for example `Port = 21` of the FTP server of a Raspberry
   Pi on an Android device, where the port must be 1024 or higher. A device whose own settings have errors saves
   nothing: correct them in its settings page first.

## Safety

- The program answers only on this PC (address 127.0.0.1) and only to the page that it opened: the address of the
  page holds a random key of that session. Other web sites open in the same browser cannot use it.
- It passes on only the requests of the settings pages (read the state and the settings, check, save, restart), only
  to devices on the local network (addresses 10.x, 172.16-31.x, 192.168.x, 169.254.x and this PC).
- The page passwords go only to the devices, in the same way as when their settings page is opened in the browser.
  The settings pages use HTTP on the local network, like the FTP of the cameras: use them on your own network.

## Troubleshooting

| Problem | What to do |
|---|---|
| No device found | The PC must be on the same network as the devices; their settings page must be on (`[Web] editor = true`, the default; in Live Photo Show Send: `[Web] enabled = true`). Some networks (guest Wi-Fi, some office networks) block the search: add the devices by address. |
| A device is "Cannot be reached" | It is off, it left the network, or its address changed (Android hotspots change it): **Search the network** again. |
| "Wrong page password" | Write the password of that device in its card. |
| The page says "Live Photo Show Manager has stopped" | Start the program again (it stops with Quit, or some minutes after the page was closed). |
| Windows: the page does not open | Right-click the icon next to the clock > **Open the page**. |
| Linux: "cannot start" | Python 3 is needed (`python3 --version`); the program uses only its standard library. |
