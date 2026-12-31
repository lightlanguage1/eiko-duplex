"""Isolate one new Win32 GUI process on a private non-input desktop.

Use one dedicated thread for the lifetime of a Workspace. Startup scans O(processes) entries. Window discovery
costs O(windows) time and space. The desktop isolates UI, not user privileges.
"""

import ctypes as api
import os
import secrets
import threading
import time
from ctypes import wintypes as win
from pathlib import Path

USER = api.WinDLL("user32", use_last_error=True)
KERNEL = api.WinDLL("kernel32", use_last_error=True)
CALLBACK = api.WINFUNCTYPE(win.BOOL, win.HWND, win.LPARAM)
DESKTOP_READOBJECTS = 0x0001
DESKTOP_CREATEWINDOW = 0x0002
DESKTOP_ENUMERATE = 0x0040
DESKTOP_WRITEOBJECTS = 0x0080
DESKTOP_RIGHTS = DESKTOP_READOBJECTS | DESKTOP_CREATEWINDOW | DESKTOP_ENUMERATE | DESKTOP_WRITEOBJECTS
UOI_NAME = 2
STARTF_USESHOWWINDOW = 1
SW_SHOWNOACTIVATE = 4
WAIT_TIMEOUT = 258
WAIT_OBJECT_0 = 0
START_SECONDS = 40
POLL_SECONDS = 0.05
STOP_MILLISECONDS = 3000
MAX_SIDE = 8192
MAX_PIXELS = 16_777_216
GW_OWNER = 4
GA_ROOT = 2
GA_ROOTOWNER = 3
TH32CS_SNAPPROCESS = 2
ERROR_NO_MORE_FILES = 18
INVALID_HANDLE_VALUE = win.HANDLE(-1).value


class StartupInfo(api.Structure):
    """Unicode STARTUPINFO for CreateProcessW."""

    _fields_ = [
        ("cb", win.DWORD), ("lpReserved", win.LPWSTR), ("lpDesktop", win.LPWSTR),
        ("lpTitle", win.LPWSTR), ("dwX", win.DWORD), ("dwY", win.DWORD),
        ("dwXSize", win.DWORD), ("dwYSize", win.DWORD), ("dwXCountChars", win.DWORD),
        ("dwYCountChars", win.DWORD), ("dwFillAttribute", win.DWORD),
        ("dwFlags", win.DWORD), ("wShowWindow", win.WORD), ("cbReserved2", win.WORD),
        ("lpReserved2", win.LPBYTE), ("hStdInput", win.HANDLE),
        ("hStdOutput", win.HANDLE), ("hStdError", win.HANDLE),
    ]


class ProcessInfo(api.Structure):
    """Handles belong solely to the process created by this workspace."""

    _fields_ = [("process", win.HANDLE), ("thread", win.HANDLE),
                ("pid", win.DWORD), ("thread_id", win.DWORD)]


class ProcessEntry(api.Structure):
    """Unicode PROCESSENTRY32 for the pre-launch singleton check."""

    _fields_ = [("size", win.DWORD), ("usage", win.DWORD), ("pid", win.DWORD),
                ("heap", api.c_size_t), ("module", win.DWORD), ("threads", win.DWORD),
                ("parent", win.DWORD), ("priority", win.LONG), ("flags", win.DWORD),
                ("filename", win.WCHAR * win.MAX_PATH)]


def _declare(library: api.WinDLL, name: str, result: type, arguments: list[type]) -> None:
    """Set pointer-safe Win32 bindings before using any handles."""
    function = getattr(library, name)
    function.argtypes = arguments
    function.restype = result


_declare(USER, "CreateDesktopW", win.HDESK,
         [win.LPCWSTR, win.LPCWSTR, win.LPVOID, win.DWORD, win.DWORD, win.LPVOID])
_declare(USER, "GetThreadDesktop", win.HDESK, [win.DWORD])
_declare(USER, "SetThreadDesktop", win.BOOL, [win.HDESK])
_declare(USER, "CloseDesktop", win.BOOL, [win.HDESK])
_declare(USER, "GetUserObjectInformationW", win.BOOL,
         [win.HANDLE, api.c_int, win.LPVOID, win.DWORD, api.POINTER(win.DWORD)])
_declare(USER, "EnumDesktopWindows", win.BOOL, [win.HDESK, CALLBACK, win.LPARAM])
_declare(USER, "GetWindowThreadProcessId", win.DWORD, [win.HWND, api.POINTER(win.DWORD)])
_declare(USER, "GetWindowRect", win.BOOL, [win.HWND, api.POINTER(win.RECT)])
_declare(USER, "GetAncestor", win.HWND, [win.HWND, win.UINT])
_declare(USER, "GetWindow", win.HWND, [win.HWND, win.UINT])
for function_name in ("IsWindowVisible", "IsWindowEnabled", "IsIconic"):
    _declare(USER, function_name, win.BOOL, [win.HWND])
