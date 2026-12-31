"""Windows shell commands for user-facing launches. O(catalog + visible windows) per lookup."""
from __future__ import annotations

import ctypes as api
import os
import subprocess
import time
import uuid
from ctypes import wintypes as win
from pathlib import Path
from threading import Event

from backend import attached_window as windows
from backend import catalog
from backend.native_apps import check_cancel, message
from backend.virtual_desktop import USER, _declare, _window_pid

WM_SYSCOMMAND = 0x0112
SC_TASKLIST = 0xF130
MENU_TIMEOUT = 2.5
WINDOW_TIMEOUT = 14.0
POLL = 0.12
MAX_RESULTS = 18
START_NAMES = {"开始", "开始菜单", "win菜单", "windows菜单", "win开始菜单", "windows开始菜单",
               "startmenu", "windowsstartmenu", "start", "开始屏幕"}
SHELL = Path(os.environ["SystemRoot"]) / "explorer.exe"
OLE = api.WinDLL("ole32")
COINIT_MULTITHREADED = 0
CLASS_IN_PROCESS = 1
CHANGED_MODE = -2147417850
RELEASE_INDEX = 2
VISIBILITY_INDEX = 4
GUID = api.c_ubyte * 16
VISIBILITY_CLASS = GUID.from_buffer_copy(uuid.UUID("7e5fe3d9-985f-4908-91f9-ee19f9fd1514").bytes_le)
VISIBILITY_INTERFACE = GUID.from_buffer_copy(uuid.UUID("2246ea2d-caea-4444-a3c4-6de827e44313").bytes_le)
_declare(USER, "FindWindowW", win.HWND, [win.LPCWSTR, win.LPCWSTR])
_declare(OLE, "CoInitializeEx", win.LONG, [win.LPVOID, win.DWORD])
_declare(OLE, "CoUninitialize", None, [])
_declare(OLE, "CoCreateInstance", win.LONG, [api.POINTER(GUID), win.LPVOID, win.DWORD,
                                           api.POINTER(GUID), api.POINTER(win.LPVOID)])


def _launcher_visible() -> bool:
    """Read IAppVisibility.IsLauncherVisible on the calling worker without changing focus."""
    instance = win.LPVOID()
    result = OLE.CoCreateInstance(api.byref(VISIBILITY_CLASS), None, CLASS_IN_PROCESS,
                                  api.byref(VISIBILITY_INTERFACE), api.byref(instance))
    if result < 0 or not instance:
        raise OSError(f"IAppVisibility unavailable ({result:#x})")
    methods = api.cast(instance, api.POINTER(api.POINTER(win.LPVOID))).contents
    release = api.WINFUNCTYPE(win.ULONG, win.LPVOID)(methods[RELEASE_INDEX])
    try:
        query = api.WINFUNCTYPE(win.LONG, win.LPVOID, api.POINTER(win.BOOL))(methods[VISIBILITY_INDEX])
        visible = win.BOOL()
        result = query(instance, api.byref(visible))
        if result < 0:
            raise OSError(f"IsLauncherVisible failed ({result:#x})")
        return bool(visible.value)
    finally:
        release(instance)


def menu_visible() -> bool:
    """Read the Windows launcher state. Do not misreport an invisible host process as success."""
    result = OLE.CoInitializeEx(None, COINIT_MULTITHREADED)
    if result < 0 and result != CHANGED_MODE:
        raise OSError(f"COM initialization failed ({result:#x})")
    try:
        return _launcher_visible()
    finally:
        if result >= 0:
            OLE.CoUninitialize()


def is_start_menu(query: str) -> bool:
    """Accept a shell target, never interpret a path, script or command string."""
    return catalog.normalize_name(query) in START_NAMES


def _tray_handle() -> int:
    """Only deliver the documented Start request to the Windows shell's taskbar."""
    handle = USER.FindWindowW("Shell_TrayWnd", None)
    if not handle or windows.executable_for(_window_pid(handle)) != SHELL:
        raise RuntimeError("没有找到 Windows 任务栏")
    return handle


def open_start_menu(stop: Event) -> str:
    """Request SC_TASKLIST once and wait for the OS to confirm the visible Start menu."""
    check_cancel(stop)
    if menu_visible():
        return "Windows 开始菜单已显示，没有重复触发。"
    tray = _tray_handle()
    check_cancel(stop)
    message(tray, WM_SYSCOMMAND, SC_TASKLIST)
    deadline = time.monotonic() + MENU_TIMEOUT
    while time.monotonic() < deadline:
        check_cancel(stop)
        if menu_visible():
            return "已打开 Windows 开始菜单，系统已确认显示。"
        stop.wait(POLL)
    raise RuntimeError("已请求打开开始菜单，但 Windows 未确认显示，没有重复操作。")


def find_installed(query: str, records: list[dict]) -> str:
    """List already validated GUI application names found via shortcuts and registry."""
    matches = catalog.find(records, query) if query.strip() else records
    names = [entry["name"] for entry in matches[:MAX_RESULTS]]
    return "可启动应用：" + ("、".join(names) or "没有匹配项")


def resolve_installed(query: str, records: list[dict]) -> Path:
    """Require one exact, still-valid GUI executable and no untrusted arguments."""
    phrase = catalog.normalize_name(query)
    entries = []
    for record in catalog.find(records, query):
        stem = Path(record["path"]).stem.casefold()
        names = (record["name"], stem, *catalog.TRANSLATIONS.get(stem, ()))
        if phrase in {catalog.normalize_name(name) for name in names}:
            entries.append(record)
    if len(entries) != 1:
        raise ValueError("未找到唯一的完整应用名称。" + find_installed(query, records))
    executable = catalog.validate_target(entries[0])
    if not executable:
        raise ValueError("应用注册信息已经变化，未启动")
    return executable


def _window_for(executable: Path, process_id: int = 0) -> dict | None:
    """Identify an actual top-level window by image path, preferring the launched PID."""
    matches = [record for record in windows.windows(include_minimized=True)
               if Path(record["path"]) == executable]
    owned = [record for record in matches if record["pid"] == process_id]
    matches = owned or matches
    if len(matches) > 1:
        raise ValueError("应用有多个窗口，请选择编号。" + windows.summarize(matches))
    return matches[0] if matches else None


def _launch(executable: Path, stop: Event) -> dict:
    """Start a validated local binary on the normal desktop and wait for its window."""
    check_cancel(stop)
    process = subprocess.Popen([str(executable)], executable=str(executable),
                               cwd=executable.parent, close_fds=True, shell=False)
    deadline = time.monotonic() + WINDOW_TIMEOUT
    while time.monotonic() < deadline:
        check_cancel(stop)
        record = _window_for(executable, process.pid)
        if record:
            return record
        if process.poll() not in (None, 0):
            raise RuntimeError(f"应用启动失败，退出码 {process.returncode}")
        stop.wait(POLL)
    raise RuntimeError("已请求启动应用，但尚未找到对应窗口。请刷新窗口列表，不要重复启动。")


def resolve_or_launch(query: str, records: list[dict], stop: Event) -> dict:
    """Prefer existing windows. Only an explicit open request may call this operation."""
    check_cancel(stop)
    if not query.strip():
        raise ValueError("请指定应用名称")
    try:
        return windows.resolve_window(query, include_minimized=True)
    except ValueError:
        if windows.search_windows(query, include_minimized=True):
            raise
    if windows.HANDLE_QUERY.fullmatch(catalog.normalize_name(query)):
        raise ValueError("指定窗口已关闭，不会重新启动应用")
    executable = resolve_installed(query, records)
    return _window_for(executable) or _launch(executable, stop)
