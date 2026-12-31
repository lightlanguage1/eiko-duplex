"""Offline regression tests. All writes stay in one temporary fixture in this project."""
import tempfile
from pathlib import Path
from threading import Event
from unittest import TestCase, main
from unittest.mock import patch

from backend import file_tools


class FileToolsTests(TestCase):
    """Use plain local files only. Never open real Explorer or send desktop input."""

    def setUp(self) -> None:
        """Create an isolated empty fixture in the canonical project directory."""
        folder = tempfile.TemporaryDirectory(dir=Path(__file__).resolve().parent)
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.example = self.root / "example.txt"
        self.example.write_text("样本", encoding="utf8")

    def invoke(self, action: str, **arguments: str) -> str:
        """Pass a prepared local change through the real execution function."""
        reason = file_tools.approve_reason(action, arguments)
        if action in file_tools.TRANSFER | {"read_local_text", "create_folder"}:
            self.assertTrue(reason)
        return file_tools.perform(action, arguments, Event())

    def test_boundaries(self) -> None:
        """Reject relative paths, traversal, command inputs, devices and network paths."""
        for name in ("abc", "..", "Desktop\\..\\a", "C:abc.txt", "X:\\NUL.txt",
                     "C:\\example.txt:stream", "\\\\server\\dir", "\\\\?\\C:\\dir",
                     "Desktop\\C:\\Windows", "C:\\.ssh\\key.txt", "C:\\test\\passwd.txt"):
            with self.subTest(name=name), self.assertRaises(ValueError):
                file_tools.parse_path(name)

    def test_missing_scope(self) -> None:
        """Never guess a default folder for a blank search."""
        with self.assertRaises(ValueError):
            self.invoke("find_local_files", path="", query="foo")

    def test_protected(self) -> None:
        """Do not list or read obvious credential, shortcut or executable names."""
        for filename in ("secret.txt", "unsafe.exe", "fake.lnk", "tool.ps1", "a.cmd", "password.txt"):
            path = self.root / filename
            path.touch()
            with self.assertRaises(ValueError):
                self.invoke("show_in_explorer", path=str(path))
        result = self.invoke("list_local_files", path=str(self.root))
        self.assertIn(self.example.name, result)
        self.assertNotIn("unsafe", result)
        self.assertNotIn("secret", result)

    def test_search(self) -> None:
        """Find matching children only in the explicitly named directory."""
        self.invoke("create_folder", path=str(self.root), name="notes")
        source = self.root / "notes" / "nested.md"
        source.write_text("hello", encoding="utf-8")
        result = self.invoke("find_local_files", path=str(self.root), query="NESTED")
        self.assertIn("nested.md", result)
        self.assertNotIn("example", result)

    def test_preview(self) -> None:
        """Read a local document preview after validating the request."""
        self.assertIn("样本", self.invoke("read_local_text", path=str(self.example)))
        self.example.write_text("password=example", encoding="utf-8")
        with self.assertRaises(ValueError):
            self.invoke("read_local_text", path=str(self.example))

    def test_change(self) -> None:
        """No overwrite and no extension changes."""
        copy = self.root / "copy.txt"
        self.invoke("copy_local_file", path=str(self.example), destination=str(copy))
        self.assertEqual(copy.read_bytes(), self.example.read_bytes())
        with self.assertRaises(ValueError):
            self.invoke("copy_local_file", path=str(self.example), destination=str(copy))
        with self.assertRaises(ValueError):
            self.invoke("rename_local_file", path=str(copy), name="changed.exe")
        with self.assertRaises(ValueError):
            self.invoke("rename_local_file", path=str(copy), name=self.example.name)
        self.invoke("rename_local_file", path=str(copy), name="changed.txt")
        self.assertFalse(copy.exists())
        self.assertTrue((self.root / "changed.txt").is_file())

    def test_stale_request(self) -> None:
        """Recheck a user-approved file after unrelated time has passed."""
        arguments = {"path": str(self.example), "name": "rename.txt"}
        file_tools.approve_reason("rename_local_file", arguments)
        self.example.write_text("longer example text", encoding="utf8")
        with self.assertRaises(ValueError):
            file_tools.perform("rename_local_file", arguments, Event())
        self.assertFalse((self.root / "rename.txt").exists())

    def test_cancel_copy(self) -> None:
        """A cancellation leaves neither a partial target nor a temporary file."""
        stop = Event()
        copy = self.root / "copy.txt"
        request = file_tools.prepare_request("copy_local_file", dict(path=str(self.example), destination=str(copy)))
        stop.set()
        with self.assertRaises(InterruptedError):
            file_tools.copy_document(request, copy, stop)
        self.assertEqual(list(self.root.iterdir()), [self.example])

    def test_show_only(self) -> None:
        """Confirm the selected file without invoking any desktop API."""
        with patch.object(file_tools, "show_path", return_value="ok") as show:
            self.assertEqual(self.invoke("show_in_explorer", path=str(self.example)), "ok")
            show.assert_called_once_with(self.example)


if __name__ == "__main__":
    main()