_declare(KERNEL, "CreateProcessW", win.BOOL,
         [win.LPCWSTR, win.LPWSTR, win.LPVOID, win.LPVOID, win.BOOL, win.DWORD,
          win.LPVOID, win.LPCWSTR, api.POINTER(StartupInfo), api.POINTER(ProcessInfo)])
_declare(KERNEL, "CreateToolhelp32Snapshot", win.HANDLE, [win.DWORD, win.DWORD])
for function_name in ("Process32FirstW", "Process32NextW"):
    _declare(KERNEL, function_name, win.BOOL, [win.HANDLE, api.POINTER(ProcessEntry)])
_declare(KERNEL, "CloseHandle", win.BOOL, [win.HANDLE])
_declare(KERNEL, "WaitForSingleObject", win.DWORD, [win.HANDLE, win.DWORD])
_declare(KERNEL, "TerminateProcess", win.BOOL, [win.HANDLE, win.UINT])


def _check(success: int) -> None:
    """Raise with the calling thread's saved native error."""
    if not success:
        raise api.WinError(api.get_last_error())


def _desktop_name(desktop: int) -> str:
    """Resolve a borrowed desktop handle without changing thread bindings."""
    buffer = api.create_unicode_buffer(256)
    required = win.DWORD()
    _check(USER.GetUserObjectInformationW(desktop, UOI_NAME, buffer, api.sizeof(buffer),
                                         api.byref(required)))
    return buffer.value


def _create_desktop(name: str) -> int:
    """Bind only the calling worker to a new desktop without switch rights."""
    desktop = USER.CreateDesktopW(name, None, None, 0, DESKTOP_RIGHTS, None)
    _check(desktop)
    if not USER.SetThreadDesktop(desktop):
        error = api.WinError(api.get_last_error())
        USER.CloseDesktop(desktop)
        raise error
    return desktop


def _resolve_application(path: str) -> Path:
    """Require a local executable path with no command interpreter or arguments."""
    location = Path(path)
    if not location.is_absolute() or location.drive.startswith("\\\\"):
        raise ValueError("Expected an absolute local application path")
    executable = location.resolve(strict=True)
    if executable.suffix.lower() != ".exe" or not executable.is_file():
        raise ValueError("Expected a Win32 application executable")
    return executable


def _reject_existing_instance(executable: Path) -> None:
    """Avoid launching into a singleton already running on another desktop."""
    snapshot = KERNEL.CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0)
    if snapshot == INVALID_HANDLE_VALUE:
        raise api.WinError(api.get_last_error())
    try:
        record = ProcessEntry(size=api.sizeof(ProcessEntry))
        current = KERNEL.Process32FirstW(snapshot, api.byref(record))
        while current:
            if record.filename.casefold() == executable.name.casefold():
                raise RuntimeError(f"{executable.name} is running, refusing possible instance handoff")
            current = KERNEL.Process32NextW(snapshot, api.byref(record))
        if api.get_last_error() != ERROR_NO_MORE_FILES:
            raise api.WinError(api.get_last_error())
    finally:
        KERNEL.CloseHandle(snapshot)


def _window_pid(hwnd: int) -> int:
    """Read current window ownership, returning zero for a stale handle."""
    owner = win.DWORD()
    if not USER.GetWindowThreadProcessId(hwnd, api.byref(owner)):
        return 0
    return owner.value


def _launch(executable: Path, desktop_name: str) -> ProcessInfo:
    """Create the process on the selected desktop without inherited handles."""
    config = StartupInfo(cb=api.sizeof(StartupInfo), lpDesktop=desktop_name,
                         dwFlags=STARTF_USESHOWWINDOW, wShowWindow=SW_SHOWNOACTIVATE)
    process = ProcessInfo()
    command = api.create_unicode_buffer(f'"{executable}"')
    _check(KERNEL.CreateProcessW(str(executable), command, None, None, False, 0, None,
                                 str(executable.parent), api.byref(config), api.byref(process)))
    KERNEL.CloseHandle(process.thread)
    return process


def _running(process: ProcessInfo, timeout: int = 0) -> bool:
    """Check the original process object, protecting against recycled PIDs."""
    result = KERNEL.WaitForSingleObject(process.process, timeout)
    if result not in (WAIT_TIMEOUT, WAIT_OBJECT_0):
        raise api.WinError(api.get_last_error())
    return result == WAIT_TIMEOUT


def _enumerate_windows(desktop: int) -> list[int]:
    """Collect private desktop top-level windows in Z order."""
    windows: list[int] = []

    @CALLBACK
    def collect_window(handle: int, unused: int) -> bool:
        """Keep ctypes callbacks free of fallible Win32 queries."""
        windows.append(handle)
        return True

    api.set_last_error(0)
    if not USER.EnumDesktopWindows(desktop, collect_window, 0) and api.get_last_error():
        raise api.WinError(api.get_last_error())
    return windows


