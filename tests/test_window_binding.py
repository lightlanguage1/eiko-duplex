"""Non-interactive regression checks for existing-window targets. O(nodes + events)."""
import base64
import io
from PIL import Image
from backend.actions import check_target_pixels
from copy import deepcopy
from unittest import TestCase, main
from unittest.mock import patch
import threading
from backend import attached_window

from backend.navigation_policy import is_navigation
from backend.private_uia import named_control
from backend.uia_binding import bind_control, readback, relocate


def controls() -> list[dict]:
    """Construct structural fixtures without reading a user's desktop."""
    return [
        dict(parent=0, handle=77, identity=[1], role="Window", label="Window", enabled=True),
        dict(parent=1, handle=0, identity=[2], role="Pane", label="Menu", enabled=True),
        dict(parent=2, handle=0, identity=[3], role="Button", label="折叠置顶聊天，已展开",
             enabled=True, selected=False, bounds=[10,10,25,25]),
    ]


class TargetTests(TestCase):
    """A UI mutation may update layout, never silently substitute a different control."""

    def test_target_region(self) -> None:
        """Only tolerate unrelated changes, never missing frames or relocated content."""
        def encode_frame(canvas: Image.Image) -> str:
            """Encode a small in-memory pixel fixture."""
            output = io.BytesIO()
            canvas.save(output, "PNG")
            return base64.b64encode(output.getvalue()).decode("ascii")

        canvas = Image.new("RGB", (120,120))
        reference = encode_frame(canvas)
        center = dict(x=500,y=500)
        canvas.putpixel((1,1), (255,255,255))
        check_target_pixels(reference, encode_frame(canvas), center)
        canvas.putpixel((60,60), (255,255,255))
        for changed in ("", encode_frame(canvas), encode_frame(Image.new("RGB",(121,120)))):
            with self.assertRaises(ValueError):
                check_target_pixels(reference, changed, center)

    def test_moved_view(self) -> None:
        """Allow insertion, sibling reordering and changed geometry."""
        rows = controls()
        original = bind_control(rows, 3)
        rows.insert(2, dict(rows[2], identity=[44], label="其他"))
        rows[3]["bounds"] = [28,28,64,64]
        self.assertEqual(relocate(original, rows), 4)

    def test_same_caption_other_parent(self) -> None:
        """A changed parent invalidates even the same caption."""
        rows = controls()
        target = bind_control(rows, 3)
        rows[1]["identity"] = [100]
        with self.assertRaises(ValueError):
            relocate(target, rows)

    def test_duplicate(self) -> None:
        """Reject ambiguous replacements even if navigation is harmless."""
        rows = controls()
        target = bind_control(rows, 3)
        rows[2]["identity"] = [91]
        rows.append(dict(rows[2], identity=[92]))
        with self.assertRaises(ValueError):
            relocate(target, rows)

    def test_verify_change(self) -> None:
        """Require independent target evidence before reporting a change."""
        rows = controls()
        target = bind_control(rows, 3)
        later = deepcopy(rows)
        self.assertIn("未验证", readback(target, later))
        later[2]["label"] = "展开置顶聊天，已折叠"
        self.assertIn("目标状态变化", readback(target, later))
        with self.assertRaises(ValueError):
            relocate(target, later)

    def test_caption_selection(self) -> None:
        """Only use the visible control's caption, never a guessed index."""
        rows = controls()
        self.assertEqual(named_control(rows, "折叠置顶聊天"), 3)
        with self.assertRaises(ValueError):
            named_control(rows, "1001")
        rows.append(dict(rows[2], identity=[55]))
        with self.assertRaises(ValueError):
            named_control(rows, "折叠置顶聊天，已展开")

    def test_no_repeat_after_removal(self) -> None:
        """A replacement row in the same position cannot re-use the former action."""
        rows = controls()
        binding = bind_control(rows, 3)
        rows[2].update(role="Group", label="会话", identity=[91])
        self.assertIn("未验证", readback(binding, rows))
        with self.assertRaises(ValueError):
            named_control(rows, "折叠置顶聊天")
        with self.assertRaises(ValueError):
            relocate(binding, rows)

    def test_permission(self) -> None:
        """Keep destructive or ambiguous actions out of view-only permissions."""
        self.assertTrue(is_navigation("Button", "折叠置顶聊天，已展开"))
        for caption in ("删除", "发送", "展开并发送", "转账", "确认", ""):
            self.assertFalse(is_navigation("Button", caption))


class ForegroundTests(TestCase):
    """Isolate foreground policies without touching the system desktop."""

    def test_cancel_before_restore(self) -> None:
        """Cancellation must win before any activation."""
        signal = threading.Event()
        signal.set()
        record = dict(hwnd=10, pid=50, path="app.exe")
        with patch.object(attached_window,"window_record",return_value=record):
            with self.assertRaises(InterruptedError):
                attached_window.bring_forward(record,signal)

    def test_visual_only(self) -> None:
        """Raising the window must not be reported as keyboard focus."""
        with patch.object(attached_window,"_window_pid",return_value=50), \
             patch.object(attached_window,"USER") as windows, \
             patch.object(attached_window,"in_front",return_value=True):
            windows.GetForegroundWindow.return_value=20
            result=attached_window.foreground_receipt(dict(hwnd=10,pid=50))
            self.assertIn("键盘焦点未切换",result)

    def test_restores_window_band(self) -> None:
        """The stacking fallback returns normal windows to their own band."""
        with patch.object(attached_window,"_window_pid",return_value=50), \
             patch.object(attached_window,"USER") as windows, \
             patch.object(attached_window,"_pinned",side_effect=[False,True,False]):
            attached_window._raise_ordinary(dict(hwnd=10,pid=50))
            self.assertEqual([call.args[1] for call in windows.SetWindowPos.call_args_list],[-1,-2])


if __name__ == "__main__":
    main()
