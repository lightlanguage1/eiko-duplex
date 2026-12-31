"""Bind a live HWND without activating or launching. O(windows + controls) lookup."""
import ctypes as api
import os
import subprocess
import re
import threading
import time
from ctypes import wintypes as win
from pathlib import Path

from backend import catalog
from backend.virtual_desktop import (GA_ROOT, GW_OWNER, KERNEL, USER, _declare, _desktop_name,
                             _enumerate_windows, _read_rect, _resolve_application, _window_pid)

QUERY_LIMITED = 0x1000
SYNCHRONIZE = 0x100000
WAIT_TIMEOUT = 258
PATH_LIMIT = 32768
TITLE_LIMIT = 1024
MAX_SUMMARY = 1500
MAX_TITLE = 72
DWMWA_CLOAKED = 14
DWM = api.WinDLL("dwmapi")
_registered: dict[Path, str] = {}
BROWSERS = {"chrome", "msedge", "firefox", "opera", "brave", "vivaldi", "arc", "zen", "qqbrowser",
            "360se", "360chrome", "iexplore", "librewolf", "browser"}
SENSITIVE_PROCESS = re.compile(
    r"^(?:eiko(?:\.native)?|credentialui.*|consent|logonui|lockapp|securityhealth.*|sechealth.*|"
    r"systemsettings|windowssecurity|keepass.*|1password.*|bitwarden.*|lastpass.*|dashlane.*|"
    r"authenticator.*|winlogon|taskmgr|regedit|mmc|lsass|mstsc|conhost|windowsterminal|"
    r"powershell.*|pwsh|cmd|shellexperiencehost|startmenuexperiencehost|applicationframehost)$", re.I)
SENSITIVE_TITLE = re.compile(
    r"密码|口令|验证码|身份验证|安全中心|凭据|密钥|私钥|系统安全|用户账户控制|用户帐户控制|登录|登陆|支付|"
    r"password|passphrase|credential|private key|user account control|windows security|"
    r"sign[- ]?in|log[- ]?in|authentication|verification code|one[- ]time code|secret key", re.I)
HANDLE_QUERY = re.compile(r"(?:#|hwnd[:=：]?|窗口[:#：]?)?(0x[\da-f]+|\d+)", re.I)
CURRENT = {"当前窗口", "当前页面", "当前应用", "前台窗口", "前台", "current", "foreground"}
_declare(KERNEL, "OpenProcess", win.HANDLE, [win.DWORD, win.BOOL, win.DWORD])
_declare(KERNEL, "QueryFullProcessImageNameW", win.BOOL,
         [win.HANDLE, win.DWORD, win.LPWSTR, api.POINTER(win.DWORD)])
_declare(USER, "GetWindowTextW", api.c_int, [win.HWND, win.LPWSTR, api.c_int])
_declare(USER, "GetForegroundWindow", win.HWND, [])
_declare(USER, "GetWindowDisplayAffinity", win.BOOL, [win.HWND, api.POINTER(win.DWORD)])
_declare(DWM, "DwmGetWindowAttribute", win.LONG, [win.HWND, win.DWORD, win.LPVOID, win.DWORD])


def set_catalog(records: list[dict]) -> None:
    """Only previously verified application paths qualify for operations."""
    global _registered
    _registered = {Path(row["path"]): row["name"] for row in records if catalog.validate_target(row)}


def process_path(handle: int) -> Path | None:
    """Query a local executable path without opening application files."""
    buffer = api.create_unicode_buffer(PATH_LIMIT)
    size = win.DWORD(PATH_LIMIT)
    if handle and KERNEL.QueryFullProcessImageNameW(handle, 0, buffer, api.byref(size)):
        return Path(buffer.value)
    return None


def executable_for(owner: int) -> Path | None:
    """Release transient process metadata handles even for inaccessible windows."""
    handle = KERNEL.OpenProcess(QUERY_LIMITED, False, owner)
    if not handle:
        return None
    try:
        return process_path(handle)
    finally:
        KERNEL.CloseHandle(handle)


def match_process(owner: int, executable: Path) -> int:
    """Return a non-inheritable query handle for the exact executable."""
    handle = KERNEL.OpenProcess(QUERY_LIMITED | SYNCHRONIZE, False, owner)
    if handle and process_path(handle) == executable:
        return handle
    if handle:
        KERNEL.CloseHandle(handle)
    return 0


