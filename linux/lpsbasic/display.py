"""Full-screen output with pygame (SDL2). On the Raspberry Pi it draws directly on the HDMI output (KMS/DRM),
without a desktop. Frames arrive already fitted and turned to screen orientation (see imaging.py); this module
only shows them, runs the transitions and draws the start/status text.

Two ways of drawing:
- GPU (default): every photo becomes a texture in the graphics memory once; transitions are composed by the graphics
  chip, in step with the screen refresh. On a Raspberry Pi 3B+ at 1920x1080: 60 frames per second.
- software (fallback when no GPU renderer can be created): frames composed by the processor and copied to the
  screen (on a Pi 3B+ about 20 frames per second for FADE). LPS_BASIC_RENDERER=software forces it.
"""

import logging
import os
import random
import time

import pygame

from . import motion, startqr
from .config import MIN_SCREEN_SIDE
from .imaging import Canvas
from .info import CONTACT

log = logging.getLogger("lps")

STATUS_COLOR = (150, 150, 150)
PROBLEM_COLOR = (255, 150, 110)
TITLE_COLOR = (215, 215, 215)
# QR cards of the start screen (startqr): Wi-Fi blue, LPS Send green, Settings orange
CARD_COLORS = {"wifi": (47, 128, 237), "send": (39, 174, 96), "settings": (242, 153, 74)}
_SDL_BLENDMODE_BLEND = 1
LOGO_FILE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "logo.png")
_WINDOWPOS_CENTERED_DISPLAY = 0x2FFF0000


def _ease_in_out_cubic(t):
    return 4 * t * t * t if t < 0.5 else 1 - (-2 * t + 2) ** 3 / 2


