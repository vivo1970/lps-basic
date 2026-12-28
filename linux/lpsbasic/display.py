"""Full-screen output with pygame (SDL2). On the Raspberry Pi it draws directly on the HDMI output (KMS/DRM),
without a desktop. Frames arrive already fitted and turned to screen orientation (see imaging.py); this module
only copies them, runs the transitions and draws the start/status text.
"""

import logging
import os
import random

import pygame

from .imaging import Canvas

log = logging.getLogger("lps")

STATUS_COLOR = (150, 150, 150)
PROBLEM_COLOR = (255, 150, 110)
TITLE_COLOR = (215, 215, 215)


def _ease_in_out_cubic(t):
    return 4 * t * t * t if t < 0.5 else 1 - (-2 * t + 2) ** 3 / 2


def _rotate_vector(dx, dy, rotation):
    """A direction on the stage, as seen on the screen after turning the stage clockwise by 'rotation'."""
    for _ in range(rotation // 90):
        dx, dy = -dy, dx
    return dx, dy


# direction the NEW photo moves on the stage (it enters from the opposite side)
_SLIDE_VECTORS = {"SLIDE_LEFT": (-1, 0), "SLIDE_RIGHT": (1, 0), "SLIDE_UP": (0, -1), "SLIDE_DOWN": (0, 1)}


class Display:
    def __init__(self, cfg, title, warnings):
        self.cfg = cfg
        self.warnings = warnings
        if not cfg.keep_awake:
            os.environ["SDL_VIDEO_ALLOW_SCREENSAVER"] = "1"
        pygame.display.init()
        pygame.font.init()
        pygame.display.set_caption(title)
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
        if cfg.fullscreen:
            self.screen = pygame.display.set_mode((0, 0), pygame.FULLSCREEN, display=display_index)
        else:
            self.screen = pygame.display.set_mode((cfg.window_width, cfg.window_height), 0, display=display_index)
        if cfg.hide_cursor and cfg.fullscreen:
            pygame.mouse.set_visible(False)
        sw, sh = self.screen.get_size()
        self.canvas = Canvas(sw, sh, cfg.screen_rotation)
        log.info("Screen %dx%d (%s), stage %dx%d, driver %s", sw, sh, "full screen" if cfg.fullscreen else "window",
                 self.canvas.stage[0], self.canvas.stage[1], pygame.display.get_driver())
        self.font_size = max(14, self.canvas.stage[1] // 40)
        self.font = _font(self.font_size)
        self.current = None      # Surface shown (screen size)
        self.previous = None
        self.overlay = None      # text Surface (screen size, transparent) or None
        self.transition = None   # (type, start_ms, duration_ms)
        self.dirty = True
        self._rng = random.Random()
        self._last_random = None

    # ---- frames

    def to_surface(self, pil_image):
        surf = pygame.image.frombuffer(pil_image.tobytes(), pil_image.size, "RGB")
        return surf.convert()

    def set_start_frame(self, surface):
        self.current = surface
        self.dirty = True

    def present(self, surface):
        """Starts showing a new photo with the configured transition."""
        t = self._choose_transition()
        self.previous = self.current
        self.current = surface
        self.overlay = None
        if t == "CUT" or self.cfg.transition_ms <= 0:
            self.transition = None
            self.previous = None
        else:
            self.transition = (t, pygame.time.get_ticks(), self.cfg.transition_ms)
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
        scr = self.screen
        scr.fill(self._screen_background())
        if self.transition is not None:
            kind, start, dur = self.transition
            t = min(1.0, (pygame.time.get_ticks() - start) / float(dur))
            if kind == "FADE":
                if self.previous is not None:
                    scr.blit(self.previous, (0, 0))
                self.current.set_alpha(int(255 * t))
                scr.blit(self.current, (0, 0))
                self.current.set_alpha(None)
            else:
                dx, dy = _rotate_vector(*_SLIDE_VECTORS[kind], self.cfg.screen_rotation)
                w, h = scr.get_size()
                e = _ease_in_out_cubic(t)
                # the new photo comes in from -direction, the old one leaves towards +direction
                ox, oy = round(dx * w * e), round(dy * h * e)
                if self.previous is not None:
                    scr.blit(self.previous, (ox, oy))
                scr.blit(self.current, (ox - dx * w, oy - dy * h))
            if t >= 1.0:
                self.transition = None
                self.previous = None
                finished = True
                self.dirty = True
        elif self.current is not None:
            scr.blit(self.current, (0, 0))
        if self.overlay is not None:
            scr.blit(self.overlay, (0, 0))
        pygame.display.flip()
        if self.transition is None and not finished:
            self.dirty = False
        return finished

    def _screen_background(self):
        return self.cfg.background_color

    def set_text(self, lines):
        """Text on the start screen: list of (text, kind) with kind 'title', 'status', 'problem' or ''. None hides it."""
        if lines is None:
            if self.overlay is not None:
                self.overlay = None
                self.dirty = True
            return
        sw, sh = self.canvas.stage
        stage = pygame.Surface((sw, sh), pygame.SRCALPHA)
        rendered = []
        max_w = sw - 2 * max(40, sw // 30)
        for text, kind in lines:
            color = {"title": TITLE_COLOR, "problem": PROBLEM_COLOR}.get(kind, STATUS_COLOR)
            if not text:
                rendered.append(None)
                continue
            for part in _wrap(self.font, text, max_w):
                rendered.append(self.font.render(part, True, color))
        line_h = self.font.get_linesize()
        total = line_h * len(rendered)
        y = max(10, (sh - total) // 2)
        for r in rendered:
            if r is not None:
                stage.blit(r, ((sw - r.get_width()) // 2, y))
            y += line_h
        if self.cfg.screen_rotation:
            stage = pygame.transform.rotate(stage, -self.cfg.screen_rotation)
        self.overlay = stage
        self.dirty = True

    def close(self):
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