def protected(root: int) -> bool:
    """Exclude DWM cloaked and display-protected surfaces."""
    hidden = win.DWORD()
    affinity = win.DWORD()
    DWM.DwmGetWindowAttribute(root, DWMWA_CLOAKED, api.byref(hidden), api.sizeof(hidden))
    USER.GetWindowDisplayAffinity(root, api.byref(affinity))
    return bool(hidden.value or affinity.value)


def visible_title(root: int, include_minimized: bool = False) -> str:
    """Retain only visible, eligible windows; never activate overlays or dialogs."""
    if not root or not USER.IsWindowVisible(root) or (not include_minimized and USER.IsIconic(root)):
        return ""
    if USER.GetWindow(root, GW_OWNER) or not USER.IsWindowEnabled(root) or protected(root):
        return ""
    title = api.create_unicode_buffer(TITLE_LIMIT)
    size = USER.GetWindowTextW(root, title, TITLE_LIMIT)
    if not size or size >= TITLE_LIMIT-1 or SENSITIVE_TITLE.search(title.value):
        return ""
    return " ".join(title.value.split())


def window_record(root: int, include_minimized: bool = False) -> dict | None:
    """Return metadata only. Discovery never reads controls or captions of child widgets."""
    title = visible_title(root, include_minimized)
    if not title:
        return None
    owner = _window_pid(root)
    path = executable_for(owner)
    if not path or SENSITIVE_PROCESS.fullmatch(path.stem) or not catalog.LOCAL_EXE.fullmatch(str(path)):
        return None
    readonly = path not in _registered or path.stem.casefold() in BROWSERS
    return dict(path=str(path), hwnd=root, pid=owner, title=title,
                name=_registered.get(path, path.stem), read_only=readonly)


def foreground_handle() -> int:
    """Return zero for EIKO, excluded surfaces or a changed foreground window."""
    root = USER.GetForegroundWindow()
    return root if window_record(root) and USER.GetForegroundWindow() == root else 0


def windows(include_minimized: bool = False) -> list[dict]:
    """Enumerate metadata in Z order from the user's default desktop only."""
    desktop = USER.GetThreadDesktop(threading.get_native_id())
    if _desktop_name(desktop).casefold() != "default":
        return []
    return [record for root in _enumerate_windows(desktop) if (record := window_record(root, include_minimized))]


def search_windows(query: str, *, prefer_title: bool = True, include_minimized: bool = False) -> list[dict]:
    """Prefer explicit handles, exact application names and exact titles over partial matches."""
    phrase = catalog.normalize_name(query)
    if phrase in CURRENT:
        record = window_record(foreground_handle())
        return [record] if record else []
    match = HANDLE_QUERY.fullmatch(phrase)
    if match:
        raw = match[1]
        value = int(raw, 16 if raw.startswith("0x") else 10)
        return [row for row in windows(include_minimized) if row["hwnd"] == value]
    records = windows(include_minimized)
    if phrase in {"", "全部", "所有窗口", "全部窗口", "*"}:
        return records
    if phrase in {"浏览器", "网页", "browser"}:
        return [row for row in records if Path(row["path"]).stem.casefold() in BROWSERS]
    titles = [row for row in records if catalog.normalize_name(row["title"]) == phrase]
    if titles and prefer_title:
        return titles
    exact, partial = [], []
    for row in records:
        stem = Path(row["path"]).stem.casefold()
        keys = {catalog.normalize_name(value) for value in
                (row["title"], row["name"], stem, *catalog.TRANSLATIONS.get(stem, ()))}
        if phrase in keys:
            exact.append(row)
        elif any(phrase in key for key in keys):
            partial.append(row)
    return exact or partial


def summarize(records: list[dict]) -> str:
    """Render a bounded view with handles, never exposing executable paths."""
    lines = [f"#{record['hwnd']} {record['name']} {'只读' if record['read_only'] else '可操作'} "
             f"{record['title'][:MAX_TITLE]}" for record in records]
    return "；".join(lines)[:MAX_SUMMARY] or "没有匹配的可见窗口，未启动新应用"


def list_windows(query: str = "") -> str:
    """List open window metadata only."""
    return summarize(search_windows(query, prefer_title=False, include_minimized=True))


