"""Without a screen the player waits for one (display.init_video) instead of failing every few seconds."""
import unittest
from unittest import mock

import pygame

from lpsbasic import display


class ScreenWaitTest(unittest.TestCase):
    def test_waits_until_the_screen_is_back(self):
        answers = [pygame.error("kmsdrm not available")] * 3 + [None]
        slept = []

        def init():
            a = answers.pop(0)
            if a:
                raise a

        with mock.patch.object(pygame.display, "init", side_effect=init), \
                mock.patch.object(pygame.display, "quit"), \
                self.assertLogs("lps", level="INFO") as logs:
            waited = display.init_video(sleep=slept.append)
        self.assertEqual(waited, 3 * display.SCREEN_RETRY_S)
        self.assertEqual(slept, [display.SCREEN_RETRY_S] * 3)
        text = "\n".join(logs.output)
        self.assertEqual(text.count("No screen (kmsdrm not available"), 1)     # said once, not at every try
        self.assertIn("Screen found after 9 s", text)

    def test_a_screen_at_once(self):
        with mock.patch.object(pygame.display, "init"):
            self.assertEqual(display.init_video(sleep=self.fail), 0)


if __name__ == "__main__":
    unittest.main()
