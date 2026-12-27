# Live Photo Show Basic support

| What you need | Where to go |
|---|---|
| Windows setup and use | [Windows guide](docs/WINDOWS-USER-GUIDE.md) |
| Android setup and use | [Android guide](docs/ANDROID-USER-GUIDE.md) |
| Known problems and feature requests | Search the public GitHub Issues of this repository |
| Reproducible, non-sensitive bug | Open a new GitHub issue |
| Private assistance or privacy request | [info@andreavivoda.com](mailto:info@andreavivoda.com) |
| Suspected vulnerability | [Report privately](SECURITY.md#report-a-security-concern) |

Public issues are visible to everyone. Use email if you prefer not to create a GitHub account or if a report contains
private information. Never send passwords.

## Before reporting a problem

1. Read the start screen of Live Photo Show Basic: it shows the address to enter in the camera, the state of the services and
   configuration problems (lines starting with `!`).
2. Check the troubleshooting table of the [Windows guide](docs/WINDOWS-USER-GUIDE.md#troubleshooting) or the
   [Android guide](docs/ANDROID-USER-GUIDE.md#troubleshooting).
3. Try with one small JPEG photo from the camera.

## What to include

```text
Live Photo Show Basic version and platform (Windows / Android) and where you got it (release or source commit)
Windows version, or phone model and Android version
Camera model and firmware; access point / hotspot used
[Services] section of lps-basic.ini (remove the password)
Steps to reproduce, expected result, actual result and exact text on the screen
File format and approximate megapixels of the photos
Frequency and last version that worked
What you have already tried
```

## Finding and sharing diagnostics

- **Windows:** `lps-basic.log` next to `LPS-Basic.exe` (or in `%LOCALAPPDATA%\LPS-Basic` if that folder is not writable).
- **Android:** `adb logcat -s LPS` (requires USB debugging).

Share only a short excerpt around the failure. Remove file names, folder paths, addresses and device names you
consider private.

## Remove Live Photo Show Basic

- **Windows:** delete the program folder; see [Privacy](docs/legal/PRIVACY.md#removing-local-data) for photos, firewall rules
  and network settings.
- **Android:** uninstall the app.
