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

import pygame

from .imaging import Canvas
from .info import CONTACT

log = logging.getLogger("lps")

STATUS_COLOR = (150, 150, 150)
PROBLEM_COLOR = (255, 150, 110)
TITLE_COLOR = (215, 215, 215)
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

    def draw(self, img, x, y, alpha=255):
        img.alpha = alpha
        img.draw(dstrect=(x, y, img.width, img.height))

    def present(self):
        self.renderer.present()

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

    def clear(self, color):
        self.screen.fill(color)

    def draw(self, img, x, y, alpha=255):
        if alpha < 255:
            img.set_alpha(alpha)
            self.screen.blit(img, (x, y))
            img.set_alpha(None)
        else:
            self.screen.blit(img, (x, y))

    def present(self):
        pygame.display.flip()

    def screenshot(self, path):
        pygame.image.save(self.screen, path)

    def close(self):
        pass


class Display:
    def __init__(self, cfg, title, warnings):
        self.cfg = cfg
        self.warnings = warnings
        if not cfg.keep_awake:
            os.environ["SDL_VIDEO_ALLOW_SCREENSAVER"] = "1"
        pygame.display.init()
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
        self.font_size = max(14, self.canvas.stage[1] // 40)
        self.font = _font(self.font_size)
        self.current = None      # image shown (screen size)
        self.previous = None
        self.overlay = None      # text image (screen size, transparent) or None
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
        if not self.dirty and self.transition is None:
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
            b.draw(self.overlay, 0, 0)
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

    def set_text(self, lines, qrs=()):
        """Text on the start screen: list of (text, kind) with kind 'title', 'status', 'problem' or ''. None hides it.
        Lines are shown with one empty line between them (empty entries are ignored), the logo above them and
        the contact address at the bottom. qrs: [(rows of booleans, caption)]: one QR code in the bottom right corner, a
        second one in the bottom left corner."""
        if lines is None:
            if self.overlay is not None:
                self.overlay = None
                self.dirty = True
            return
        sw, sh = self.canvas.stage
        stage = pygame.Surface((sw, sh), pygame.SRCALPHA)
        line_h = self.font.get_linesize()
        edge = max(16, sh // 30)
        top = edge
        logo = self._logo(max(48, sh // 7))
        if logo is not None:
            stage.blit(logo, ((sw - logo.get_width()) // 2, top))
            top += logo.get_height() + edge // 2
        contact = self.font.render(CONTACT, True, STATUS_COLOR)
        bottom = sh - edge - contact.get_height()
        stage.blit(contact, ((sw - contact.get_width()) // 2, bottom))
        bottom -= edge // 2
        rendered = []            # rendered parts; None = empty line between two lines
        max_w = sw - 2 * max(40, sw // 30)
        qrs = list(qrs or [])[:2]
        if qrs:     # the text stays between the QR codes in the corners
            max_w = min(max_w, sw - 2 * (min(sw, sh) // 4 + 2 * max(20, min(sw, sh) // 30)))
        for text, kind in lines:
            if not text:
                continue
            color = {"title": TITLE_COLOR, "problem": PROBLEM_COLOR}.get(kind, STATUS_COLOR)
            if rendered:
                rendered.append(None)
            for part in _wrap(self.font, text, max_w):
                rendered.append(self.font.render(part, True, color))
        total = line_h * len(rendered)
        y = max(top, top + (bottom - top - total) // 2)
        for r in rendered:
            if r is not None:
                stage.blit(r, ((sw - r.get_width()) // 2, y))
            y += line_h
        for i, (rows, caption) in enumerate(qrs):
            self._draw_qr(stage, rows, caption, right=(i == len(qrs) - 1))
        if self.cfg.screen_rotation:
            stage = pygame.transform.rotate(stage, -self.cfg.screen_rotation)
        self.overlay = self.backend.image(stage)
        self.dirty = True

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

    def _draw_qr(self, stage, rows, caption, right=True):
        """Dark modules on a white square with the 4-module quiet zone that phones need, caption above it;
        in the bottom right (or left) corner."""
        sw, sh = stage.get_size()
        n = len(rows) + 8
        scale = max(2, min(sw, sh) // 4 // n)
        side = n * scale
        margin = max(20, min(sw, sh) // 30)
        x0, y0 = (sw - margin - side if right else margin), sh - margin - side
        stage.fill((255, 255, 255), (x0, y0, side, side))
        for y, row in enumerate(rows):
            for x, dark in enumerate(row):
                if dark:
                    stage.fill((0, 0, 0), (x0 + (x + 4) * scale, y0 + (y + 4) * scale, scale, scale))
        if caption:
            r = self.font.render(caption, True, STATUS_COLOR)
            x = min(max(margin // 2, x0 + (side - r.get_width()) // 2), sw - margin // 2 - r.get_width())
            stage.blit(r, (x, y0 - r.get_height() - 4))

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
