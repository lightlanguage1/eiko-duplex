"""Window-scoped visual targeting and draft verification. O(pixels + text length)."""
from __future__ import annotations

import base64
import subprocess
from pathlib import Path
from threading import Event

import cv2
import numpy as np
import pointer
from attached_window import AttachedWindow, ensure_visible_content
from native_apps import check_cancel, classify, hit_test, message, send_pointer, win

SCALE = 1000
MIN_WIDTH = 120
MIN_HEIGHT = 20
MAX_REGIONS = 8
MAX_DRAFT = 256
SETTLE_SECONDS = .22
OCR_TIMEOUT = 6
WM_CHAR = 0x102
Region = tuple[int,int,int,int]
READER = Path(__file__).with_name("read_pixels.ps1")


def capture_window(space: AttachedWindow) -> np.ndarray:
    """Capture a single protected-checked window, never the desktop."""
    root = space.window()
    ensure_visible_content(root)
    bounds = space.rect(root)
    encoded = pointer.render(root, bounds[2]-bounds[0], bounds[3]-bounds[1])
    if not encoded or space.window()!=root or space.rect(root)!=bounds:
        raise ValueError("窗口画面不可用或位置变化")
    return cv2.imdecode(np.frombuffer(base64.b64decode(encoded), np.uint8), cv2.IMREAD_COLOR)


def find_regions(pixels: np.ndarray) -> list[Region]:
    """Propose wide outlined fields, not semantic labels. The model chooses a region."""
    edges = cv2.Canny(cv2.cvtColor(pixels,cv2.COLOR_BGR2GRAY),8,24)
    regions: list[Region] = []
    contours = cv2.findContours(edges,cv2.RETR_LIST,cv2.CHAIN_APPROX_SIMPLE)[0]
    for contour in contours:
        left,top,width,height = cv2.boundingRect(contour)
        if width<MIN_WIDTH or height<MIN_HEIGHT or width<3*height:
            continue
        if cv2.contourArea(contour)<.85*width*height:
            continue
        area = (left,top,width,height)
        if not any(max(abs(first-second) for first,second in zip(area,other))<6 for other in regions):
            regions.append(area)
    return sorted(regions,key=lambda area:area[2]*area[3],reverse=True)[:MAX_REGIONS]


def describe_regions(pixels: np.ndarray) -> str:
    """Provide normalized anchors for the model to check against the actual image."""
    height,width = pixels.shape[:2]
    boxes = []
    for left,top,span,rise in find_regions(pixels):
        column = round((left+span*.45)*SCALE/width)
        row = round((top+min(rise*.5,32))*SCALE/height)
        boxes.append(f"({column},{row})宽{round(span*SCALE/width)}高{round(rise*SCALE/height)}")
    return "画面长框候选（含非输入区，按截图辨别）："+"；".join(boxes) if boxes else ""


def select_region(pixels: np.ndarray, params: dict) -> Region:
    """Require a clearly bounded candidate. Never guess a target from screen center."""
    height,width = pixels.shape[:2]
    column,row = params["x"]*width/SCALE,params["y"]*height/SCALE
    matches = [(left,top,span,rise) for left,top,span,rise in find_regions(pixels)
               if left<column<left+span and top<row<top+rise]
    if len(matches)!=1:
        raise ValueError("未命中唯一长框，请按最新图重新定位。"+describe_regions(pixels))
    return matches[0]


def read_region(pixels: np.ndarray, region: Region) -> str:
    """OCR only a cropped region with the offline Windows recognizer over stdin."""
    left,top,width,height = region
    crop = pixels[top:top+height,left:left+width]
    enlarged = cv2.resize(crop,None,fx=3,fy=3,interpolation=cv2.INTER_CUBIC)
    encoded = base64.b64encode(cv2.imencode(".png",enlarged)[1])
    task = subprocess.run(["powershell.exe","-NoProfile","-NonInteractive","-File",str(READER)],
                          input=encoded+b"\n",capture_output=True,timeout=OCR_TIMEOUT,
                          creationflags=subprocess.CREATE_NO_WINDOW)
    if task.returncode:
        raise ValueError("本地文字识别不可用，不能确认输入")
    return task.stdout.decode("utf8").strip()


def validate_draft(text: str) -> None:
    """Only printable single-line Unicode, never commands such as enter or tab."""
    if not text.strip() or len(text)>MAX_DRAFT or not text.isprintable():
        raise ValueError("仅支持单行可打印草稿，最多256字。不发送回车。")


def write_characters(space: AttachedWindow, handle: int, text: str, stop: Event) -> None:
    """Deliver UTF-16 units to the bound HWND only. Never send keys globally."""
    validate_draft(text)
    root = space.window()
    for character in text:
        check_cancel(stop)
        if space.window()!=root or not space.owns(handle) or classify(handle)=="blocked":
            raise ValueError("输入目标已改变，可能只写入部分，先核实")
        for unit in np.frombuffer(character.encode("utf-16-le"),dtype="<u2"):
            message(handle,WM_CHAR,int(unit),1)


def verify_draft(before: str, after: str, text: str) -> bool:
    """Require the full new text in the selected region and a new occurrence."""
    content = "".join(text.split())
    if not content:
        return False
    return "".join(after.split()).count(content)>"".join(before.split()).count(content)


def verify_stable_field(space: AttachedWindow, pixels: np.ndarray, region: Region) -> None:
    """Abort if content changes while OCR is working. Ignore a narrow caret."""
    latest = capture_window(space)
    if latest.shape!=pixels.shape:
        raise ValueError("画面尺寸变化，未输入")
    left,top,width,height = region
    changes = cv2.absdiff(pixels,latest)[top:top+height,left:left+width]
    if np.count_nonzero((changes>16).any(axis=(0,2)))>3:
        raise ValueError("输入区在变化，未写入，请等用户结束编辑")


def enter_draft(space: AttachedWindow, params: dict, point: win.POINT, stop: Event) -> str:
    """Type once, never submit, verify pixels independently from tool arguments."""
    text = params["text"]
    validate_draft(text)
    pixels = capture_window(space)
    region = select_region(pixels,params)
    handle,_ = hit_test(space,point)
    if handle!=params["native"][1] or space.rect(space.window())!=params["bounds"]:
        raise ValueError("目标已变，未输入")
    check_cancel(stop)
    send_pointer(space,point,True,stop)
    if stop.wait(SETTLE_SECONDS):
        raise InterruptedError
    pending = capture_window(space)
    before = read_region(pending,region)
    verify_stable_field(space,pending,region)
    if hit_test(space,point)[0]!=handle or space.rect(space.window())!=params["bounds"]:
        raise ValueError("点击后目标已变，未输入")
    write_characters(space,handle,text,stop)
    stop.wait(SETTLE_SECONDS)
    after = read_region(capture_window(space),region)
    if not verify_draft(before,after,text):
        raise ValueError("草稿未核实，禁止重复输入或发送。先 observe 检查目标区域。")
    return "仅草稿，未发送。目标区域实际识别："+after[:MAX_DRAFT]
