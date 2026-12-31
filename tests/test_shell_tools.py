"""Offline regressions for Windows shell broker. O(candidates) work, no input injection."""
from pathlib import Path
from threading import Event
from unittest import TestCase, main
from unittest.mock import patch

from backend import shell_tools as shell

EDITOR = Path(r"C:\Example\Code.exe")
RECORDS = [{"name": "Visual Studio Code", "path": str(EDITOR)}]


class ShellTests(TestCase):
    """Exercise exact resolution, cancellation and Start state reporting without opening windows."""

    def test_start_names(self) -> None:
        """Only a menu name refers to the Windows shell, never a command."""
        for name in ("开始菜单", "Win 菜单", "Windows 开始菜单", "Start Menu"):
            self.assertTrue(shell.is_start_menu(name))
        for name in ("启动游戏", "start cmd", "Start Menu; run"):
            self.assertFalse(shell.is_start_menu(name))

    def test_start_visible(self) -> None:
        """An already visible menu cannot be toggled closed accidentally."""
        with patch.object(shell, "menu_visible", return_value=True), patch.object(shell, "message") as send:
            self.assertIn("已显示", shell.open_start_menu(Event()))
            send.assert_not_called()

    def test_start_waits_for_observation(self) -> None:
        """Verify one SC_TASKLIST delivery followed by positive OS visibility."""
        with patch.object(shell, "menu_visible", side_effect=[False, False, True]), \
             patch.object(shell, "_tray_handle", return_value=44), patch.object(shell, "message") as send:
            self.assertIn("已确认", shell.open_start_menu(Event()))
            send.assert_called_once_with(44, shell.WM_SYSCOMMAND, shell.SC_TASKLIST)

    def test_no_false_success(self) -> None:
        """A successful message call alone is not proof of visibility."""
        with patch.object(shell, "menu_visible", return_value=False), patch.object(shell, "MENU_TIMEOUT", 0), \
             patch.object(shell, "_tray_handle", return_value=44), patch.object(shell, "message") as send:
            with self.assertRaisesRegex(RuntimeError, "未确认"):
                shell.open_start_menu(Event())
            send.assert_called_once()

    def test_cancel(self) -> None:
        """Cancellation wins before shell or launch attempts."""
        stop = Event()
        stop.set()
        with patch.object(shell, "message") as send, patch.object(shell.subprocess, "Popen") as launch:
            with self.assertRaises(InterruptedError):
                shell.open_start_menu(stop)
            with self.assertRaises(InterruptedError):
                shell.resolve_or_launch("VS Code", RECORDS, stop)
            launch.assert_not_called()
            send.assert_not_called()

    def test_no_argument_injection(self) -> None:
        """Queries cannot smuggle paths, command line fragments or partial names."""
        for query in ("Visual", "code --help", "code.exe /?", "code; calc", str(EDITOR), ""):
            with self.assertRaises(ValueError):
                shell.resolve_installed(query, RECORDS)

    def test_unique_executable(self) -> None:
        """An exact alias must resolve to a single known executable."""
        with patch.object(shell.catalog, "validate_target", return_value=EDITOR):
            self.assertEqual(shell.resolve_installed("VS Code", RECORDS), EDITOR)
            with self.assertRaises(ValueError):
                shell.resolve_installed("code", RECORDS * 2)

    def test_existing_app(self) -> None:
        """Never start another instance after finding an existing target."""
        record = dict(hwnd=8, pid=19, path=str(EDITOR))
        with patch.object(shell.windows, "resolve_window", return_value=record), \
             patch.object(shell.subprocess, "Popen") as launch:
            self.assertEqual(shell.resolve_or_launch("VS Code", RECORDS, Event()), record)
            launch.assert_not_called()

    def test_launch_then_observe(self) -> None:
        """The new window must be observed before success is returned."""
        record = dict(hwnd=8, pid=19, path=str(EDITOR))
        with patch.object(shell.windows, "resolve_window", side_effect=ValueError), \
             patch.object(shell.windows, "search_windows", return_value=[]), \
             patch.object(shell.catalog, "validate_target", return_value=EDITOR), \
             patch.object(shell.windows, "windows", side_effect=[[], [record]]), \
             patch.object(shell.subprocess, "Popen") as launch:
            launch.return_value.pid = 19
            self.assertEqual(shell.resolve_or_launch("VS Code", RECORDS, Event()), record)
            launch.assert_called_once_with([str(EDITOR)], executable=str(EDITOR),
                                           cwd=EDITOR.parent, close_fds=True, shell=False)


if __name__ == "__main__":
    main()
