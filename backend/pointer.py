"""Virtual pointer scoped to one newly launched HWND. O(window pixels), no screen capture."""
import base64
import ctypes as api
import io
from contextvars import ContextVar
from ctypes import wintypes as win

from PIL import Image

stream = ContextVar("window_frames", default=None)
ui = api.WinDLL("user32",use_last_error=True)
gdi = api.WinDLL("gdi32",use_last_error=True)
HANDLE = win.HANDLE
ui.ChildWindowFromPointEx.restype = win.HWND
ui.ChildWindowFromPointEx.argtypes = [win.HWND,win.POINT,win.UINT]
ui.GetWindowDC.restype = HANDLE
ui.GetWindowDC.argtypes = [win.HWND]
ui.PrintWindow.argtypes = [win.HWND,HANDLE,win.UINT]
ui.ReleaseDC.argtypes = [win.HWND,HANDLE]
gdi.CreateCompatibleDC.restype=HANDLE
gdi.CreateCompatibleDC.argtypes=[HANDLE]
gdi.CreateCompatibleBitmap.restype=HANDLE
gdi.CreateCompatibleBitmap.argtypes=[HANDLE,api.c_int,api.c_int]
gdi.SelectObject.restype=HANDLE
gdi.SelectObject.argtypes=[HANDLE,HANDLE]
gdi.DeleteObject.argtypes=[HANDLE]
gdi.DeleteDC.argtypes=[HANDLE]
gdi.GetDIBits.argtypes=[HANDLE,HANDLE,win.UINT,win.UINT,api.c_void_p,api.c_void_p,win.UINT]
MAX_PIXELS = 16000000


def rectangle(handle: int) -> win.RECT:
    """Get window-local geometry without reading any other app."""
    rect=win.RECT()
    if not ui.GetWindowRect(win.HWND(handle),api.byref(rect)):
        raise ValueError("目标窗口已关闭")
    return rect


def target_edit(handle: int, expected: int) -> win.POINT:
    """Hit-test the virtual cursor inside this window before dispatching to its editor."""
    point=win.POINT(12,12)
    ui.ClientToScreen(win.HWND(expected),api.byref(point))
    local=win.POINT(point.x,point.y)
    ui.ScreenToClient(win.HWND(handle),api.byref(local))
    if ui.ChildWindowFromPointEx(handle,local,2)!=expected:
        raise ValueError("虚拟指针没有命中目标编辑区，操作已停止")
    return point


def copy_bitmap(context: int, bitmap: int, width: int, height: int) -> str:
    """Encode only the selected app's drawing surface, without desktop cropping."""
    header=(api.c_int32*11)(40,width,-height,1|(32<<16))
    pixels=api.create_string_buffer(width*height*4)
    if not gdi.GetDIBits(context,bitmap,0,height,pixels,header,0):
        return ""
    image=Image.frombuffer("RGB",(width,height),pixels.raw,"raw","BGRX",0,1)
    if not image.getbbox():
        return ""
    image.thumbnail((1280,800))
    output=io.BytesIO()
    image.save(output,"PNG")
    return base64.b64encode(output.getvalue()).decode("ascii")


def render(handle: int, width: int, height: int) -> str:
    """Release all GDI objects even if the target does not implement PrintWindow."""
    if not 0<width*height<=MAX_PIXELS:
        return ""
    source=ui.GetWindowDC(handle)
    if not source:
        return ""
    context=gdi.CreateCompatibleDC(source)
    bitmap=gdi.CreateCompatibleBitmap(source,width,height)
    try:
        if not context or not bitmap:
            return ""
        previous=gdi.SelectObject(context,bitmap)
        painted=ui.PrintWindow(handle,context,2)
        gdi.SelectObject(context,previous)
        return copy_bitmap(context,bitmap,width,height) if painted else ""
    finally:
        gdi.DeleteObject(bitmap)
        gdi.DeleteDC(context)
        ui.ReleaseDC(handle,source)


def show(handle: int, app: str, phase: str, point: win.POINT | None=None) -> None:
    """Display a cursor at the native action point; never move the OS pointer."""
    send=stream.get()
    if send is None:
        return
    rect=rectangle(handle)
    width,height=rect.right-rect.left,rect.bottom-rect.top
    image=render(handle,width,height)
    if not image:
        send(dict(type="note",text="此应用无法提供后台预览"))
        return
    captions={"target":"已定位应用窗口","write":"命中编辑区，正在写入","done":"已回读","move":"移动指针","click":"点击后界面","observe":"观察界面"}
    pos=point or win.POINT(rect.left+width//2,rect.top+min(height//2,18))
    send(dict(type="pointer",app=app,image=image,x=(pos.x-rect.left)/width,
              y=(pos.y-rect.top)/height,phase=phase,caption=captions[phase]))
