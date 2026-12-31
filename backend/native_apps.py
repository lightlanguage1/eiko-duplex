"""Owned-window input primitives. No desktop-wide keyboard, pointer or clipboard. O(controls + pixels)."""
import ctypes as api
from contextvars import ContextVar
from dataclasses import dataclass
import time
import uuid
from ctypes import wintypes as win
from pathlib import Path
from threading import Event

from backend import pointer
from backend.virtual_desktop import Workspace

OUTPUT = Path(__file__).resolve().parents[1] / "outputs"
MAX_CHARS = 4096
MAX_CONTROLS = 64
user = pointer.ui
user.GetForegroundWindow.restype = win.HWND
user.SendMessageTimeoutW.argtypes=[win.HWND,win.UINT,win.WPARAM,win.LPARAM,win.UINT,win.UINT,api.POINTER(api.c_size_t)]
CALLBACK=api.WINFUNCTYPE(win.BOOL,win.HWND,win.LPARAM)
WM_SETTEXT,WM_GETTEXT,WM_GETTEXTLENGTH=12,13,14
WM_MOVE_POINTER,WM_DOWN,WM_UP=512,513,514
PASSWORD,READONLY=32,2048


WM_CHAR=0x102


@dataclass
class InputDispatch:
    """One request, shared with its worker through copy_context. No input text."""
    clicked: bool = False
    typed: bool = False


active_dispatch: ContextVar[InputDispatch | None] = ContextVar("active_dispatch",default=None)


def message(handle: int, code: int, number: int=0, pointer_value: int=0) -> int:
    """Send only to a private window, with a bounded wait."""
    result=api.c_size_t()
    dispatch=active_dispatch.get()
    if dispatch is not None:
        # Timeout can occur after delivery. Mark just before the OS boundary.
        dispatch.clicked |= code==WM_DOWN
        dispatch.typed |= code==WM_CHAR
    if not user.SendMessageTimeoutW(handle,code,number,pointer_value,2,1500,api.byref(result)):
        raise ValueError("应用未响应，未重试")
    return result.value


def read_text(handle: int) -> str:
    """Read a bounded non-password control."""
    count=message(handle,WM_GETTEXTLENGTH)+1
    if count>MAX_CHARS*2+1:
        raise ValueError("内容超出当前编辑上限")
    text=api.create_unicode_buffer(count)
    message(handle,WM_GETTEXT,count,api.addressof(text))
    return text.value


def check_cancel(stop: Event) -> None:
    """Check immediately before each native operation."""
    if stop.is_set():
        raise InterruptedError("已停止后续步骤")


def children(root: int) -> list[int]:
    """Bound enumeration for applications containing large documents."""
    found=[]
    @CALLBACK
    def collect(handle: int, unused: int) -> bool:
        if user.IsWindowVisible(win.HWND(handle)) and user.IsWindowEnabled(win.HWND(handle)):
            found.append(handle)
        return len(found)<MAX_CONTROLS
    user.EnumChildWindows(win.HWND(root),collect,0)
    return found


def classify(handle: int) -> str:
    """Infer widget affordances from its live Win32 class and style."""
    name=api.create_unicode_buffer(128)
    user.GetClassNameW(win.HWND(handle),name,len(name))
    role=name.value.casefold()
    if role=="edit" or role.startswith("richedit"):
        return "blocked" if user.GetWindowLongW(win.HWND(handle),-16)&(PASSWORD|READONLY) else "edit"
    return role


def control_rows(space: Workspace, root: int) -> list[tuple]:
    """Describe current controls, without returning their handles to the model."""
    rows=[]
    for handle in children(root):
        if not space.owns(handle):
            continue
        role=classify(handle)
        if role=="blocked":
            continue
        try:
            coords=space.rect(handle)
            label=read_text(handle)[:50] if role in ("button","static") else ""
            rows.append((handle,role,label,coords))
        except (OSError,ValueError):
            continue
    return rows


