"""Local Windows clock, window controls and settings pages. O(windows) discovery, O(1) state."""
from __future__ import annotations

import os
import threading
import time
from ctypes import wintypes as win
from datetime import datetime

from backend import attached_window as windows
from backend.operations import schema
from backend.virtual_desktop import USER, _declare, _window_pid

WEEKDAYS = "一二三四五六日"
SETTINGS_NAMES = {"设置", "windows设置", "系统设置", "settings"}
EXPLORER_NAMES = {"资源管理器", "文件资源管理器", "此电脑", "我的电脑", "explorer", "fileexplorer", "thispc"}
WINDOW_COMMANDS = {"minimize": 6, "maximize": 3, "restore": 9}
WINDOW_STATUS = {"minimize": "已最小化", "maximize": "已最大化", "restore": "已还原"}
PAGES = {
    "主页": "", "显示": "display", "声音": "sound", "蓝牙": "bluetooth",
    "网络": "network", "无线网络": "network-wifi", "日期和时间": "dateandtime",
    "摄像头": "privacy-webcam", "麦克风": "privacy-microphone", "存储": "storagesense",
    "应用": "appsfeatures", "电源": "powersleep", "系统信息": "about",
}
TEXT = {"type":"string"}
LABELS = {"get_local_time":"系统时间", "open_start_menu":"开始菜单",
          "window_state":"窗口管理", "open_settings":"打开系统设置"}
TOOLS = [
    schema("get_local_time","查询此刻 Windows 本地日期、星期、时区和时间。问几点、今天几号必须调用。",{}),
    schema("open_start_menu","打开 Windows 开始菜单，已打开时不要关掉。",{}),
    schema("window_state","最小化、最大化、还原已有应用。传入应用名或窗口编号。",
           {"app":TEXT, "action":{"type":"string","enum":list(WINDOW_COMMANDS)}}),
    schema("open_settings","显示指定 Windows 设置页，不修改设置。",
           {"page":{"type":"string","enum":list(PAGES)}}),
]
_declare(USER, "IsZoomed", win.BOOL, [win.HWND])


def describe_time(moment: datetime) -> str:
    """Use one aware sample so weekday, date and local time always agree."""
    if moment.utcoffset() is None:
        raise ValueError("需要带时区的时间")
    offset = moment.strftime("%z")
    return (f"{moment:%Y年%m月%d日} 星期{WEEKDAYS[moment.weekday()]} "
            f"{moment:%H:%M:%S}（本机24小时制，UTC{offset[:3]}:{offset[3:]}）")


def local_time() -> str:
    """Read the live OS clock per request, including timezone and date rollover."""
    return describe_time(datetime.now().astimezone())


def reached_state(root: int, action: str) -> bool:
    """Read native state, avoiding optimistic success on async delivery."""
    minimized = bool(USER.IsIconic(root))
    if action == "minimize":
        return minimized
    return not minimized and bool(USER.IsZoomed(root)) == (action == "maximize")


def change_window(app: str, action: str, stop: threading.Event) -> str:
    """Only resize the requested existing window and check its process on each poll."""
    if action not in WINDOW_COMMANDS:
        raise ValueError("窗口操作不受支持")
    target = windows.resolve_window(app, include_minimized=True)
    root = target["hwnd"]
    if stop.is_set() or _window_pid(root) != target["pid"]:
        raise InterruptedError("已取消或窗口发生变化")
    if not reached_state(root, action):
        USER.ShowWindowAsync(root, WINDOW_COMMANDS[action])
    deadline = time.monotonic() + windows.FOCUS_TIMEOUT
    while time.monotonic() < deadline:
        if stop.is_set() or _window_pid(root) != target["pid"]:
            raise InterruptedError("已取消或目标窗口已关闭")
        if reached_state(root, action):
            return target["name"] + " " + WINDOW_STATUS[action]
        stop.wait(windows.POLL_INTERVAL)
    raise ValueError("未观察到目标窗口达到请求状态")


def open_settings(page: str, stop: threading.Event) -> str:
    """Request a predefined OS page. Do not execute model-provided URIs."""
    if page not in PAGES:
        raise ValueError("未知设置页面")
    if stop.is_set():
        raise InterruptedError("已取消")
    os.startfile("ms-settings:" + PAGES[page])
    return f"已请求 Windows 打开设置的{page}页，未验证具体页面，未修改设置。"


def open_explorer(stop: threading.Event) -> str:
    """Show the fixed This PC shell location without treating user input as a URI."""
    if stop.is_set():
        raise InterruptedError("已取消")
    os.startfile("shell:MyComputerFolder")
    return "已请求资源管理器显示此电脑，未核实前台状态。"
