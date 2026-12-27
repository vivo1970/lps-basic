# Live Photo Show Basic security

Committers and reviewers: Andrea Vivoda (GitHub user: vivo1970).

Approvers: Andrea Vivoda (GitHub user: vivo1970).

## Report a security concern

Email [info@andreavivoda.com](mailto:info@andreavivoda.com) with the subject **[Security] Live Photo Show Basic**. Please keep
reports about suspected vulnerabilities out of public GitHub Issues.

Include the affected version, operating system, the services in use (`[Services]` section), impact, a short
description and a safe way to reproduce it with test data. Redact passwords, addresses and identifying paths. Do not
send private photos or executable attachments. Reports are reviewed on a best-effort basis; please coordinate public
disclosure with the maintainer. Routine errors belong in [Support](SUPPORT.md).

## Trust boundaries

Live Photo Show Basic is made for a small, private network: one camera, one access point, one display device.

- **Plain FTP.** The built-in FTP server (Windows) and Camera Port (Android) use FTP without encryption. User name,
  password and photos travel readable on the Wi-Fi network. Protect the network with WPA2/WPA3, **change the default
  FTP user and password** (`camera` / `camera`), and never forward FTP ports from the Internet.
- **Listening addresses.** With `[Network] server_address` set, the Windows services answer only on that address.
  With it empty, the FTP server answers on every network of the PC, including office or public networks: set it in the field.
- **Firewall.** `setup-network.ps1` allows incoming connections to `LPS-Basic.exe` on all network profiles (the
  access point's network is usually classified as "Public"). Remove the rule "Live Photo Show Basic" when the PC is no longer
  used for Live Photo Show Basic.
- **DHCP.** The built-in DHCP server starts only on an adapter with a fixed address, so it does not compete with a
  router's DHCP server. Do not enable it on a network that already has one.
- **File access.** FTP clients are confined to the photo folder; names that leave it, Windows device names and
  alternate data streams are refused. Uploads may overwrite or delete files in that folder: do not use a folder with
  other valuable files.
- **Photos on screen.** Every photo the camera sends is shown publicly. Anyone who can log in to the FTP server can
  put an image on the screen.
- **Configuration file.** `lps-basic.ini` stores the FTP password in plain text. Restrict access to the PC.

## Verify a download

Releases list the SHA-256 checksum of each file. In PowerShell run `Get-FileHash -Algorithm SHA256 <file>` and compare
the result with the release notes. Stop if the digest differs. A match checks file integrity, not publisher identity.
The Windows executable and the Android APK are not signed by a commercial certificate: Windows SmartScreen and Android
may show a warning.