def _read_rect(handle: int) -> tuple[int, int, int, int]:
    """Reject minimized, empty and excessive capture buffers."""
    bounds = win.RECT()
    _check(USER.GetWindowRect(handle, api.byref(bounds)))
    width = bounds.right - bounds.left
    height = bounds.bottom - bounds.top
    if USER.IsIconic(handle) or min(width, height) <= 0:
        raise ValueError("Window has no visible area")
    if max(width, height) > MAX_SIDE or width * height > MAX_PIXELS:
        raise ValueError("Window exceeds capture limits")
    return bounds.left, bounds.top, bounds.right, bounds.bottom


class Workspace:
    """Own a private desktop and a single application launched on it."""

    def __init__(self) -> None:
        """Attach the dedicated worker before it creates windows or hooks."""
        self._thread = threading.get_native_id()
        self._original = USER.GetThreadDesktop(self._thread)
        _check(self._original)
        self._name = "Omni_" + secrets.token_hex(16)
        self._desktop = _create_desktop(self._name)
        self._process: ProcessInfo | None = None
        self._main = 0

    @property
    def pid(self) -> int:
        """Return the launched process ID or zero when unoccupied."""
        return self._process.pid if self._process else 0

    def _check_thread(self) -> None:
        """Refuse access from another thread or a different desktop."""
        if threading.get_native_id() != self._thread or not self._desktop:
            raise RuntimeError("Workspace requires its original live worker thread")
        if _desktop_name(USER.GetThreadDesktop(self._thread)) != self._name:
            raise RuntimeError("Worker desktop binding changed")

    def owns(self, hwnd: int) -> bool:
        """Check live PID and owning thread desktop for windows and controls."""
        self._check_thread()
        if not hwnd or not self._process or not _running(self._process):
            return False
        if _window_pid(hwnd) != self.pid:
            return False
        # GetThreadDesktop on foreign threads can deny access even for a
        # child we created. Prove membership from our own desktop handle.
        root = USER.GetAncestor(hwnd, GA_ROOT)
        if not root or root not in _enumerate_windows(self._desktop):
            return False
        return _window_pid(root) == self.pid and _running(self._process)

    def rect(self, hwnd: int) -> tuple[int, int, int, int]:
        """Read a verified screen rectangle (left, top, right, bottom)."""
        if not self.owns(hwnd):
            raise ValueError("Window does not belong to the workspace")
        bounds = _read_rect(hwnd)
        if not self.owns(hwnd):
            raise ValueError("Window closed during geometry lookup")
        return bounds

    def _find_window(self) -> int:
        """Prefer a visible enabled owned dialog over the main window."""
        if not self._process or not _running(self._process):
            return 0
        windows = [handle for handle in _enumerate_windows(self._desktop)
                   if _window_pid(handle) == self.pid and USER.IsWindowVisible(handle)
                   and not USER.IsIconic(handle)]
        if self._main not in windows:
            self._main = next((handle for handle in windows if not USER.GetWindow(handle, GW_OWNER)), 0)
        for handle in windows:
            if USER.IsWindowEnabled(handle) and self._main == USER.GetAncestor(handle, GA_ROOTOWNER):
                return handle
        return self._main

    def window(self) -> int:
        """Return the active application surface or fail without any fallback."""
        self._check_thread()
        handle = self._find_window()
        if not handle:
            raise RuntimeError("No visible window belonging to this workspace")
        self.rect(handle)
        return handle

    def open(self, path: str, stop: threading.Event | None = None) -> int:
        """Start one application. Never adopt another process's window."""
        self._check_thread()
        if self._process:
            raise RuntimeError("Workspace already has an application")
        executable = _resolve_application(path)
        _reject_existing_instance(executable)
        self._process = _launch(executable, self._name)
        try:
            return self._await_window(stop)
        except (OSError, RuntimeError, ValueError):
            self._stop_process()
            raise

    def _await_window(self, stop: threading.Event | None = None) -> int:
        """Wait for a stable, drawable main window on the new desktop."""
        deadline = time.monotonic() + START_SECONDS
        previous = 0
        while time.monotonic() < deadline:
            if stop is not None and stop.is_set():
                raise InterruptedError("启动已取消")
            if not self._process or not _running(self._process):
                raise RuntimeError("Application exited or handed off to another process")
            handle = self._find_window()
            if handle and handle == previous:
                self.rect(handle)
                return handle
            previous = handle
            time.sleep(POLL_SECONDS)
        raise TimeoutError("No private window appeared before the startup deadline")

    def _stop_process(self) -> None:
        """Release only the exact process created via CreateProcessW."""
        process = self._process
        if not process:
            return
        if _running(process) and not KERNEL.TerminateProcess(process.process, 0):
            failure = api.WinError(api.get_last_error())
            if _running(process):
                raise failure
        if _running(process, STOP_MILLISECONDS):
            raise TimeoutError("Workspace application did not exit")
        _check(KERNEL.CloseHandle(process.process))
        self._process = None
        self._main = 0

    def close(self) -> None:
        """Stop the private process, restore this worker and release the desktop."""
        if not self._desktop:
            return
        self._check_thread()
        self._stop_process()
        _check(USER.SetThreadDesktop(self._original))
        _check(USER.CloseDesktop(self._desktop))
        self._desktop = 0
