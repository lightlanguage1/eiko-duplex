"""Regression tests for background draft input. O(test image pixels), no OS input."""
import unittest
from collections import deque
from threading import Event
from unittest.mock import AsyncMock, Mock, patch
from types import SimpleNamespace
from backend import native_apps
from backend.actions import Step

from backend.actions import Tasks
from backend import visual_input as vision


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

    @patch("backend.visual_input.classify",return_value="surface")
    @patch("backend.visual_input.message")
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
        self.assertFalse(session.visual_attempts)
        session.visual_attempts.append((500,495,"frame",b"",True))
        with self.assertRaises(ValueError):
            session.check_previous_attempt(dict(x=503,y=493),"frame")
        session.check_previous_attempt(dict(x=622,y=842),"frame")

    @patch("backend.visual_input.foreground_handle",return_value=99)
    @patch("backend.visual_input.classify",return_value="qt51514qwindowicon")
    @patch("backend.visual_input.message")
    def test_focus_scope(self, dispatch: Mock, classify: Mock, foreground: Mock) -> None:
        """Pair local notifications even after cancellation, without changing OS focus."""
        space=Mock()
        space.window.return_value=77
        space.owns.side_effect=lambda handle: handle==77
        with self.assertRaises(InterruptedError):
            with vision.local_focus(space,77):
                raise InterruptedError
        self.assertEqual([call.args for call in dispatch.call_args_list],[(77,7),(77,8)])
        dispatch.reset_mock()
        foreground.return_value=77
        with vision.local_focus(space,77):
            pass
        dispatch.assert_not_called()

    @patch("backend.visual_input.foreground_handle",side_effect=[99,77])
    @patch("backend.visual_input.classify",return_value="qt51514qwindowicon")
    @patch("backend.visual_input.message")
    def test_user_took_focus(self, dispatch: Mock, classify: Mock, foreground: Mock) -> None:
        """Do not send a blur signal to a newly active application."""
        space=Mock()
        space.window.return_value=77
        space.owns.side_effect=lambda handle: handle==77
        with vision.local_focus(space,77):
            pass
        dispatch.assert_called_once_with(77,7)

    @patch("backend.visual_input.read_region",side_effect=["工具栏","","晚 安"])
    def test_two_character_patch(self, reader: Mock) -> None:
        """A short draft may only be readable in the changed portion of a field."""
        before=vision.np.zeros((120,620,3),dtype=vision.np.uint8)
        after=before.copy()
        after[12:28,15:44]=255
        box=(0,0,620,120)
        reply=vision.confirm_draft((before,after),box,"","晚安")
        self.assertIn("晚 安",reply)
        self.assertEqual(reader.call_count,3)
        self.assertEqual(reader.call_args_list[1].args[1],reader.call_args_list[2].args[1])

    def test_caret_is_not_writing(self) -> None:
        """A caret alone must not allow a successful receipt."""
        before=vision.np.zeros((90,220,3),dtype=vision.np.uint8)
        after=before.copy()
        after[13:32,10:12]=255
        with self.assertRaisesRegex(ValueError,"未核实"):
            vision.confirm_draft((before,after),(0,0,220,90),"","晚安")

    def test_find_box(self) -> None:
        """Coordinates are derived from bounds, not an application's layout."""
        pixels=vision.np.zeros((400,600,3),dtype=vision.np.uint8)
        pixels[50:100,150:480]=255
        self.assertTrue(vision.select_region(pixels,dict(x=500,y=180)))
        with self.assertRaises(ValueError):
            vision.select_region(pixels,dict(x=500,y=495))


class DeliveryTests(unittest.IsolatedAsyncioTestCase):
    """Run the worker context, native dispatch boundary and history together."""

    def setUp(self) -> None:
        self.session=Tasks.__new__(Tasks)
        self.session.visual_attempts=deque(maxlen=8)
        self.session.surface=SimpleNamespace(perform=AsyncMock())
        self.session.journal=Mock()
        self.session.epoch=1
        self.session.verify_visual_target=AsyncMock(return_value="frame")
        self.params=dict(x=615,y=826,text="测试")
        self.job=Step("test","visual_draft",self.params,1)

    async def test_preflight_retry(self) -> None:
        self.session.surface.perform.side_effect=ValueError("未写入")
        with self.assertRaises(ValueError):
            await self.session.dispatch_visual(self.job,self.params)
        self.session.check_previous_attempt(self.params,"frame")
        self.assertFalse(self.session.visual_attempts)
        self.assertEqual(self.session.journal.event.call_args.kwargs["phase"],"not_dispatched")

    @patch("backend.native_apps.user.SendMessageTimeoutW",return_value=0)
    async def test_timed_out_character(self, send: Mock) -> None:
        import asyncio
        async def deliver(name: str, params: dict, stop: Event) -> None:
            await asyncio.to_thread(native_apps.message,77,vision.WM_CHAR,65)
        self.session.surface.perform.side_effect=deliver
        with self.assertRaises(ValueError):
            await self.session.dispatch_visual(self.job,self.params)
        with self.assertRaisesRegex(ValueError,"可能已写入"):
            self.session.check_previous_attempt(self.params,"frame")
        self.assertIsNone(native_apps.active_dispatch.get())

    @patch("backend.native_apps.user.SendMessageTimeoutW",return_value=1)
    async def test_focus_click_only(self, send: Mock) -> None:
        async def deliver(name: str, params: dict, stop: Event) -> None:
            native_apps.message(77,native_apps.WM_DOWN)
            raise ValueError("输入前核验失败")
        self.session.surface.perform.side_effect=deliver
        with self.assertRaises(ValueError):
            await self.session.dispatch_visual(self.job,self.params)
        self.assertFalse(self.session.visual_attempts)

    @patch("backend.visual_input.USER.GetForegroundWindow",return_value=99)
    @patch("backend.attached_window.window_record",return_value=None)
    def test_unreadable_foreground(self, record: Mock, foreground: Mock) -> None:
        from backend import attached_window
        self.assertEqual(attached_window.foreground_handle(),0)
        self.assertEqual(vision.foreground_handle(),99)
        space=Mock()
        space.owns.return_value=False
        with self.assertRaisesRegex(ValueError,"归属"):
            with vision.local_focus(space,77):
                self.fail("foreign target admitted")
