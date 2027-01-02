#!/bin/bash
# Live Photo Show Basic - installation on a Raspberry Pi with Raspberry Pi OS Lite (64-bit).
#
#   sudo ./setup-pi.sh            install or update (needs Internet once)
#   sudo ./setup-pi.sh --remove   remove the program and its services (keeps settings and photos)
#
# Optional, for an installation without questions:
#   LPS_SSID=LPS-Basic LPS_PASSWORD=... LPS_COUNTRY=IT sudo -E ./setup-pi.sh

set -euo pipefail

HERE="$(cd "$(dirname "$0")" && pwd)"
# release archive: lpsbasic/ next to this script; repository: linux/setup/setup-pi.sh with linux/lpsbasic/
[ -d "$HERE/lpsbasic" ] || HERE="$(dirname "$HERE")"
APP_DIR=/opt/lps-basic
UNIT_DIR=/etc/systemd/system
JOURNAL_CONF_DIR=/etc/systemd/journald.conf.d
JOURNAL_CONF=$JOURNAL_CONF_DIR/99-lps-persistent.conf
BOOT=/boot/firmware
[ -d "$BOOT" ] || BOOT=/boot
CONFIG="$BOOT/lps-basic.ini"
DRIVER_SRC=/usr/local/src/8821au-20210708
# USB ids of RTL8821AU/RTL8811AU adapters (TP-Link Archer T2U Plus = 2357:0120)
RTL8821AU_IDS="2357:0120 2357:011e 2357:011f 0bda:0811 0bda:0821 0bda:8822 0bda:a811"

say()  { printf '\n\033[1m%s\033[0m\n' "$*"; }
warn() { printf '\033[33m! %s\033[0m\n' "$*"; }
die()  { printf '\033[31mError: %s\033[0m\n' "$*" >&2; exit 1; }

[ "$(id -u)" -eq 0 ] || die "run it with sudo:  sudo ./setup-pi.sh"
RUN_USER="${LPS_USER:-${SUDO_USER:-}}"
if [ -z "$RUN_USER" ] || [ "$RUN_USER" = root ]; then
    die "run it with sudo from your normal user account (the program runs as that user)"
fi
id "$RUN_USER" >/dev/null 2>&1 || die "user $RUN_USER not found"

ask() {  # ask "question" default -> answer (from the terminal even when the script is piped)
    local answer
    if [ -t 0 ] || [ -r /dev/tty ]; then
        read -r -p "$1 [$2]: " answer </dev/tty || true
    fi
    echo "${answer:-$2}"
}

# ------------------------------------------------------------------ remove
if [ "${1:-}" = "--remove" ]; then
    say "Removing Live Photo Show Basic"
    systemctl disable --now lps-basic.service lps-basic-network.service lps-basic-web.service 2>/dev/null || true
    rm -f "$UNIT_DIR/lps-basic.service" "$UNIT_DIR/lps-basic-network.service" "$UNIT_DIR/lps-basic-web.service" \
          "$UNIT_DIR/lps-basic-photos@.service"
    systemctl daemon-reload
    if [ -f "$JOURNAL_CONF" ]; then  # back to the Raspberry Pi OS system log (in memory only)
        rm -f "$JOURNAL_CONF"
        systemctl restart systemd-journald 2>/dev/null || true
    fi
    rm -rf "$APP_DIR"
    echo "Removed. Kept: $CONFIG and the photos in ~$RUN_USER/Pictures/LPS-Basic."
    echo "The Wi-Fi driver (if it was installed) stays; remove it with: sudo $DRIVER_SRC/remove-driver.sh"
    exit 0
fi

[ -d "$HERE/lpsbasic" ] || die "the folder lpsbasic is missing next to this script (extract the whole archive)"
VERSION="$(sed -n 's/^VERSION = "\(.*\)"/\1/p' "$HERE/lpsbasic/info.py")"
say "Live Photo Show Basic $VERSION - installation for user $RUN_USER"
grep -qa "Raspberry Pi" /proc/device-tree/model 2>/dev/null || warn "this does not look like a Raspberry Pi"
case "$(uname -m)" in aarch64) ;; *) warn "a 64-bit Raspberry Pi OS is recommended (this one is $(uname -m))";; esac

