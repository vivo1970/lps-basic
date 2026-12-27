# Live Photo Show Basic privacy notice

Live Photo Show Basic runs entirely on your own devices: the camera, the Wi-Fi access point and the PC or phone that shows the
photos. You do not need an account. The application sends no photographs, settings, logs or usage data to the
publisher or to any Internet service. It includes no analytics, advertising or automatic crash reporting.

For privacy questions or requests, contact **Andrea Vivoda** at [info@andreavivoda.com](mailto:info@andreavivoda.com).

## What the application processes locally

| Operation | Information used | Purpose and retention |
|---|---|---|
| Receive photos (Windows, built-in FTP server) | Photos uploaded by the camera, the FTP user name and password, the camera's IP address | Photos are stored in the photo folder (default `Pictures\LPS-Basic`) and remain there until you delete them. |
| Read photos (Android) | Photos that Camera Port stored in `DCIM/CameraPort` | Read-only access through the Android media library. Live Photo Show Basic does not copy, move or delete them. |
| Show photos | The newest photo, decoded in memory | Displayed full screen; **anyone who can see the screen sees the photo.** Only the current and previous photo are kept in memory. |
| Give network addresses (Windows, built-in DHCP server) | MAC address and device name sent by the camera or other devices joining the network | Kept in memory while the program runs, to give each device its address. |
| Configuration | `lps-basic.ini`: folders, display settings, FTP user and **password in plain text** | Stays next to the program (Windows) or in the app's folder `Android/data/com.andreavivoda.lps.basic/files/` until you delete it. |
| Diagnostics | Times, file names and folder paths, IP and MAC addresses, device names, FTP user names of refused logins (never passwords), errors | Windows: `lps-basic.log` next to the program (or in `%LOCALAPPDATA%\LPS-Basic`), at most two files of 1 MB. Android: the Android system log (logcat), managed by Android. |

## Where the data goes

The camera sends photos to Live Photo Show Basic over your local Wi-Fi network using plain FTP, which is not encrypted: protect
the Wi-Fi network with a password (WPA2/WPA3) and do not connect it to untrusted devices. See [Security](../../SECURITY.md).

Live Photo Show Basic does not control the camera, the access point, Camera Port, operating system backups, cloud folders or
screen mirroring you may use. Those can copy data elsewhere under their own terms. Downloads and public issues on
GitHub are subject to the [GitHub Privacy Statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement).

## Removing local data

- **Windows:** close Live Photo Show Basic, then delete the photo folder, `lps-basic.ini`, `lps-basic.log` and `lps-basic.log.old`.
  `setup-network.ps1` may have added the firewall rule "Live Photo Show Basic" and set a fixed address on a network adapter;
  undo these in Windows settings if you no longer need them.
- **Android:** uninstalling Live Photo Show Basic removes its configuration. Photos in `DCIM/CameraPort` belong to Camera Port
  and stay on the phone until you delete them.

The publisher cannot remotely retrieve or delete local files for you.

## When you contact support

Sending a report is optional. Email may disclose your address, name, message, technical details and attachments. A
public GitHub issue may disclose your username and anything you post to anyone, including search engines. Use
[the support checklist](../../SUPPORT.md) to minimise what you share. Do not send photographs of people, passwords or full logs.

For support correspondence handled by the publisher, the controller is Andrea Vivoda, reachable at the address above.
The purposes are answering requests, investigating faults and protecting users. Where the GDPR applies, the legal
basis is legitimate interests in supporting and securing the application. Identifiable details of private reports
are kept only as long as needed to resolve and follow up on the issue, then deleted or anonymised unless needed for
legal obligations or claims. Public issues can remain in project history.

## Your choices and rights

If you have shared personal data for reporting purposes you may, depending on the applicable legislation, request
access to, rectification, erasure, restriction or portability of the personal data held by the publisher, object to
processing based on legitimate interests and lodge a complaint with a competent data protection authority. Email
[info@andreavivoda.com](mailto:info@andreavivoda.com) with enough information to locate the relevant correspondence.