def resolve_window(query: str, *, include_minimized: bool = False) -> dict:
    """Never silently pick between windows of the same application."""
    if not query.strip():
        raise ValueError("请指定窗口标题或编号")
    records = search_windows(query, include_minimized=include_minimized)
    if len(records) == 1:
        return records[0]
    if not records:
        raise ValueError("没有匹配的可见窗口，未启动新应用。请先查看已有窗口。")
    raise ValueError("多个窗口，请用 #编号 指定：" + summarize(records))


class AttachedWindow:
    """Borrow one root and its descendants. Never activate, restore or close the application."""

    def __init__(self, record: dict, handle: int) -> None:
        """Pin the lifetime of the process identity to avoid recycled process IDs."""
        self._name = "Default"
        self._root = record["hwnd"]
        self.pid = record["pid"]
        self._handle = handle
        self.read_only = record["read_only"]

    def owns(self, hwnd: int) -> bool:
        """Check process lifetime and the original HWND on each access."""
        return bool(self._handle and hwnd and
                    KERNEL.WaitForSingleObject(self._handle, 0) == WAIT_TIMEOUT and
                    _window_pid(hwnd) == self.pid and _window_pid(self._root) == self.pid and
                    USER.GetAncestor(hwnd, GA_ROOT) == self._root)

    def is_live(self) -> bool:
        """Check whether the borrowed root is still the original process window."""
        return self.owns(self._root)

    def window(self) -> int:
        """Reject hidden or protected windows without switching desktop focus."""
        if not self.is_live():
            raise RuntimeError("原窗口已关闭，请重新选择应用")
        if not visible_title(self._root):
            raise RuntimeError("窗口被隐藏、最小化或受保护，已停止读取")
        return self._root

    def rect(self, hwnd: int) -> tuple[int, int, int, int]:
        """Read only the bound application's geometry."""
        if not self.owns(hwnd):
            raise ValueError("目标不属于当前窗口")
        return _read_rect(hwnd)

    def close(self) -> None:
        """Release only our query handle, including on cancelled operations."""
        if self._handle:
            KERNEL.CloseHandle(self._handle)
            self._handle = 0


def attach_window(record: dict) -> AttachedWindow:
    """Resolve the exact HWND again instead of trusting a supplied permission flag."""
    live = resolve_window(f"#{record['hwnd']}")
    if (live["pid"], Path(live["path"])) != (record["pid"], Path(record["path"])):
        raise ValueError("窗口归属已变化，未连接")
    handle = match_process(live["pid"], _resolve_application(live["path"]))
    if not handle:
        raise ValueError("无法核验窗口进程")
    return AttachedWindow(live, handle)


def attach_existing(path: str) -> AttachedWindow | None:
    """Compatibility lookup by exact executable, requiring a single visible match."""
    matches = [record for record in windows() if Path(record["path"]) == Path(path)]
    if len(matches) > 1:
        raise ValueError("多个窗口，请用 #编号 指定：" + summarize(matches))
    return attach_window(matches[0]) if matches else None


def ensure_visible_content(handle: int) -> None:
    """Check the live UIA subtree for password fields before capturing any screenshot."""
    record = window_record(handle)
    if not record:
        raise PermissionError("窗口不可用或受保护")
    helper = (Path(__file__).resolve().parents[1] / "private_uia.exe")
    environment = dict(os.environ, OMNI_OWNER=str(record["pid"]), OMNI_WINDOW=str(handle),
                       OMNI_DESKTOP="Default", OMNI_CHECK_ONLY="1")
    try:
        probe = subprocess.run([str(helper)], cwd=helper.parent, env=environment, capture_output=True,
                               timeout=3, creationflags=subprocess.CREATE_NO_WINDOW)
    except (subprocess.TimeoutExpired, OSError) as error:
        raise PermissionError("窗口安全检查不可用，已跳过画面") from error
    if probe.returncode or probe.stdout.strip() != b"[]":
        raise PermissionError("窗口包含受保护字段或无法核验，已跳过画面")
    if _window_pid(handle) != record["pid"] or visible_title(handle) != record["title"]:
        raise PermissionError("目标窗口已切换，已跳过画面")

def application_names() -> str:
    """Expose executable names, never window contents or titles, as grounding vocabulary."""
    names = {Path(row["path"]).stem for row in windows(True)}
    return "、".join(sorted(names, key=str.casefold))[:650] or "无可见窗口"

