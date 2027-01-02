# Live Photo Show Basic 1.0.0 for Android - user guide

Live Photo Show Basic shows, full screen, the newest photo that the camera sends to the phone by FTP.
The phone itself is the Wi-Fi access point: its **mobile hotspot**, called **"Router Wi-Fi"** in the Italian Samsung
menus. No other device is needed.

```
 camera ))) Wi-Fi ))) phone = hotspot ("Router Wi-Fi") + Live Photo Show Basic (FTP server and display)
 gets its address                address shown on the Live Photo Show Basic start screen, e.g. 192.168.69.120
 from the phone
```

The photos can come from three places (`[Services] ftp_server` and `[Source] location` in the settings):

| Where the photos come from | Settings |
|---|---|
| **1. Camera Port** (default; or another FTP app on the phone) that stores the photos in a phone folder | `ftp_server = external`, `location =` (empty = `DCIM/CameraPort`) |
| **2. The FTP server of Live Photo Show Basic**: the camera uploads to the app itself | `ftp_server = builtin`, `location =` (empty) |
| **3. Another FTP server**, for example a NAS that receives the camera's uploads | `ftp_server = external`, `location = ftp://192.168.1.10/photos`, `remote_user`, `remote_password` |

Requirements: Android 5 or later, a screen with at least 720 pixels on the short side (almost every phone and
tablet), a camera with FTP upload (for example Nikon Z: network menu, "Connect to FTP server").

On Android 5 to 8: photos in HEIC/HEIF are not shown (set the camera to JPEG). The settings page needs Android
System WebView 86 or later (on Android 7 and 8: Chrome), updated in Google Play; with an older one the settings open
as text (the same settings file), and the settings page still opens from a computer on the same network.

<!-- quick-start: this section is also copied into the release notes by .github/workflows/release.yml -->
## How to use

Live Photo Show Basic receives the photos that the camera uploads by FTP and automatically shows them, full screen,
as they arrive.

1. Connect the camera to a Wi-Fi network:
   - to the tethering of your smartphone or tablet (mobile hotspot, called "Router Wi-Fi" on Samsung phones in Italian), or
   - to an access point; then connect your mobile device to the same network.
2. Install the FTP server app **Camera Port**
   (https://play.google.com/store/apps/details?id=com.mbjztech.cameraport), switch on its **Auto-save to Gallery**,
   note its port, user and password, and start its FTP server.
3. On your mobile device, open the **LPS Basic** app and allow access to the photos. The start screen shows the
   **phone address (FTP server)**.
4. On the camera, set up the FTP connection: that address, and Camera Port's port, user and password (passive
   mode). Then set the camera to send only **JPEG** images by FTP (HEIF too, after adding `heic, heif, hif` to
   `[Source] extensions`). Finally, decide whether to send all photos or only the ones you select.
5. Take your photos and send them to the FTP server, as your camera allows.

The photos are shown on the device's display.
To show them on an external display or projector, connect your mobile device to it in any way the device supports
(a video cable is preferable).

Instead of Camera Port the app can be the FTP server itself (`[Services] ftp_server = builtin`: the start screen then
shows the **Camera FTP settings**, port 2121, user and password `camera`), or the photos can come from another FTP
server such as a NAS: see the user guide.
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

