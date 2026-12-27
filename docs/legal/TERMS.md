# Live Photo Show Basic terms of use

Live Photo Show Basic is a free, independent application by Andrea Vivoda that shows, full screen, the photos a camera sends over
a local network. It is an open-source project distributed under the MIT License. Questions about these terms can be
sent to [info@andreavivoda.com](mailto:info@andreavivoda.com).

## Software rights

The [MIT License](../../LICENSE) governs your rights to use, copy, modify, distribute, sublicense and sell copies of the
covered software. Include the copyright and permission notices as required by that license. These terms do not narrow
those permissions. If a statement here conflicts with the MIT License concerning the covered software, the license
controls.

Third-party components and apps, including Camera Port, retain their own licenses and terms. See the
[third-party notices](LICENSE-NOTICE.md). No rights to third-party trademarks are granted; see the
[disclaimer](DISCLAIMER.md).

## Requirements and cost

Live Photo Show Basic requires no subscription, payment, account or activation key. You provide the camera, the Wi-Fi access
point and the device that shows the photos. Third-party apps (such as Camera Port) and Microsoft Store extensions
(for HEIC photos on Windows) are subject to their own terms.

## What running the application does

- **Windows:** with the built-in services enabled, Live Photo Show Basic opens an FTP server and a DHCP server on the PC and
  writes received photos to the photo folder. The optional `setup-network.ps1` changes firewall rules and, if asked,
  a network adapter's address. Review [Security](../../SECURITY.md) before using it
  on a shared or managed computer.
- **Android:** Live Photo Show Basic reads, without changing them, the photos that Camera Port stores in `DCIM/CameraPort`.

Show only photographs you are authorised to display publicly, and respect the rights of the people portrayed. You
retain your rights in your photographs; running Live Photo Show Basic does not grant the publisher any license to them. See
[Privacy](PRIVACY.md).

## Support, updates and liability

[Community support](../../SUPPORT.md) is provided on a best-effort basis. There is no promised response time, update
schedule or guarantee of compatibility with future cameras, apps or operating system releases.

The software is provided "as is" under the warranty disclaimer and limitation of liability in the MIT License. These
provisions apply only to the extent permitted by applicable law. Nothing here excludes mandatory rights or liabilities
that cannot lawfully be excluded.