SW_RESTORE = 9
FOCUS_TIMEOUT = 0.8
POLL_INTERVAL = 0.025
_declare(USER, "ShowWindowAsync", win.BOOL, [win.HWND, api.c_int])
_declare(USER, "SetForegroundWindow", win.BOOL, [win.HWND])


def _wait_for_window(root: int, stop: threading.Event, *, restored: bool) -> bool:
    """Wait for a restore or activation transition without taking over keyboard or mouse."""
    deadline = time.monotonic() + FOCUS_TIMEOUT
    while time.monotonic() < deadline:
        if stop.is_set():
            raise InterruptedError("切换已取消")
        reached = not USER.IsIconic(root) if restored else USER.GetForegroundWindow() == root
        if reached:
            return True
        stop.wait(POLL_INTERVAL)
    return False


EX_STYLE, TOPMOST_STYLE = -20, 8
TOPMOST, ORDINARY = -1, -2
KEEP_GEOMETRY_AND_FOCUS = 0x0001 | 0x0002 | 0x0010 | 0x0200
_declare(USER, "GetWindowLongW", win.LONG, [win.HWND, api.c_int])
_declare(USER, "SetWindowPos", win.BOOL,
         [win.HWND, win.HWND, api.c_int, api.c_int, api.c_int, api.c_int, win.UINT])


def _pinned(root: int) -> bool:
    """Read the original window band without activating the window."""
    return bool(USER.GetWindowLongW(root, EX_STYLE) & TOPMOST_STYLE)


def in_front(record: dict) -> bool:
    """Verify Z order among visible ordinary app windows, including non-automatable apps."""
    root = record["hwnd"]
    if _window_pid(root) != record["pid"] or not visible_title(root):
        return False
    desktop = USER.GetThreadDesktop(threading.get_native_id())
    for handle in _enumerate_windows(desktop):
        if handle == root:
            return True
        if not USER.IsWindowVisible(handle) or USER.IsIconic(handle) or _pinned(handle):
            continue
        if USER.GetWindow(handle, GW_OWNER) or protected(handle):
            continue
        if USER.GetWindowTextLengthW(win.HWND(handle)) > 0:
            return False
    return False


def _raise_ordinary(record: dict) -> None:
    """Move to the front of the ordinary band without transferring keyboard input."""
    root = record["hwnd"]
    if _pinned(root) or _window_pid(root) != record["pid"]:
        return
    try:
        if not USER.SetWindowPos(root, TOPMOST, 0, 0, 0, 0, KEEP_GEOMETRY_AND_FOCUS):
            raise api.WinError(api.get_last_error())
    finally:
        if _window_pid(root) == record["pid"] and _pinned(root):
            if not USER.SetWindowPos(root, ORDINARY, 0, 0, 0, 0, KEEP_GEOMETRY_AND_FOCUS):
                raise api.WinError(api.get_last_error())
    if _pinned(root):
        raise RuntimeError("窗口置顶状态未恢复，请检查")


def foreground_receipt(record: dict) -> str:
    """Do not confuse a visible window with a keyboard focus transfer."""
    if _window_pid(record["hwnd"]) != record["pid"]:
        raise ValueError("原窗口已关闭")
    if USER.GetForegroundWindow() == record["hwnd"]:
        return "已切到前台，窗口已激活。"
    if in_front(record):
        return "已显示在普通窗口最前面，键盘焦点未切换。"
    raise ValueError("当前窗口不在前面，未确认切换成功。")


def bring_forward(record: dict, stop: threading.Event) -> str:
    """Activate once or restore normal-window stacking without global input."""
    root = record["hwnd"]
    live = window_record(root, include_minimized=True)
    if not live or (live["pid"],live["path"]) != (record["pid"],record["path"]):
        raise ValueError("目标窗口已变化，未切换")
    if stop.is_set():
        raise InterruptedError("切换已取消")
    if USER.IsIconic(root):
        USER.ShowWindowAsync(root, SW_RESTORE)
        if not _wait_for_window(root,stop,restored=True):
            raise ValueError("窗口未从最小化恢复")
    if stop.is_set() or _window_pid(root) != record["pid"]:
        raise InterruptedError("目标已变或切换已取消")
    if USER.GetForegroundWindow() != root:
        USER.SetForegroundWindow(root)
    if not _wait_for_window(root,stop,restored=False) and not in_front(record):
        if stop.is_set():
            raise InterruptedError("切换已取消")
        _raise_ordinary(record)
    return foreground_receipt(record)
