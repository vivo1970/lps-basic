"""Movement of the start screen, against burn-in of screens that show it for a long time.

The logo scrolls without stopping through the band at the top: it leaves on the right and comes back on the left.
Below it the text and the QR code move up and down in steps (a pause, then a slow move), in opposite directions,
from one end of their space to the other and back. The same numbers on Windows, Android and the Raspberry Pi.
"""

LOGO_CROSS_S = 40.0   # seconds for the logo to cross the band
PAUSE_S = 8.0         # still between two moves
MOVE_S = 4.0          # one move
STEPS = 4             # moves from one end to the other

_SEGMENT_S = PAUSE_S + MOVE_S


def logo_x(t, band_width, logo_width):
    """Left edge of the logo at t seconds: from the middle to the right, then in again from the left."""
    span = band_width + logo_width
    if span <= 0:
        return 0.0
    phase = (0.5 + t / LOGO_CROSS_S) % 1.0     # 0.5 = in the middle at the start
    return -logo_width + phase * span


def vertical_fraction(t):
    """0 = the text at the top of its space (QR code at the bottom), 1 = the other way round; 0.5 at the start."""
    u = t / _SEGMENT_S + STEPS / 2.0           # starts in the middle, with a pause
    k = int(u // 1) % (2 * STEPS)
    within = (u % 1.0) * _SEGMENT_S
    progress = 0.0 if within < PAUSE_S else _smooth((within - PAUSE_S) / MOVE_S)
    if k < STEPS:
        return (k + progress) / STEPS
    return 1.0 - (k - STEPS + progress) / STEPS


def spread(t):
    """0 = the two QR blocks together in the middle (the start), 1 = apart as far as they go: one to the right, the
    other to the left; follows the up and down steps."""
    return abs(2.0 * vertical_fraction(t) - 1.0)


def offset(fraction, space, size):
    """Top of an element of the given size in its space: 0 .. space - size. Taller than its space (negative range):
    it scrolls, so that its hidden part shows too."""
    return fraction * (space - size)


def _smooth(x):
    x = min(1.0, max(0.0, x))
    return x * x * (3.0 - 2.0 * x)
