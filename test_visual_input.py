"""Regression tests for background draft input. O(test image pixels), no OS input."""
import unittest
from collections import deque
from threading import Event
from unittest.mock import Mock, patch

from actions import Tasks
import visual_input as vision


class VisualTests(unittest.TestCase):
    def test_no_submit(self) -> None:
        """Block control characters including submission and clipboard shortcuts."""
        for text in ("x\n", "x\r", "\t", "\x16", "\x1b", "x"*257):
            with self.assertRaises(ValueError):
                vision.validate_draft(text)

    def test_receipt(self) -> None:
        """Existing text and partial results cannot confirm draft insertion."""
        self.assertFalse(vision.verify_draft("今天", "今天","今天"))
        self.assertFalse(vision.verify_draft("", "今","今天"))
        self.assertTrue(vision.verify_draft("", "今 天","今天"))

    @patch("visual_input.classify",return_value="surface")
    @patch("visual_input.message")
    def test_window_delivery(self, dispatch: Mock, classify: Mock) -> None:
        """Send text only to an owned window."""
        space=Mock()
        space.window.return_value=77
        space.owns.return_value=True
        vision.write_characters(space,77,"字",Event())
        dispatch.assert_called_once_with(77,vision.WM_CHAR,ord("字"),1)
        space.owns.return_value=False
        with self.assertRaises(ValueError):
            vision.write_characters(space,77,"新",Event())
        self.assertEqual(dispatch.call_count,1)

    def test_relocate(self) -> None:
        """Repeating the same coordinate after observe is not relocation."""
        session=Tasks.__new__(Tasks)
        session.visual_attempts=deque(maxlen=8)
        session.check_previous_attempt(dict(x=500,y=495),"frame")
        with self.assertRaises(ValueError):
            session.check_previous_attempt(dict(x=503,y=493),"frame")
        session.check_previous_attempt(dict(x=622,y=842),"frame")

    def test_find_box(self) -> None:
        """Coordinates are derived from bounds, not an application's layout."""
        pixels=vision.np.zeros((400,600,3),dtype=vision.np.uint8)
        pixels[50:100,150:480]=255
        self.assertTrue(vision.select_region(pixels,dict(x=500,y=180)))
        with self.assertRaises(ValueError):
            vision.select_region(pixels,dict(x=500,y=495))
