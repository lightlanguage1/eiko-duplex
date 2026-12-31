"""Read the private UIA tree in a bounded helper. O(visited controls) time and space."""
import json
import logging
import os
import subprocess
from pathlib import Path

from backend.native_apps import classify, hit_test, win
from backend.virtual_desktop import Workspace
from backend.uia_binding import ControlBinding, ancestor_path, relocate

HELPER = Path(__file__).resolve().parents[1] / "private_uia.exe"
TIMEOUT_SECONDS = 10
MAX_DESCRIPTION = 950
ACTION_ROLES = {"Button", "CheckBox", "RadioButton", "TabItem", "ListItem", "TreeItem",
                "MenuItem", "Hyperlink", "ComboBox", "SplitButton"}


def read_tree(space: Workspace, root: int) -> list[dict]:
    """Run only the prebuilt local reader. Verify ownership around the sample."""
    if space.window() != root:
        raise ValueError("窗口已改变，请重新观察")
    environment = dict(os.environ, OMNI_DESKTOP=space._name, OMNI_OWNER=str(space.pid),
                       OMNI_WINDOW=str(root), OMNI_CHECK_ONLY="0")
    process = subprocess.run([str(HELPER)],
                             env=environment, cwd=Path(__file__).resolve().parents[1], capture_output=True,
                             creationflags=subprocess.CREATE_NO_WINDOW, timeout=TIMEOUT_SECONDS, check=True)
    rows = json.loads(process.stdout.decode("utf-8"))
    if not rows or rows[0]["handle"] != root or space.window() != root:
        raise ValueError("无法核验私有窗口控件树")
    return rows


def sample_tree(space: Workspace, root: int) -> list[dict]:
    """Reject captures when the provider cannot rule out protected controls."""
    try:
        return read_tree(space, root)
    except subprocess.CalledProcessError as error:
        if b"UnauthorizedAccessException" in (error.stderr or b""):
            raise PermissionError("检测到受保护输入，拒绝读取整个窗口") from error
        raise PermissionError("控件检查失败，无法确认窗口安全") from error
    except (OSError, RuntimeError, ValueError, subprocess.SubprocessError) as error:
        logging.warning("UIA sample unavailable: %s", type(error).__name__)
        raise PermissionError("控件检查失败，未截取窗口") from error


def actionable(rows: list[dict]) -> list[tuple[int, str]]:
    """Expose actionable captions, never synthetic control identifiers."""
    return [(number, " ".join(row["label"].split())) for number,row in enumerate(rows,1)
            if row["enabled"] and row["role"] in ACTION_ROLES and row["label"].strip()]


def named_control(rows: list[dict], label: str) -> int:
    """Bind a unique real caption or its exact base without the displayed state."""
    caption=" ".join(label.split()).casefold()
    buttons=actionable(rows)
    matches=[number for number,text in buttons if text.casefold()==caption]
    if not matches:
        matches=[number for number,text in buttons
                 if text.replace("，",",").partition(",")[0].strip().casefold()==caption]
    if len(matches)!=1:
        raise ValueError("控件名称不存在或不唯一。请核对最新可操作名称，勿猜编号。")
    return matches[0]


def describe_tree(rows: list[dict]) -> str:
    """Prefer real visible control names over volatile tree positions."""
    if not rows:
        return "UIA 不可用"
    buttons=actionable(rows)
    names=list(dict.fromkeys(label for _,label in buttons))
    captions=[row["label"] for row in rows if row["role"] in {"Text","Heading"} and row["label"]]
    choice="可操作名称（uia_action 的 label 照抄原文）："+" | ".join(names)
    return (choice+"。可见文字："+" | ".join(captions))[:MAX_DESCRIPTION]


def resolve_target(rows: list[dict], number: int) -> tuple[dict, int]:
    """Validate a visible action and locate its nearest native window ancestor."""
    if type(number) is not int or not 1 <= number <= len(rows):
        raise ValueError("请使用最新 UIA 编号")
    target = rows[number-1]
    if target["role"] not in ACTION_ROLES or not target["identity"]:
        raise ValueError("该控件不支持 UIA 点击")
    ancestor_path(rows, number)
    current = target
    handle = 0
    while current:
        if not current["enabled"]:
            raise ValueError("控件不可用")
        handle = handle or current["handle"]
        current = rows[current["parent"]-1] if current["parent"] else None
    return target, handle


def locate_target(space: Workspace, view: tuple, rows: list[dict], number: int) -> win.POINT:
    """Reject stale geometry, foreign children, protected fields and occluded controls."""
    root, bounds, _ = view
    target, handle = resolve_target(rows, number)
    left, top, right, bottom = target["bounds"]
    if not left < right or not top < bottom:
        raise ValueError("目标位置为空")
    point = win.POINT(int((left+right)/2), int((top+bottom)/2))
    if not (bounds[0] <= point.x < bounds[2] and bounds[1] <= point.y < bounds[3]):
        raise ValueError("控件中心不在窗口内")
    if space.window() != root or space.rect(root) != bounds or not space.owns(handle):
        raise ValueError("窗口已改变")
    if hit_test(space, point)[0] != handle or classify(handle) == "blocked":
        raise ValueError("控件被遮挡或受保护")
    return point


def locate_live(space: Workspace, binding: ControlBinding) -> tuple[list[dict], int, win.POINT]:
    """Resample the same root and obtain the target's current centre, without any input."""
    if space.window() != binding.root:
        raise ValueError("活动窗口已更换")
    bounds = space.rect(binding.root)
    rows = sample_tree(space, binding.root)
    number = relocate(binding, rows)
    point = locate_target(space, (binding.root, bounds, ()), rows, number)
    return rows, number, point
