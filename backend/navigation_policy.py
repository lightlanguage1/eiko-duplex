"""Local navigation classification using live control metadata. O(label length + controls)."""
import re
import unicodedata
from ctypes import wintypes as win

NAVIGATION_ROLES = {"Button", "TabItem", "TreeItem", "MenuItem"}
VIEW_ACTION = re.compile(
    r"(?:展开|收起|折叠|隐藏|显示)(?:全部|更多|置顶|最近|当前)?"
    r"(?:聊天|会话|消息列表|分组|列表|侧栏|侧边栏|面板|导航栏|菜单|工具栏|详情|目录|树|选项)?"
    r"(?:列表)?(?:[,， ]*已(?:展开|折叠|收起))?|"
    r"上一页|下一页|返回上一级|放大|缩小|实际大小|适应窗口|"
    r"(?:expand|collapse|show|hide)(?: (?:all|more|pinned|recent))?"
    r"(?: (?:chats|conversations|sidebar|panel|menu|toolbar|list|details))?"
    r"(?:,? (?:expanded|collapsed))?|previous page|next page|zoom in|zoom out"
)
VIEW_TAB = re.compile(r"聊天|会话|消息|联系人|通讯录|好友|群聊|最近|文件|主页|首页|视图|chats|contacts|messages|recent|home|view")


def is_navigation(role: str, label: str) -> bool:
    """Do not use model-provided descriptions to authorize a click."""
    if role not in NAVIGATION_ROLES or not label or len(label) >= 80:
        return False
    caption = " ".join(unicodedata.normalize("NFKC", label).casefold().split())
    return bool(VIEW_ACTION.fullmatch(caption) or
                (role in {"TabItem", "Button"} and VIEW_TAB.fullmatch(caption)))


def navigation_at(rows: list[dict], point: win.POINT) -> int:
    """Map a point to a unique enabled navigation control, rejecting ambiguous overlaps."""
    matches = []
    for number, row in enumerate(rows, 1):
        left, top, right, bottom = row["bounds"]
        if left <= point.x < right and top <= point.y < bottom and row["role"] in NAVIGATION_ROLES:
            matches.append(number)
    if len(matches) != 1:
        return 0
    target = rows[matches[0]-1]
    return matches[0] if is_navigation(target["role"], target["label"]) else 0