def _rotate_vector(dx, dy, rotation):
    """A direction on the stage, as seen on the screen after turning the stage clockwise by 'rotation'."""
    for _ in range(rotation // 90):
        dx, dy = -dy, dx
    return dx, dy


# direction the NEW photo moves on the stage (it enters from the opposite side)
_SLIDE_VECTORS = {"SLIDE_LEFT": (-1, 0), "SLIDE_RIGHT": (1, 0), "SLIDE_UP": (0, -1), "SLIDE_DOWN": (0, 1)}


class _GpuBackend:
    name = "GPU"

    def __init__(self, cfg, title, display_index):
        from pygame._sdl2.video import Renderer, Texture, Window
        self._Texture = Texture
        pos = _WINDOWPOS_CENTERED_DISPLAY | display_index
        if cfg.fullscreen:
            size = pygame.display.get_desktop_sizes()[display_index]
            self.window = Window(title, size=size, position=(pos, pos), fullscreen_desktop=True)
        else:
            self.window = Window(title, size=(cfg.window_width, cfg.window_height), position=(pos, pos))
        self.renderer = Renderer(self.window, vsync=True)
        self.size = tuple(self.window.size)

    def image(self, surface):
        tex = self._Texture.from_surface(self.renderer, surface)
        try:
            tex.blend_mode = _SDL_BLENDMODE_BLEND  # needed for the alpha of FADE
        except (AttributeError, pygame.error):
            pass
        return tex

    def clear(self, color):
        self.renderer.draw_color = tuple(color) + (255,)
        self.renderer.clear()

    def draw(self, img, x, y, alpha=255, src=None):
        """src: (x, y, w, h) of the image to draw only that part (a text scrolling in its band)."""
        img.alpha = alpha
        if src is None:
            img.draw(dstrect=(x, y, img.width, img.height))
        else:
            img.draw(srcrect=src, dstrect=(x, y, src[2], src[3]))

    def present(self):
        self.renderer.present()

    def set_title(self, title):
        self.window.title = title

    def screenshot(self, path):
        pygame.image.save(self.renderer.to_surface(), path)

    def close(self):
        self.renderer = None
        self.window.destroy()


class _SoftwareBackend:
    name = "software"

    def __init__(self, cfg, title, display_index):
        pygame.display.set_caption(title)
        if cfg.fullscreen:
            self.screen = pygame.display.set_mode((0, 0), pygame.FULLSCREEN, display=display_index)
        else:
            self.screen = pygame.display.set_mode((cfg.window_width, cfg.window_height), 0, display=display_index)
        self.size = self.screen.get_size()

    def image(self, surface):
        return surface.convert_alpha() if surface.get_flags() & pygame.SRCALPHA else surface.convert()

    def set_title(self, title):
        pygame.display.set_caption(title)

    def clear(self, color):
        self.screen.fill(color)

    def draw(self, img, x, y, alpha=255, src=None):
        area = None if src is None else pygame.Rect(src)
        if alpha < 255:
            img.set_alpha(alpha)
            self.screen.blit(img, (x, y), area)
            img.set_alpha(None)
        else:
            self.screen.blit(img, (x, y), area)

    def present(self):
        pygame.display.flip()

    def screenshot(self, path):
        pygame.image.save(self.screen, path)

    def close(self):
        pass


SCREEN_RETRY_S = 3          # without a screen: try again this often
SCREEN_LOG_EVERY_S = 300    # and say so in the log this often


def _hdmi_status():
    """"HDMI-A-1 disconnected" (Linux without a desktop), for the log; "" when unknown."""
    import glob
    found = []
    for path in sorted(glob.glob("/sys/class/drm/card*-HDMI-*/status")):
        try:
            with open(path) as f:
                found.append("%s %s" % (os.path.basename(os.path.dirname(path)).split("-", 1)[1], f.read().strip()))
        except OSError:
            pass
    return ", ".join(found)


def init_video(sleep=time.sleep):
    """pygame.display.init(). Without a screen (Raspberry Pi: nothing on HDMI, or a screen in standby that no longer
    answers) the player waits for one instead of failing, and starts by itself when the screen is back."""
    waited = 0
    while True:
        try:
            pygame.display.init()
            if waited:
                log.info("Screen found after %d s: starting.", waited)
            return waited
        except pygame.error as ex:
            if waited % SCREEN_LOG_EVERY_S == 0:
                hdmi = _hdmi_status()
                log.warning("No screen (%s%s): waiting for one; the player starts when the screen is back.",
                            ex, "; " + hdmi if hdmi else "")
            try:
                pygame.display.quit()
            except pygame.error:
                pass
            sleep(SCREEN_RETRY_S)
            waited += SCREEN_RETRY_S


class Display:
    def __init__(self, cfg, title, warnings):
        self.cfg = cfg
        self.warnings = warnings
        if not cfg.keep_awake:
            os.environ["SDL_VIDEO_ALLOW_SCREENSAVER"] = "1"
        init_video()
        pygame.font.init()
        if pygame.display.get_driver().lower() == "kmsdrm":
            # Without a desktop SDL would pick its desktop OpenGL renderer, which the Raspberry Pi does not have:
            # everything stays black. The Pi's graphics chip speaks OpenGL ES 2.
            os.environ.setdefault("SDL_RENDER_DRIVER", "opengles2")
            os.environ.setdefault("SDL_FRAMEBUFFER_ACCELERATION", "opengles2")
        display_index = 0
        try:
            count = len(pygame.display.get_desktop_sizes())
        except (AttributeError, pygame.error):
            count = 1
        if cfg.monitor >= 1:
            if cfg.monitor <= count:
                display_index = cfg.monitor - 1
            else:
                w = "Monitor %d not found (%d available); using the first one." % (cfg.monitor, count)
                warnings.append(w)
                log.warning(w)
        self.backend = None
        if os.environ.get("LPS_BASIC_RENDERER", "").lower() != "software":
            try:
                self.backend = _GpuBackend(cfg, title, display_index)
            except Exception as ex:
                log.warning("GPU drawing not available (%s): using software drawing.", ex)
                pygame.display.quit()
                pygame.display.init()
        if self.backend is None:
            self.backend = _SoftwareBackend(cfg, title, display_index)
        # Without a desktop (Raspberry Pi: KMS/DRM) even a "window" fills the whole screen: the cursor is hidden
        # there whatever fullscreen says. On a desktop only in full screen, so a test window keeps its cursor.
        no_desktop = pygame.display.get_driver().lower() in ("kmsdrm", "fbcon", "directfb")
        if cfg.hide_cursor and (cfg.fullscreen or no_desktop):
            pygame.mouse.set_visible(False)
        sw, sh = self.backend.size
        self.canvas = Canvas(sw, sh, cfg.screen_rotation)
        log.info("Screen %dx%d (%s), stage %dx%d, driver %s, %s drawing", sw, sh,
                 "full screen" if cfg.fullscreen else "window", self.canvas.stage[0], self.canvas.stage[1],
                 pygame.display.get_driver(), self.backend.name)
        # everything of the start screen in proportion to the short side (the same look from 1280 x 720 up, also turned)
        self.short_side = min(self.canvas.stage)
        self.font_size = max(14, self.short_side // 36)
        if self.short_side < MIN_SCREEN_SIDE:
            w = ("The screen is %d x %d: Live Photo Show Basic needs at least %d pixels on the short side "
                 "(1280 x 720 or larger); the start screen may not fit." % (sw, sh, MIN_SCREEN_SIDE))
            log.warning(w)
            warnings.append(w)
        self.font = _font(self.font_size)
        self.current = None      # image shown (screen size)
        self.previous = None
        self._qr_shift = 0
        self.overlay = None      # start screen: [(image, kind, x, y, w, h, area_top, area_height)] in stage pixels
        self._motion_t0 = None   # when the start screen appeared (its movement goes on across text updates)
        self.transition = None   # (type, start_ms, duration_ms)
        self._frames = 0
        self.shot_request = None  # path: picture of the next frame (support: kill -USR1 <pid>)
        self.dirty = True
        self._rng = random.Random()
        self._last_random = None

    # ---- frames

    def to_image(self, pil_image):
        surf = pygame.image.frombuffer(pil_image.tobytes(), pil_image.size, "RGB")
        return self.backend.image(surf)

    def set_start_frame(self, image):
        self.current = image
        self.dirty = True

    def present(self, image):
        """Starts showing a new photo with the configured transition."""
        t = self._choose_transition()
        self.previous = self.current
        self.current = image
        self.overlay = None
        self._motion_t0 = None
        if t == "CUT" or self.cfg.transition_ms <= 0:
            self.transition = None
            self.previous = None
        else:
            self.transition = (t, pygame.time.get_ticks(), self.cfg.transition_ms)
            self._frames = 0
        self.dirty = True

    @property
    def animating(self):
        return self.transition is not None

    @property
    def moving(self):
        """The start screen is shown: it moves all the time (against burn-in), so every frame is drawn."""
        return self.overlay is not None

    def _choose_transition(self):
        if self.cfg.transition != "RANDOM":
            return self.cfg.transition
        s = self.cfg.random_set
        if len(s) == 1:
            return s[0]
        while True:
            t = self._rng.choice(s)
            if t != self._last_random:
                self._last_random = t
                return t

    # ---- drawing

    def draw(self):
        """Draws one frame if needed. Returns True when a running transition has just finished."""
        if not self.dirty and self.transition is None and self.overlay is None:
            return False
        finished = False
        b = self.backend
        b.clear(self.cfg.background_color)
        if self.transition is not None:
            kind, start, dur = self.transition
            t = min(1.0, (pygame.time.get_ticks() - start) / float(dur))
            if kind == "FADE":
                if self.previous is not None:
                    b.draw(self.previous, 0, 0)
                b.draw(self.current, 0, 0, int(255 * t))
            else:
                dx, dy = _rotate_vector(*_SLIDE_VECTORS[kind], self.cfg.screen_rotation)
                w, h = b.size
                e = _ease_in_out_cubic(t)
                # the new photo comes in from -direction, the old one leaves towards +direction
                ox, oy = round(dx * w * e), round(dy * h * e)
                if self.previous is not None:
                    b.draw(self.previous, ox, oy)
                b.draw(self.current, ox - dx * w, oy - dy * h)
            self._frames += 1
            if t >= 1.0:
                elapsed = max(1, pygame.time.get_ticks() - start)
                log.info("Transition %s: %d frames in %d ms (%.0f per second)", kind, self._frames, elapsed,
                         self._frames * 1000.0 / elapsed)
                self.transition = None
                self.previous = None
                finished = True
                self.dirty = True
        elif self.current is not None:
            b.draw(self.current, 0, 0)
        if self.overlay is not None:
            self._draw_start(b)
        if self.shot_request:
            path, self.shot_request = self.shot_request, None
            try:
                b.screenshot(path)
                log.info("Screen picture saved: %s", path)
            except Exception as ex:
                log.warning("Screen picture failed: %s", ex)
        b.present()
        if self.transition is None and not finished:
            self.dirty = False
        return finished

    def set_title(self, title):
        """Window title (fullscreen = false; its colours are chosen by the desktop, not by the program)."""
        try:
            self.backend.set_title(title)
        except (AttributeError, pygame.error):
            pass

    def set_text(self, lines, cards=()):
        """Text on the start screen: list of (text, kind) with kind 'title', 'status', 'problem' or ''. None hides it.
        Lines are shown with one empty line between them (empty entries are ignored) and the contact address below
        them; the logo in a band at the top. cards: [(kind, title, [(rows of booleans, caption)])]: QR codes in
        coloured cards (startqr: Wi-Fi, LPS Send, Settings) in a row below the text. Everything moves (motion.py):
        the logo through its band, the text and the row of cards up and down in their own bands, the other way."""
        if lines is None:
            if self.overlay is not None:
                self.overlay = None
                self._motion_t0 = None
                self.dirty = True
            return
        sw, sh = self.canvas.stage
        line_h = self.font.get_linesize()
        short = min(sw, sh)
        edge = max(16, short // 30)
        parts = []
        top = edge
        logo = self._logo(max(48, short // 7))
        if logo is not None:
            parts.append(self._part(logo, "logo", 0, top, 0, sw))
            top += logo.get_height() + edge // 2
        bottom = sh - edge
        contact = self.font.render(CONTACT, True, STATUS_COLOR)

        def text_block(width, max_w):
            """The lines wrapped at max_w and centred in a block of the given width, the contact address below."""
            rendered = []        # rendered parts; None = empty line between two lines
            for text, kind in lines:
                if not text:
                    continue
                color = {"title": TITLE_COLOR, "problem": PROBLEM_COLOR}.get(kind, STATUS_COLOR)
                if rendered:
                    rendered.append(None)
                for part in _wrap(self.font, text, max_w):
                    rendered.append(self.font.render(part, True, color))
            surf = pygame.Surface((width, line_h * len(rendered) + edge // 2 + contact.get_height()), pygame.SRCALPHA)
            y = 0
            for r in rendered:
                if r is not None:
                    surf.blit(r, ((width - r.get_width()) // 2, y))
                y += line_h
            surf.blit(contact, ((width - contact.get_width()) // 2, y + edge // 2))
            return surf

        block = text_block(sw, sw - 2 * max(40, sw // 30))
        cards = [c for c in (cards or []) if c and c[2]]
        avail = bottom - top
        if not cards:
            parts.append(self._part(block, "text", 0, 0, top, avail))
        else:
            margin = max(20, short // 30)
            gap = edge
            room = short // 20   # kept free for the up and down movement
            n_max = max(len(rows) + 8 for _k, _t, entries in cards for rows, _c in entries)
            # from a third down to a fifth of the shorter side (phones read them from a distance); below that the
            # text scrolls in its band
            min_side = max(2 * n_max, short // 5)
            side = max(min_side, short // 3)
            while True:         # the largest QR codes with which the blocks fit below the text
                blocks, bgap = self._card_blocks(cards, side, sw - 2 * margin)
                bw = sum(i.get_width() for i in blocks) + bgap * (len(blocks) - 1)
                bh = max(i.get_height() for i in blocks)
                fits = bw <= sw - 2 * margin and block.get_height() + gap + bh + room <= avail
                if fits or side <= min_side:
                    break
                side = max(min_side, int(side * 0.93))
            slack = avail - block.get_height() - gap - bh
            text_area = block.get_height() + slack // 2 if slack >= 0 else max(line_h, avail - gap - bh)
            parts.append(self._part(block, "text", 0, 0, top, text_area))
            row_top = top + text_area + gap
            x = (sw - bw) // 2
            for i, im in enumerate(blocks):
                parts.append(self._part(im, "qr" if i == 0 else "qr2", x, 0, row_top, max(bh, bottom - row_top)))
                x += im.get_width() + bgap
            # two blocks (Wi-Fi + LPS Send, Settings) also move sideways, from the middle apart: room on each side
            self._qr_shift = max(0, min((sw - bw) // 2, margin * 4)) if len(blocks) == 2 else 0
        if self._motion_t0 is None:
            self._motion_t0 = time.monotonic()
        self.overlay = parts
        self.dirty = True

    def _part(self, surface, kind, x, y, area_top, area):
        """One element of the start screen; turned with the screen (screen_rotation), placed when drawn.
        logo: x moves, y fixed (area = width of its band); text, qr: x fixed, y moves within area_top .. + area."""
        w, h = surface.get_size()
        if self.cfg.screen_rotation:
            surface = pygame.transform.rotate(surface, -self.cfg.screen_rotation)
        return (self.backend.image(surface), kind, x, y, w, h, area_top, area)

    def start_positions(self, t):
        """Top-left corners in stage pixels of the start screen elements t seconds after it appeared."""
        f = motion.vertical_fraction(t)
        out = []
        for _img, kind, x, y, w, h, area_top, area in self.overlay or ():
            if kind == "logo":
                out.append((round(motion.logo_x(t, area, w)), y))
            elif kind == "text":
                out.append((x, round(area_top + motion.offset(f, area, h))))
            elif kind in ("qr", "qr2"):   # QR blocks: the other way; the two blocks also apart sideways
                dx = round(self._qr_shift * motion.spread(t)) * (-1 if kind == "qr" else 1) if self._qr_shift else 0
                out.append((x + dx, round(area_top + motion.offset(1.0 - f, area, h))))
            else:   # QR codes: the other way
                out.append((x, round(area_top + motion.offset(1.0 - f, area, h))))
        return out

    def _draw_start(self, b):
        t = time.monotonic() - (self._motion_t0 or time.monotonic())
        sw, sh = self.canvas.stage
        r = self.cfg.screen_rotation % 360
        for part, (x, y) in zip(self.overlay, self.start_positions(t)):
            img, kind, _x, _y, w, h, area_top, area = part
            if kind == "text" and h > area:
                # taller than its band: it scrolls through it, only the part inside the band is drawn (never over
                # the logo or the QR codes)
                top = max(0, area_top - y)
                end = min(h, area_top + area - y)
                if end <= top:
                    continue
                cut = end - top
                sx, sy = _to_screen(0, top, w, cut, w, h, r)
                src = (sx, sy, w, cut) if r in (0, 180) else (sx, sy, cut, w)
                b.draw(img, *_to_screen(x, y + top, w, cut, sw, sh, r), src=src)
            else:
                b.draw(img, *_to_screen(x, y, w, h, sw, sh, r))

    def _logo(self, height):
        """The logo scaled to the given height (kept between calls), or None when the file is missing."""
        cached = getattr(self, "_logo_cache", None)
        if cached is not None and cached[0] == height:
            return cached[1]
        try:
            img = pygame.image.load(LOGO_FILE)
            if pygame.display.get_surface() is not None:
                img = img.convert_alpha()
            w = max(1, round(img.get_width() * height / img.get_height()))
            img = pygame.transform.smoothscale(img, (w, height))
        except Exception as ex:
            log.warning("Logo not shown: %s", ex)
            img = None
        self._logo_cache = (height, img)
        return img

    def _card_fonts(self, side):
        """Fonts of the QR cards: a large bold title, captions a little larger than the status text, both in
        proportion to the QR codes."""
        title_size = min(int(self.font_size * 1.6), int(side * 0.2))
        caption_size = min(int(self.font_size * 1.15), int(side * 0.13))
        cached = getattr(self, "_card_font_cache", None)
        if cached is not None and cached[0] == (title_size, caption_size):
            return cached[1], cached[2]
        title = _font(title_size)
        title.set_bold(True)
        caption = _font(caption_size)
        self._card_font_cache = ((title_size, caption_size), title, caption)
        return title, caption

    def _card(self, kind, title, entries, side):
        """One QR card: the title on a band of the card's colour, the QR codes side by side (dark modules on a white
        square with the 4-module quiet zone that phones need), the caption of each below it, a frame around."""
        color = CARD_COLORS.get(kind, STATUS_COLOR)
        title_font, caption_font = self._card_fonts(side)
        pad = max(6, side // 14)
        t = title_font.render(title, True, (255, 255, 255))
        caps = [caption_font.render(c, True, color) if c else None for _rows, c in entries]
        cols = [max(side, c.get_width() if c is not None else 0) for c in caps]
        inner_w = sum(cols) + pad * (len(cols) - 1)
        w = max(inner_w, t.get_width()) + 2 * pad
        head_h = t.get_height() + pad
        cap_h = max([c.get_height() for c in caps if c is not None] or [0])
        h = head_h + pad + side + (pad // 2 + cap_h if cap_h else 0) + pad
        img = pygame.Surface((w, h), pygame.SRCALPHA)
        radius = pad
        pygame.draw.rect(img, color, (0, 0, w, h), max(2, side // 60), border_radius=radius)
        pygame.draw.rect(img, color, (0, 0, w, head_h), 0, border_top_left_radius=radius, border_top_right_radius=radius)
        img.blit(t, ((w - t.get_width()) // 2, (head_h - t.get_height()) // 2))
        x, y = (w - inner_w) // 2, head_h + pad
        for (rows, _c), c, cw in zip(entries, caps, cols):
            n = len(rows) + 8
            scale = max(1, side // n)
            q = n * scale
            qx, qy = x + (cw - q) // 2, y + (side - q) // 2
            img.fill((255, 255, 255), (qx, qy, q, q))
            for ry, row in enumerate(rows):
                for rx, dark in enumerate(row):
                    if dark:
                        img.fill((0, 0, 0), (qx + (rx + 4) * scale, qy + (ry + 4) * scale, scale, scale))
            if c is not None:
                img.blit(c, (x + (cw - c.get_width()) // 2, y + side + pad // 2))
            x += cw + pad
        return img

    def _card_blocks(self, cards, side, max_w):
        """The cards as one or two blocks side by side: Wi-Fi and LPS Send, and Settings (they move apart sideways).
        One block (as _cards_row) when there is only one kind or the two do not fit the width. -> (surfaces, gap)"""
        bgap = max(24, side // 3)
        left = [c for c in cards if c[0] != startqr.SETTINGS]
        right = [c for c in cards if c[0] == startqr.SETTINGS]
        if left and right:
            a, b = self._cards_row(left, side, max_w), self._cards_row(right, side, max_w)
            if a.get_width() + bgap + b.get_width() <= max_w:
                return [a, b], bgap
        return [self._cards_row(cards, side, max_w)], bgap

    def _cards_row(self, cards, side, max_w):
        """The cards side by side, centred; on more lines when they do not fit in max_w (narrow or turned screens)."""
        imgs = [self._card(kind, title, entries, side) for kind, title, entries in cards]
        gap = max(12, side // 6)
        lines, cur, cur_w = [], [], 0
        for im in imgs:
            if cur and cur_w + gap + im.get_width() > max_w:
                lines.append(cur)
                cur, cur_w = [], 0
            cur_w += (gap if cur else 0) + im.get_width()
            cur.append(im)
        lines.append(cur)
        widths = [sum(i.get_width() for i in ln) + gap * (len(ln) - 1) for ln in lines]
        heights = [max(i.get_height() for i in ln) for ln in lines]
        row = pygame.Surface((max(widths), sum(heights) + gap * (len(lines) - 1)), pygame.SRCALPHA)
        y = 0
        for ln, lw, lh in zip(lines, widths, heights):
            x = (row.get_width() - lw) // 2
            for im in ln:
                row.blit(im, (x, y + (lh - im.get_height()) // 2))
                x += im.get_width() + gap
            y += lh + gap
        return row

    def request_screenshot(self, path):
        """Picture of the screen, taken while the next frame is drawn."""
        self.shot_request = path
        self.dirty = True

    def screenshot(self, path):
        self.request_screenshot(path)
        self.draw()

    def close(self):
        self.current = self.previous = self.overlay = None
        self.backend.close()
        pygame.display.quit()


def _to_screen(x, y, w, h, sw, sh, rotation):
    """Top-left corner on the screen of a w x h element at (x, y) of the sw x sh stage, turned by rotation (clockwise)."""
    r = rotation % 360
    if r == 90:
        return sh - y - h, x
    if r == 180:
        return sw - x - w, sh - y - h
    if r == 270:
        return y, sw - x - w
    return x, y


def _font(size):
    try:
        return pygame.font.Font(None, int(size * 1.25))   # pygame's default font is small for its size
    except Exception:
        return pygame.font.SysFont("dejavusans,freesans,arial", size)


def _wrap(font, text, max_w):
    if font.size(text)[0] <= max_w:
        return [text]
    out, cur = [], ""
    for word in text.split(" "):
        trial = word if not cur else cur + " " + word
        if font.size(trial)[0] <= max_w or not cur:
            cur = trial
        else:
            out.append(cur)
            cur = "    " + word
    if cur:
        out.append(cur)
    return out
