"""Product name, version and the platform the program runs on."""

import os
import sys

NAME = "Live Photo Show Basic"
VERSION = "0.3.3"
CONTACT = "info@andreavivoda.com"
WEBSITE = "https://www.andreavivoda.com/"   # the contact address links to it (settings page; start screens with a pointer)


def is_raspberry_pi():
    """True on a Raspberry Pi (any model). LPS_BASIC_PLATFORM=pi|linux|windows overrides it (tests)."""
    forced = os.environ.get("LPS_BASIC_PLATFORM", "").lower()
    if forced:
        return forced == "pi"
    try:
        with open("/proc/device-tree/model", "rb") as f:
            return b"Raspberry Pi" in f.read()
    except OSError:
        return False


def platform_name():
    """'pi', 'linux' or 'windows' (also 'linux' for other Unix systems)."""
    forced = os.environ.get("LPS_BASIC_PLATFORM", "").lower()
    if forced in ("pi", "linux", "windows"):
        return forced
    if sys.platform.startswith("win"):
        return "windows"
    return "pi" if is_raspberry_pi() else "linux"


def platform_label(platform):
    return {"pi": "the Raspberry Pi", "windows": "Windows"}.get(platform, "Linux")