def dimensions(rect: tuple) -> tuple[int,int]:
    """Compute the visible control size."""
    return rect[2]-rect[0],rect[3]-rect[1]


def hit_test(space: Workspace, point: win.POINT) -> tuple[int,win.POINT]:
    """Resolve a virtual screen point to the innermost owned client area."""
    handle=space.window()
    for _ in range(24):
        local=win.POINT(point.x,point.y)
        user.ScreenToClient(win.HWND(handle),api.byref(local))
        child=user.ChildWindowFromPointEx(handle,local,7)
        if not child or not space.owns(child):
            raise ValueError("指针未命中独立桌面内的控件")
        if child==handle:
            return handle,local
        handle=child
    raise ValueError("窗口层次过深")


def show_at(space: Workspace, label: str, phase: str, point=None) -> None:
    """Only capture the window verified on the private desktop."""
    handle=space.window()
    space.rect(handle)
    pointer.show(handle,label,phase,point)


def replace_text(space: Workspace, control: tuple, value: str, stop: Event) -> str:
    """Hit-test a writable field and verify its actual value after writing."""
    handle,role,_,rect=control
    if role!="edit" or classify(handle)!="edit" or space.rect(handle)!=rect:
        raise ValueError("输入控件已变化")
    width,height=dimensions(rect)
    pos=win.POINT(rect[0]+min(12,width//2),rect[1]+min(12,height//2))
    if hit_test(space,pos)[0]!=handle:
        raise ValueError("输入位置被遮挡，未写入")
    show_at(space,"编辑区","write",pos)
    check_cancel(stop)
    if not space.owns(handle) or classify(handle)!="edit":
        raise ValueError("编辑区已关闭")
    native=value.replace("\r\n","\n").replace("\r","\n").replace("\n","\r\n")
    contents=api.create_unicode_buffer(native)
    if not message(handle,WM_SETTEXT,0,api.addressof(contents)) or read_text(handle)!=native:
        raise ValueError("内容未通过回读，未重试")
    OUTPUT.mkdir(exist_ok=True)
    path=OUTPUT/(uuid.uuid4().hex+".txt")
    with path.open("xb") as stream:
        stream.write(native.encode("utf-8-sig"))
    if path.read_text("utf-8-sig")!=native.replace("\r\n","\n"):
        raise ValueError("文本快照回读失败")
    show_at(space,"编辑区","done",pos)
    return f"已核验输入 {value[:120]} · 快照 {path.name}"


def send_pointer(space: Workspace, point: win.POINT, click: bool, stop: Event) -> str:
    """Deliver local mouse messages to the specific private HWND without system input."""
    foreground = user.GetForegroundWindow() if click else None
    handle,local=hit_test(space,point)
    if classify(handle)=="blocked":
        raise ValueError("不操作受保护控件")
    position=(local.x&65535)|((local.y&65535)<<16)
    check_cancel(stop)
    message(handle,WM_MOVE_POINTER,0,position)
    show_at(space,"独立指针","move",point)
    if not click:
        return "指针已移动"
    check_cancel(stop)
    current, offset = hit_test(space, point)
    if current != handle or (offset.x, offset.y) != (local.x, local.y) or classify(handle) == "blocked":
        raise ValueError("控件已改变，操作中止")
    # A private non-input desktop normally has no foreground HWND.
    isolated = isinstance(space, Workspace) and space.owns(handle)
    if (not foreground and not isolated) or user.GetForegroundWindow() != foreground:
        raise ValueError("前台窗口发生变化，已停止点击")
    check_cancel(stop)
    message(handle,WM_DOWN,1,position)
    if space.owns(handle):
        message(handle,WM_UP,0,position)
    time.sleep(.08)
    if user.GetForegroundWindow() != foreground:
        raise ValueError("点击后前台窗口变化，未验证结果，禁止重试")
    show_at(space,"独立指针","click",point)
    return "已向独立窗口发送点击，请结合新画面判断效果"