if [ "$(systemctl get-default)" = "graphical.target" ]; then
    warn "This Raspberry Pi OS starts a desktop, which keeps the screen for itself."
    if [ "$(ask 'Start the Pi without the desktop from now on (recommended)? y/n' y)" = "y" ]; then
        systemctl set-default multi-user.target
        NEED_REBOOT=1
    else
        warn "Live Photo Show Basic will not be able to use the screen while the desktop runs."
    fi
fi

# ------------------------------------------------------------------ packages
say "1/5  System packages"
export DEBIAN_FRONTEND=noninteractive
apt-get update -q
# libegl-mesa0 and libgl1-mesa-dri: the graphics driver for full screen without a desktop (not part of Raspberry Pi OS Lite)
apt-get install -y -q python3 python3-pygame python3-pil python3-pyftpdlib hostapd dnsmasq-base iw rfkill \
    libegl1 libgles2 libegl-mesa0 libgl1-mesa-dri
# hostapd is started by lps-basic-network, never by its own service
systemctl disable --now hostapd.service >/dev/null 2>&1 || true
systemctl mask hostapd.service >/dev/null 2>&1 || true

# ------------------------------------------------------------------ Wi-Fi adapter driver
say "2/5  USB Wi-Fi adapter"
usb_ids() { for d in /sys/bus/usb/devices/*; do [ -r "$d/idVendor" ] && echo "$(cat "$d/idVendor"):$(cat "$d/idProduct")"; done; }
usb_wifi_up() {
    for n in /sys/class/net/*; do
        [ -d "$n/wireless" ] || [ -e "$n/phy80211" ] || continue
        readlink -f "$n/device" | grep -q /usb && return 0
    done
    return 1
}
RTL=""
for id in $(usb_ids); do
    case " $RTL8821AU_IDS " in *" $id "*) RTL="$id";; esac
done
if [ -z "$RTL" ]; then
    if usb_wifi_up; then echo "A USB Wi-Fi adapter is working."
    elif iw list 2>/dev/null | grep -qE '\b5[1-8][0-9][0-9](\.[0-9])? MHz'; then
        echo "No USB Wi-Fi adapter: the Pi's built-in Wi-Fi will be used (it has 5 GHz)."
    else warn "No USB Wi-Fi adapter found: the Pi's built-in Wi-Fi will be used (2.4 GHz only). For 5 GHz plug in a USB adapter and run setup-pi.sh again."
    fi
elif usb_wifi_up; then
    echo "RTL8821AU adapter ($RTL) found and working."
else
    echo "RTL8821AU adapter ($RTL, e.g. TP-Link Archer T2U Plus) found without a driver."
    echo "Installing the community driver morrownr/8821au-20210708 (DKMS). On a Pi 3B this takes 20-40 minutes."
    apt-get install -y -q git dkms build-essential bc
    apt-get install -y -q "linux-headers-$(uname -r)" || apt-get install -y -q raspberrypi-kernel-headers \
        || die "the kernel headers for $(uname -r) cannot be installed (update the system: sudo apt full-upgrade, reboot, run again)"
    if [ -d "$DRIVER_SRC/.git" ]; then git -C "$DRIVER_SRC" pull -q --ff-only || true
    else git clone -q --depth 1 https://github.com/morrownr/8821au-20210708.git "$DRIVER_SRC"; fi
    (cd "$DRIVER_SRC" && ./install-driver.sh NoPrompt) || die "the Wi-Fi driver could not be built (see the messages above)"
    NEED_REBOOT=1
fi

# ------------------------------------------------------------------ program
say "3/5  Program in $APP_DIR"
rm -rf "$APP_DIR/lpsbasic"
mkdir -p "$APP_DIR"
cp -r "$HERE/lpsbasic" "$APP_DIR/"
find "$APP_DIR" -name '__pycache__' -prune -exec rm -rf {} +
python3 -m compileall -q "$APP_DIR/lpsbasic" || true
usermod -aG video,render,input "$RUN_USER"

# ------------------------------------------------------------------ settings
say "4/5  Settings file $CONFIG"
if [ -f "$CONFIG" ]; then
    # same values, but the comments, new settings and section names of this version
    PYTHONPATH="$APP_DIR" python3 - "$CONFIG" <<'EOF'
import sys
from lpsbasic.default_ini import upgrade
path = sys.argv[1]
with open(path, "r", encoding="utf-8-sig") as f:
    old = f.read()
new = upgrade(old, "pi")
if new == old.replace("\r\n", "\n"):
    print("Existing settings kept.")
else:
    with open(path + ".previous", "w", encoding="utf-8", newline="\n") as f:
        f.write(old)
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(new)
    print("Settings file brought up to this version: your values are kept, new settings added with their")
    print("defaults (the old file is " + path + ".previous).")
EOF
else
    SSID="${LPS_SSID:-}"; PASSWORD="${LPS_PASSWORD:-}"; COUNTRY="${LPS_COUNTRY:-}"
    [ -n "$SSID" ] || SSID="$(ask 'Name of the Wi-Fi network for the camera' LPS-Basic)"
    while [ -z "$PASSWORD" ]; do
        read -r -s -p "Wi-Fi password (8-63 characters, no accented letters): " P1 </dev/tty; echo
        read -r -s -p "Same password again: " P2 </dev/tty; echo
        if [ "$P1" != "$P2" ]; then warn "the two passwords differ"; continue; fi
        if ! printf '%s' "$P1" | LC_ALL=C grep -Eq '^[ -~]{8,63}$'; then warn "8 to 63 characters, letters, digits and symbols"; continue; fi
        PASSWORD="$P1"
    done
    [ -n "$COUNTRY" ] || COUNTRY="$(ask 'Two-letter country code (IT, DE, FR, GB, US, ...)' IT)"
    PYTHONPATH="$APP_DIR" python3 - "$CONFIG" "$SSID" "$PASSWORD" "${COUNTRY^^}" <<'EOF'
import sys
from lpsbasic.default_ini import default_ini, set_value
path, ssid, password, country = sys.argv[1:5]
text = set_value(default_ini("pi", password, country), "AccessPoint", "ssid", ssid)
with open(path, "w", encoding="utf-8", newline="\n") as f:
    f.write(text)
EOF
    echo "Settings written."
fi
if ! (cd "$APP_DIR" && LPS_BASIC_PLATFORM=pi python3 -m lpsbasic --check "$CONFIG"); then
    warn "the settings file has errors: they are shown on the screen until you correct the file"
fi

# ------------------------------------------------------------------ services
say "5/5  Start at power-on"
cat > "$UNIT_DIR/lps-basic-network.service" <<EOF
[Unit]
Description=Live Photo Show Basic - Wi-Fi access point and DHCP for the camera
After=network-pre.target NetworkManager.service
Wants=network-pre.target

[Service]
WorkingDirectory=$APP_DIR
ExecStart=/usr/bin/python3 -m lpsbasic.netsetup $CONFIG
Environment=PYTHONUNBUFFERED=1
Restart=always
RestartSec=5

[Install]
WantedBy=multi-user.target
EOF
cat > "$UNIT_DIR/lps-basic.service" <<EOF
[Unit]
Description=Live Photo Show Basic
After=lps-basic-network.service systemd-user-sessions.service
Wants=lps-basic-network.service

[Service]
User=$RUN_USER
SupplementaryGroups=video render input
WorkingDirectory=$APP_DIR
ExecStart=/usr/bin/python3 -m lpsbasic $CONFIG
Environment=PYTHONUNBUFFERED=1
Environment=SDL_VIDEODRIVER=kmsdrm
# FTP port 21 without running as root
AmbientCapabilities=CAP_NET_BIND_SERVICE
Restart=always
RestartSec=3

[Install]
WantedBy=multi-user.target
EOF
cat > "$UNIT_DIR/lps-basic-web.service" <<EOF
[Unit]
Description=Live Photo Show Basic - settings page in the browser
After=network.target

[Service]
WorkingDirectory=$APP_DIR
ExecStart=/usr/bin/python3 -m lpsbasic.webedit $CONFIG
# the port in use, for the start screen (lpsbasic/webedit.py STATUS_FILE)
RuntimeDirectory=lps-basic-web
RuntimeDirectoryMode=0755
Environment=PYTHONUNBUFFERED=1
# "Delete photos": this service cannot open the home folders, lps-basic-photos@ does it (lpsbasic/photos.py)
Environment=LPS_PHOTOS_SERVICE=lps-basic-photos
Restart=always
RestartSec=5
# root only to write the settings file on the boot partition; everything else is locked down
NoNewPrivileges=yes
ProtectSystem=strict
ReadWritePaths=$BOOT
ProtectHome=yes
PrivateTmp=yes
PrivateDevices=yes
ProtectKernelTunables=yes
ProtectKernelModules=yes
ProtectControlGroups=yes
# AF_NETLINK: "ip addr" for the addresses and broadcast addresses of the Devices list (lpsbasic/discovery.py)
RestrictAddressFamilies=AF_INET AF_INET6 AF_UNIX AF_NETLINK
CapabilityBoundingSet=CAP_NET_BIND_SERVICE CAP_DAC_OVERRIDE CAP_FOWNER

[Install]
WantedBy=multi-user.target
EOF
# "Delete photos" of the settings page: count / delete the player's photos and the free space as the player's user;
# the result goes to /run/lps-basic-photos/<count|delete|space>.json, which the settings page reads
cat > "$UNIT_DIR/lps-basic-photos@.service" <<EOF
[Unit]
Description=Live Photo Show Basic - photos (%i)

[Service]
Type=oneshot
User=$RUN_USER
WorkingDirectory=$APP_DIR
ExecStart=/usr/bin/python3 -m lpsbasic.photos %i $CONFIG /run/lps-basic-photos/%i.json
RuntimeDirectory=lps-basic-photos
RuntimeDirectoryMode=0755
RuntimeDirectoryPreserve=yes
NoNewPrivileges=yes
EOF
# ------------------------------------------------------------------ system log
# Raspberry Pi OS keeps the system log in memory only: after an unexpected restart nothing is left to say why.
# Keep it on the card (journalctl -b -1 = the previous start), with limits: journald deletes the oldest part by itself.
mkdir -p "$JOURNAL_CONF_DIR"
cat > "$JOURNAL_CONF" <<EOF
# Live Photo Show Basic: keep the system log across restarts (written by setup-pi.sh, removed by --remove)
[Journal]
Storage=persistent
SystemMaxUse=50M
SystemKeepFree=500M
MaxRetentionSec=3month
EOF
systemd-tmpfiles --create --prefix /var/log/journal 2>/dev/null || true
systemctl restart systemd-journald 2>/dev/null && journalctl --flush 2>/dev/null || warn "the system log keeps the new settings after the next restart"

# the screen must never go dark
if [ -f "$BOOT/cmdline.txt" ] && ! grep -q consoleblank "$BOOT/cmdline.txt"; then
    sed -i '1 s/$/ consoleblank=0/' "$BOOT/cmdline.txt"
fi
# HDMI: for Linux the screen is always there. A screen in standby or on another input may stop answering on HDMI,
# and a restart of the player (after Save) would then find no screen at all. Forced on in the mode the screen uses
# now, at most 1920x1080 (the most a Raspberry Pi 3 shows at 60 Hz); left as it is when no screen answers now.
if [ -f "$BOOT/cmdline.txt" ] && ! grep -q "video=HDMI-" "$BOOT/cmdline.txt"; then
    FORCED=""
    for c in /sys/class/drm/card[0-9]-HDMI-A-[0-9]; do
        [ "$(cat "$c/status" 2>/dev/null)" = connected ] || continue
        mode=$(awk -Fx '$2 !~ /i/ && $1+0 <= 1920 && $2+0 <= 1080 { print; exit }' "$c/modes" 2>/dev/null)
        if [ -n "$mode" ]; then FORCED="$FORCED video=${c##*/card[0-9]-}:${mode}@60D"; fi
    done
    if [ -n "$FORCED" ]; then
        sed -i "1 s/\$/$FORCED/" "$BOOT/cmdline.txt"
        NEED_REBOOT=1
    else
        warn "no screen answers on HDMI now: turn it on and run this setup again, so that it stays on for Linux"
    fi
fi
systemctl daemon-reload
systemctl enable lps-basic-network.service lps-basic.service lps-basic-web.service >/dev/null

say "Done."
echo "Settings:  $CONFIG"
echo "           in a browser: http://192.168.50.1 on the Pi's Wi-Fi, or http://$(hostname).local (password: livephotoshow, until you change it)"
echo "           or on a computer (SD card, boot partition), or here: sudo nano $CONFIG"
echo "Photos:    ~$RUN_USER/Pictures/LPS-Basic"
echo "Log:       journalctl -u lps-basic -u lps-basic-network -u lps-basic-web"
echo "           kept across restarts: journalctl -b -1 = the previous start (at most 50 MB, 3 months)"
if [ "${NEED_REBOOT:-0}" = 1 ]; then
    echo
    echo "Restart the Pi to finish:  sudo reboot"
else
    systemctl restart lps-basic-network.service lps-basic.service lps-basic-web.service
    echo "Live Photo Show Basic is running. It starts by itself at every power-on."
fi