- after switching the hotspot on, read the address on the **Live Photo Show Basic start screen** ("Camera FTP settings:
  server ... (hotspot)") and enter it as the server address in the camera's FTP profile;
- keep the hotspot on for the whole session; if it was switched off (or the phone restarted), check the address again.

Alternative with a fixed address: an external Wi-Fi router to which both camera and phone connect, with the phone set
to a static IP (Settings > Connections > Wi-Fi > the router's network > Advanced > IP settings > Static).

## 2. The FTP server of Live Photo Show Basic

With `[Services] ftp_server = builtin` the app is the FTP server (the default is Camera Port, see below). Its
settings are in `[FTP server]`:

| Setting | Default | Meaning |
|---|---|---|
| `port` | `2121` | Android apps cannot use ports below 1024, so not 21. Any port from 1024 to 65535 |
| `user`, `password` | `camera`, `camera` | the same values go into the camera's FTP profile |
| `passive_ports` | `50000-50100` | ports for the data connections (passive mode) |
| `max_connections` | `8` | FTP clients connected at the same time; more get "421 Too many connections" |

- The FTP server runs **while Live Photo Show Basic is on the screen**. While the settings are open, or when another
  app is in front, the camera cannot upload; it connects again when Live Photo Show Basic is back.
- The received photos are stored in `Android/data/com.andreavivoda.lps.basic/files/Received` (readable from a PC
  over USB). They stay there until you delete them, and are removed if the app is uninstalled. Watch the free space
  on the phone during long events.
- A photo gets its real name only when its upload is complete, so a photo cut short is never shown.
- If the start screen says "FTP server not running: port 2121 is already used by another app", another FTP app (for
  example Camera Port) uses the same port: stop it, or choose another `port`.
- Plain FTP only (no FTPS). After 5 wrong passwords the connection is closed; the start screen shows the last events
  ("Camera 192.168.x.y connected to FTP", "FTP login refused ...").

## 3. Camera FTP profile

| Camera setting | Value |
|---|---|
| Wi-Fi network | the phone hotspot's name and password |
| IP address | obtain automatically |
| Server type | FTP |
| Server address | the phone's address on the Live Photo Show Basic start screen, "(hotspot)" (e.g. 192.168.69.120); check it after every hotspot start |
| Port | `2121` (`[FTP server] port`), or Camera Port's port |
| Passive mode | on |
| User / password | `camera` / `camera` (`[FTP server]`), or as set in Camera Port |
| Upload | JPEG (or JPEG + RAW: RAW files are ignored by Live Photo Show Basic). HEIF: add `heic, heif, hif` to `[Source] extensions`; it works if the phone decodes it |

## Other photo sources

### Camera Port (or another FTP app on the phone): the default

Settings: `[Services] ftp_server = external` and `[Source] location` empty, which means `DCIM/CameraPort` (for
another app: the folder where it stores the photos, as seen by the Android media library). In this case Live Photo Show Basic asks for **access to photos**
(Android 14+: choose "Allow all", not "selected photos") and shows "Phone address (FTP server)" on the start screen.

1. Install Camera Port from the Play Store and open it.
2. Settings > **Auto-save to Gallery** on. Note its **port** (1024 by default on the tested version), **user** and
   **password**, and tap **Start FTP server**: you will see **Running**, the FTP address, the user and the active connections.
3. Let it run in the background while Live Photo Show Basic is on screen:
   - Samsung: Settings > Battery and device care > Battery > Background usage limits: Camera Port must **not** be in
     "Sleeping apps" / "Deep sleeping apps"; add it to **"Never sleeping apps"**. Do the same for Live Photo Show Basic.
   - Other brands: Settings > Apps > Camera Port > Battery > **Unrestricted**.

Camera Port shows an address too; with the hotspot it may show the **mobile-data** address (for example 10.x.x.x).
Use the one shown by Live Photo Show Basic, labelled "(hotspot)": the mobile-data address changes as well and works only by chance.

### Another FTP server (for example a NAS)

When the camera uploads to another FTP server, Live Photo Show Basic can take the photos from there:

```
[Source]
location = ftp://192.168.1.10/photos
remote_user = nas-user
remote_password = nas-password

[Services]
ftp_server = external
```

- Other port: `ftp://192.168.1.10:2121/photos`. Empty `remote_user` = anonymous login. The user and the password
  go into `remote_user` and `remote_password`, not into the address.
- Every `poll_interval_seconds` the folder is listed and only the newest new photo is downloaded; it is shown when it
  is complete. Photos already on the server at start are ignored unless `show_existing_at_start = true`.
  `include_subfolders = true` (the default) also looks into sub-folders, up to 8 levels down (not into the recycle
  bins of NAS systems).
- Nothing is changed or deleted on the server. The last 10 downloaded photos are kept in the app's cache.
- The start screen shows "Photos from the FTP server ftp://...: connected, N photos in the folder", or the problem
  (wrong password, folder not found, no answer). After a refused login the app waits 60 seconds before trying again,
  because many NAS systems block an address after repeated wrong passwords.
- The phone must reach the server: on the same Wi-Fi network as the NAS (not on its own hotspot, unless the NAS is
  connected to the hotspot too).

## 4. Live Photo Show Basic

1. Install the APK (allow "Install unknown apps" for the file manager or browser you open it with).
2. Start **LPS Basic** (the short name under the icon with the coloured letters LPS).
3. The start screen shows the logo, the version and the device name (`[Display] device_name`; empty = the phone's
   name), "Waiting for the first photo in DCIM/CameraPort" and the **phone address (FTP server)** for the camera
   (with `ftp_server = builtin`: "Waiting for the first photo from the camera" and the **Camera FTP settings**:
   server address, port, user, password), with the contact address info@andreavivoda.com below them: tap it to open the
   website https://www.andreavivoda.com/ (where you can also send an e-mail).
   Nothing on the start screen stands still, so that the screen (OLED screens especially) does not keep a mark of it
   (burn-in): the logo scrolls slowly through the band at the top, and the text moves up and down in small steps with
   a pause between them.
   Photos already received before the start are not shown; each new photo replaces the previous one with the chosen
   transition.
4. **Long-press** the screen to open the **settings page**: a form with every setting, its explanation and the right
   field (switch, list, number, password with Show). The less used settings are folded under "More settings";
   settings not used with the other choices are greyed out with the reason. The values are checked while you type:
   a wrong value is shown on its field with what can be written, two settings that cannot go together are shown on
   both, and **Save** stays off until every error is corrected. Save writes only the changed values (the comments of
   the file are kept) and starts the player again with the new settings (start screen); **Restart** starts it again
   without changes. Back asks before leaving with changes not saved.
   - **Expert mode** shows the whole file, `lps-basic.ini`, as text (Check, Save, errors that jump to their line).
     The same file is in `Android/data/com.andreavivoda.lps.basic/files/` and can be edited from a PC over USB.
     If the file was changed from the PC and has errors, Live Photo Show Basic shows no photos, lists the errors and
     opens the settings page directly.
   - **Export**: **Send to another device** hands the settings file (`LPS-Basic_Settings_YYYYMMDD_HHMMSS.ini`) to
     the app you choose in the Android share menu (e-mail, Google Drive, another cloud, Bluetooth...); **Save a copy
     on** the phone keeps it in the app (the newest 20 copies are kept). **Import** opens a file (**Choose a file on
     this device**) or one of those copies, and shows its settings in the form, with any errors on their fields:
     nothing is saved until Save. **Delete** next to a copy removes it. **Defaults** puts back the default values, keeping the device name, the hotspot QR code
     and the page password.
   - **Devices** lists the Live Photo Show programs found on the same network in a second or two: other Raspberry
     Pis, Windows PCs and phones with Live Photo Show Basic or Send, each with its name, version and a link to its
     settings page (each page asks for its own password). A device is listed while its settings page is on the network
     (on from the start). It uses UDP port 48080 on the local network only. This phone
     answers too while its page is on the network.
   - **Copy the settings to these devices** (in the Devices list, when it finds other phones with Live Photo Show
     Basic): sends the saved settings of this device to the ones you tick, with their page password (one for all; empty =
     livephotoshow). Each device checks them and saves them only without errors; the list says for each one whether
     they were copied, already the same, refused (with the reason) or not reached. Not copied: the name of each
     device, where its photos come from, its network, its screen or window, and its page settings (the page
     password only if you tick "Also give them the page password").
   - **Battery**: while the phone charges all is well. While the battery runs down, the settings page warns at 30%
     (a red line at the top and a message once), and at 15% the screen also shows a **blinking box** over the photos
     or the start screen: the battery level, whether a charger is connected but too weak, the time left once it can
     be estimated, and what to do (connect a wall charger of at least 15 W, a short good cable, lower brightness,
     keep the phone cool). The box shows for a minute every three minutes, again at once when the level falls
     another 5%, and all the time at 5% or below; it disappears as soon as the phone charges. Both levels are in
     "Battery of this phone" (0 = never).
   - **From a computer or another phone** on the same network: the start screen shows "Settings page:
     http://<phone address>:8081/" and an orange **Settings** QR code; the browser asks for the **page password**
     (any user name). Every Live Photo Show device starts with the page password **`livephotoshow`**: change it
     ("This settings page" > Page password, 4 to 64 characters of any kind), because everyone can know it. Until
     then the start screen and the form remind you. "Settings page on" off: the page opens only in the app. Port 8081 because 8080 is the page of Live Photo Show Send, which can run on the same
     phone; if another app uses the port, the next free one is used and the start screen says so.
   - "Hotspot of this phone": the network name and password of the phone's hotspot, written in the settings, give a **Wi-Fi** QR
     code on the start screen for the camera or a second phone (the hotspot itself is still set in the phone's
     settings).
5. **Delete photos** (at the top of the settings page) deletes the photos stored by the app, to free space on the phone: it shows how
   many photos and how much space, and asks for confirmation. With the built-in FTP server these are the photos in
   `Android/data/com.andreavivoda.lps.basic/files/Received`; with `location = ftp://...` the downloaded copies in the
   app's cache (nothing is deleted on the NAS). Only photo files (JPEG, HEIC, RAW such as NEF, and the types in
   `extensions`); other files are kept. With Camera Port (`ftp_server = external`) the photos in its folder
   (`DCIM/CameraPort`, also in sub-folders) are deleted: they belong to Camera Port, so after the app's question
   Android asks too ("Allow ... to delete N photos?", with small pictures of them). This works only in the settings
   page on the phone (from a computer the page says so), on Android 11 and later (before Android 11 delete them in
   the Gallery), and never in a main folder of the phone (`DCIM`, `Pictures`...) or in the camera's `DCIM/Camera`.
   Deleted photos cannot be recovered.
6. Back button: quit.

The screen stays on while Live Photo Show Basic is in front. Keep the phone on the charger for long events.

## Troubleshooting

| Problem | What to check |
|---|---|
| Camera does not find the Wi-Fi | hotspot on; band 2.4 GHz; hotspot not switched off automatically for inactivity |
| Camera cannot connect | server address = the "(hotspot)" address on the Live Photo Show Basic start screen (it changes at every hotspot start); port 2121 (not 21), user and password as on the start screen; Live Photo Show Basic on the screen (its FTP server stops when another app is in front) |
| "FTP server not running: port ... is already used" | another FTP app (Camera Port?) uses the port: stop it or change `[FTP server] port` |
| "FTP login refused from ..." | the camera's user or password differ from `[FTP server] user` and `password` |
| Camera connects but nothing is shown | file type allowed in `[Source] extensions`; the camera may upload into a sub-folder deeper than 8 levels, or `include_subfolders = false` is set: set it to `true`. With Camera Port: it really saves into `DCIM/CameraPort` (open the Gallery) and photo access is allowed for Live Photo Show Basic |
| "FTP server ftp://...: ..." | the NAS source: the message says what is wrong (login refused, folder not found, no answer); the phone must be on the NAS's network |
| Worked yesterday, not today | the hotspot address changed: compare the start screen with the camera profile |
| Screen goes black by itself | a magnetic case or a magnet near the top of the phone acts as a "cover closed" sensor on Samsung phones; remove it. Also check the battery saver |
| Photo shown sideways | camera's orientation recording on; try `match_screen_orientation` and `screen_orientation` in the settings |
| "The settings file lps-basic.ini has errors" | correct the lines listed (long-press opens the settings page, Expert mode shows the file) and Save; for misspelt names the message suggests the right one |
| The settings page does not open from a computer | "Settings page on" is on and you use the page password (`livephotoshow` until changed); the computer is on the same network as the phone; use the address on the start screen (the port may differ from 8081) |

Scope, technical decisions and what was verified: [ANDROID-V01-SCOPE.md](ANDROID-V01-SCOPE.md).
