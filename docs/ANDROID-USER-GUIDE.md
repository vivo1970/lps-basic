# Live Photo Show Basic 0.2.0 for Android - user guide

Live Photo Show Basic shows, full screen, the newest photo that the camera sends to the phone by FTP.
On Android the FTP server is the separate app **Camera Port**, which stores the photos in `DCIM/CameraPort`;
Live Photo Show Basic reads them from there. The phone itself is the Wi-Fi access point: its **mobile hotspot**, called
**"Router Wi-Fi"** in the Italian Samsung menus. No other device is needed.

```
 camera ))) Wi-Fi ))) phone = hotspot ("Router Wi-Fi") + Camera Port (FTP server) + Live Photo Show Basic (display)
 gets its address                address shown on the Live Photo Show Basic start screen, e.g. 192.168.69.120
 from the phone
```

Requirements: Android 10 or later, a camera with FTP upload (for example Nikon Z: network menu, "Connect to FTP server").

<!-- quick-start: this section is also copied into the release notes by .github/workflows/release.yml -->
## How to use

Together with an FTP server app (for example **Camera Port** -
https://play.google.com/store/apps/details?id=com.mbjztech.cameraport), Live Photo Show Basic automatically shows,
full screen, the photos that the camera uploads live into the FTP server's folder.

1. Connect the camera to a Wi-Fi network:
   - to an access point, or
   - to the tethering of your smartphone or tablet (mobile hotspot, called "Router Wi-Fi" on Samsung phones in Italian).
2. If you use an access point, connect your mobile device to the same network.
3. On the device, install and configure **Camera Port**: Settings > **Auto-save to Gallery**, FTP port, user and
   password. Tap **Start FTP server**: you will see **Running**, followed by the FTP network address, the user name
   and the active connections.
4. On the camera, set up the FTP connection to the Camera Port server on your device. Then set the camera to send
   only **JPEG or HEIF** images by FTP. Finally, decide whether to send all photos or only the ones you select.
5. Connect the camera by FTP and check the result in Camera Port (it shows the number of active connections).
6. On your mobile device, open the **LPS Basic** app.
7. Take your photos and send them to the FTP server, as your camera allows.

The photos are shown on the device's display.
To show them on an external display or projector, connect your mobile device to it in any way the device supports
(a video cable is preferable).
<!-- /quick-start -->

The sections below describe each step in detail for the most common setup: the phone's own hotspot.

## 1. Hotspot ("Router Wi-Fi") and the phone's address

1. Phone: Settings > Connections > Mobile Hotspot and Tethering > **Mobile Hotspot** (Italian Samsung menus:
   Impostazioni > Connessioni > Router Wi-Fi e tethering > **Router Wi-Fi**). Set the network name and password.
2. In its settings (three-dot menu > Configure / Advanced, names vary):
   - band **2.4 GHz** if the camera does not see the network;
   - if there is an option that switches the hotspot off when no device is connected, set it to **never**.
3. Switch the hotspot on. Mobile data is not needed by Live Photo Show Basic; the hotspot also gives the camera its address (DHCP).

**The address changes every time the hotspot is switched on.** Android 11 on Samsung picks a new random network
each time (observed on a Galaxy A50: 192.168.69.120, then 192.168.130.233, 192.168.132.85, 192.168.137.6,
192.168.81.65). It stays the same as long as the hotspot stays on. Therefore:

- after switching the hotspot on, read the address on the **Live Photo Show Basic start screen** ("Phone address (FTP server):
  ... (hotspot)") and enter it as the server address in the camera's FTP profile;
- keep the hotspot on for the whole session; if it was switched off (or the phone restarted), check the address again.

Alternative with a fixed address: an external Wi-Fi router to which both camera and phone connect, with the phone set
to a static IP (Settings > Connections > Wi-Fi > the router's network > Advanced > IP settings > Static).

## 2. Camera Port (FTP server)

1. Install Camera Port from the Play Store and open it.
2. Note its **port** (1024 by default on the tested version), **user** and **password**, and start the server.
3. Let it run in the background while Live Photo Show Basic is on screen:
   - Samsung: Settings > Battery and device care > Battery > Background usage limits: Camera Port must **not** be in
     "Sleeping apps" / "Deep sleeping apps"; add it to **"Never sleeping apps"**. Do the same for Live Photo Show Basic.
   - Other brands: Settings > Apps > Camera Port > Battery > **Unrestricted**.

Camera Port shows an address too; with the hotspot it may show the **mobile-data** address (for example 10.x.x.x).
Use the one shown by Live Photo Show Basic, labelled "(hotspot)": the mobile-data address changes as well and works only by chance.

## 3. Camera FTP profile

| Camera setting | Value |
|---|---|
| Wi-Fi network | the phone hotspot's name and password |
| IP address | obtain automatically |
| Server type | FTP |
| Server address | the phone's address shown by Live Photo Show Basic, "(hotspot)" (e.g. 192.168.69.120); check it after every hotspot start |
| Port | Camera Port's port (e.g. 1024) |
| Passive mode | on |
| User / password | as set in Camera Port |
| Upload | JPEG (or JPEG + RAW: RAW files are ignored by Live Photo Show Basic). HEIF works if the phone decodes it |

## 4. Live Photo Show Basic

1. Install the APK (allow "Install unknown apps" for the file manager or browser you open it with).
2. Start **LPS Basic** (the short name under the icon with the coloured letters LPS). Allow **access to photos** when asked
   (Android 14+: choose "Allow all", not "selected photos").
3. The start screen shows the logo, the phone's address (the camera's **server address**) and "Waiting for the first
   photo", with the contact address info@andreavivoda.com at the bottom.
   Photos already in `DCIM/CameraPort` are not shown; each new photo replaces the previous one with the chosen
   transition.
4. **Long-press** the screen to open the settings (transition, duration, screen orientation, ...). Save applies them.
   The same file, `lps-basic.ini`, is in `Android/data/com.andreavivoda.lps.basic/files/` and can be edited from a PC over USB.
   The settings are checked: a misspelt name (for example `tipe = FADE`), a wrong value or a setting written twice is
   an error. Save refuses a file with errors and lists them with their line numbers (the cursor goes to the first one).
   If the file was changed from the PC and has errors, Live Photo Show Basic shows no photos, lists the errors and opens the
   settings directly.
5. Back button: quit.

The screen stays on while Live Photo Show Basic is in front. Keep the phone on the charger for long events.

## Troubleshooting

| Problem | What to check |
|---|---|
| Camera does not find the Wi-Fi | hotspot on; band 2.4 GHz; hotspot not switched off automatically for inactivity |
| Camera cannot connect | server address = the "(hotspot)" address on the Live Photo Show Basic start screen (it changes at every hotspot start); Camera Port running (not asleep); port, user, password as in Camera Port |
| Camera connects but nothing is shown | Camera Port really saves into `DCIM/CameraPort` (open the Gallery); file type allowed in `[Source] extensions`; photo access allowed for Live Photo Show Basic |
| Worked yesterday, not today | the hotspot address changed: compare the start screen with the camera profile |
| Screen goes black by itself | a magnetic case or a magnet near the top of the phone acts as a "cover closed" sensor on Samsung phones; remove it. Also check the battery saver |
| Photo shown sideways | camera's orientation recording on; try `match_screen_orientation` and `screen_orientation` in the settings |
| "The settings file lps-basic.ini has errors" | correct the lines listed (long-press opens the settings) and Save; for misspelt names the message suggests the right one |

Scope, technical decisions and what was verified: [ANDROID-V01-SCOPE.md](ANDROID-V01-SCOPE.md).
