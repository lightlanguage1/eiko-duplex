"""Existing-window Win32 workspace. Only one worker touches HWNDs; O(visible controls + pixels)."""
import logging
from backend.attached_window import attach_window, resolve_window, ensure_visible_content
from threading import Event

from backend import catalog
from backend import private_uia
from backend import visual_input
from backend.uia_binding import ControlBinding, bind_control, readback
from backend.navigation_policy import is_navigation, navigation_at
from backend.control_map import target_button,map_buttons
from backend.native_apps import (MAX_CHARS, active_dispatch, check_cancel, control_rows, dimensions, hit_test, read_text,
                         replace_text, send_pointer, show_at, win)
from backend.operations import write_sheet, describe_usage


WRITES = {"edit_text","append_text","replace_text"}
PREVIEW_CHARS = 500
READBACK_DELAYS = (0.0, 0.16, 0.32, 0.48)

def compose_edit(name: str, original: str, fields: dict) -> str:
    """Build a local edit in O(text length) without guessing missing anchors."""
    if name=="append_text":
        separator="" if original.endswith("\n") or not original else "\n"
        return original+separator+fields["text"].lstrip("\r\n")
    if name=="replace_text":
        anchor=fields["old"]
        if original.count(anchor)!=1:
            raise ValueError("原文未唯一匹配，未修改。请先 read_text 核实原文。")
        return original.replace(anchor,fields["new"],1)
    return fields["text"]


def choices(records: list[dict]) -> str:
    """Do not forward executable paths as instructions."""
    return "、".join(record["name"] for record in records[:35]) or "没有匹配"


def resolve_app(records: list[dict], query: str) -> dict:
    """Never launch a guessed or unregistered binary."""
    matches=catalog.find(records,query)
    if len(matches)!=1:
        raise ValueError("请明确应用名称："+choices(matches))
    record=matches[0]
    if not catalog.validate_target(record):
        raise ValueError("注册信息已经变化")
    return record


def coordinates(rect: tuple, args: dict) -> win.POINT:
    """Map normalized coordinates to client pixels on the non-input desktop."""
    x,y=args.get("x"),args.get("y")
    if any(type(n)!=int or not 0<=n<=1000 for n in (x,y)):
        raise ValueError("坐标超出窗口")
    width,height=dimensions(rect)
    return win.POINT(rect[0]+round((width-1)*x/1000),rect[1]+round((height-1)*y/1000))


def describe(rows: list, rect: tuple) -> str:
    """Supply live geometry rather than a fixed per-application step list."""
    width,height=dimensions(rect)
    controls=[]
    for i,(_,role,label,(left,top,right,bottom)) in enumerate(rows,1):
        x=round(500*(left+right-2*rect[0])/width)
        y=round(500*(top+bottom-2*rect[1])/height)
        controls.append(f"{i} {role} {label} ({x},{y})")
    return "；".join(controls)[:1100] or "无标准控件，参考截图"


class Surface:
    """Bind to a single existing window."""
    def __init__(self) -> None:
        """Start with no active control identifiers."""
        self.tree = []
        self.space=None
        self.app=""
        self.path=""
        self.observed=None
        self.written={}
        self.read_only=True

    def close(self) -> None:
        """Release the binding without affecting the user application."""
        if self.space:
            self.space.close()
        self.__init__()

    def inspect(self) -> tuple:
        """Capture a stable list for the next action."""
        if not self.space:
            raise ValueError("请先打开应用")
        handle=self.space.window()
        ensure_visible_content(handle)
        return handle,self.space.rect(handle),control_rows(self.space,handle)

    def observe(self) -> str:
        """Read live widgets, pair with the screenshot on the next media unit."""
        if not self.space:
            raise ValueError("请先选择已有窗口")
        root = self.space.window()
        self.tree = private_uia.sample_tree(self.space, root)
        rect = self.space.rect(root)
        rows = [] if self.read_only else control_rows(self.space, root)
        self.observed = root, rect, rows
        show_at(self.space,self.app,"observe")
        if self.read_only:
            return self.app + " · 只读 · " + private_uia.describe_tree(self.tree).replace("可操作名称（uia_action 的 label 照抄原文）", "只读控件")
        buttons=map_buttons(self.observed)["controls"]
        if not buttons and not private_uia.actionable(self.tree):
            hints=visual_input.describe_regions(visual_input.capture_window(self.space))
            return self.app+" · 无命名控件。自绘输入框直接 visual_draft，其他目标 click 后 observe。"+hints+describe(rows,rect)
        labels="、".join(button["name"] for button in buttons)
        caption=" · 可按名称操作："+labels[:360] if labels else ""
        native = " · Win32 编号和中心点：" + describe(rows,rect) + caption
        return self.app + " · " + private_uia.describe_tree(self.tree) + native

    def open(self, record: dict, stop: Event) -> str:
        """Bind exactly one existing window, without a process-launch fallback."""
        check_cancel(stop)
        if "hwnd" not in record:
            record = resolve_window(record["name"])
        if self.space:
            if self.space.window() == record["hwnd"]:
                return self.observe()
            raise ValueError("当前工作单元已绑定其他窗口")
        self.space = attach_window(record)
        try:
            self.path = record["path"]
            self.app = f"{record['name']} #{record['hwnd']}"
            self.read_only = self.space.read_only
            check_cancel(stop)
            result = self.observe()
            logging.info("attached window pid=%s hwnd=%s readonly=%s",
                         self.space.pid, record["hwnd"], self.read_only)
            mode = "仅观察，禁止输入和点击" if self.read_only else "可操作"
            return f"已后台连接已有窗口，{mode}，未切前台，未点击。"+result
        except Exception:
            self.close()
            raise

    def require_access(self, name: str) -> None:
        """Block input at both proposal and delivery time on an observation-only window."""
        if name in {"open_app", "observe", "system_usage", "create_sheet"}:
            return
        if not self.space:
            raise ValueError("请先选择已有窗口")
        if self.read_only:
            raise ValueError("该窗口仅允许观察，不可输入、点击或读取编辑框原文")

    def current(self) -> tuple:
        """Keep the root stable; callers verify only the requested control."""
        observed = self.inspect()
        if not self.observed or observed[0] != self.observed[0]:
            raise ValueError("窗口已变化，请调用 observe 后再操作")
        return observed

    def editor(self, number: int) -> tuple:
        """Pin the original editor handle even when siblings are reordered."""
        fresh = self.current()[2]
        rows = self.observed[2]
        if number == 0:
            choices = [index for index, row in enumerate(rows, 1) if row[1] == "edit"]
            if len(choices) == 1:
                number = choices[0]
        if 1 <= number <= len(rows) and rows[number - 1][1] == "edit":
            for row in fresh:
                if row[:2] == rows[number - 1][:2]:
                    return row
        raise ValueError("原编辑框不存在或不唯一，未输入。先 observe，自绘编辑区请看图定位并用 visual_draft。")

    def bind_native(self, view: tuple, args: dict) -> tuple:
        """Pin the exact native target under a normalized pointer."""
        root, bounds, rows = view
        point = coordinates(bounds, args)
        handle, _ = hit_test(self.space, point)
        record = next((row[:3] for row in rows if row[0] == handle), None)
        if handle != root and record is None:
            raise ValueError("无法核对原控件，请重新观察")
        return root, handle, record

    def prepare_native(self, args: dict) -> str:
        """Resolve actual button identity before allowing harmless view transitions."""
        view = self.current()
        args.update(target_button(view, args["label"]))
        args["native"] = self.bind_native(view, args)
        record = args["native"][2]
        if not record or record[1:] != ("button", args["name"]):
            raise ValueError("按钮中心被遮挡，请重新观察")
        if is_navigation("Button", args["name"]):
            return ""
        return f"{self.app} · 点击 {args['name']} · {args['purpose']}"

    def prepare_point(self, args: dict) -> str:
        """Rebind recognizable UIA controls; guard raw coordinates with exact geometry."""
        view = self.current()
        number = navigation_at(self.tree, coordinates(self.observed[1], args))
        if number:
            args["control"] = number
            return self.prepare_uia(args)
        if view[1] != self.observed[1]:
            raise ValueError("窗口位置变化，请重新观察后选择坐标")
        args["native"] = self.bind_native(view, args)
        args["bounds"] = view[1]
        record = args["native"][2]
        if record and record[1] == "edit" and record in [row[:3] for row in self.observed[2]]:
            return ""
        return f"{self.app} · 点击 ({args['x']},{args['y']}) · {args['purpose']}"

    def refresh_error(self, reason: ValueError, delivered: bool = False) -> ValueError:
        """Refresh the model snapshot after a stale target, without repeating side effects."""
        stage = "可能已点击，禁止直接重试" if delivered else "未点击"
        self.tree = []
        try:
            observation = self.observe()
        except (ValueError, RuntimeError, OSError) as failure:
            return ValueError(f"{stage}，{reason}。重新观察失败：{failure}")
        return ValueError(f"{stage}，{reason}。已刷新，请按新名称核对。{observation}")

    def prepare_uia(self, args: dict) -> str:
        """Rebind the proposed control before preview; unrelated control changes are immaterial."""
        try:
            if "label" in args:
                args["control"]=private_uia.named_control(self.tree,args["label"])
            number = args["control"]
            target, _ = private_uia.resolve_target(self.tree, number)
            binding = bind_control(self.tree, number)
            _, current_number, point = private_uia.locate_live(self.space, binding)
        except ValueError as error:
            raise self.refresh_error(error) from error
        show_at(self.space, self.app, "target", point)
        args["proposal"] = (binding, args["purpose"])
        if is_navigation(target["role"], target["label"]):
            return ""
        return f"{self.app} · UIA #{current_number} 点击 {target['role']} {target['label']} · {args['purpose']}"

    def verify_uia(self, binding: ControlBinding, stop: Event) -> str:
        """Poll only observations. Require two consecutive matching changes before reporting."""
        previous = ""
        for delay in READBACK_DELAYS:
            if stop.wait(delay):
                raise InterruptedError
            observation = self.observe()
            check_cancel(stop)
            result = readback(binding, self.tree)
            if result.startswith("目标状态变化：") and result == previous:
                break
            previous = result
        else:
            if result.startswith("目标状态变化："):
                result = "目标变化尚未稳定，未验证操作结果"
        return f"已发送一次点击。{result}。核对画面后再判断，勿重复点击。{observation}"

    def execute_uia(self, args: dict, stop: Event) -> str:
        """Resolve the approved target again. Never reuse coordinates from before the wait."""
        proposal = args.pop("proposal", None)
        if not proposal or proposal[0].number != args["control"] or proposal[1] != args["purpose"]:
            raise ValueError("控件请求已过期，请重新观察")
        binding = proposal[0]
        check_cancel(stop)
        try:
            rows, number, point = private_uia.locate_live(self.space, binding)
        except ValueError as error:
            raise self.refresh_error(error) from error
        args["resolved_control"] = number
        current = bind_control(rows, number)
        logging.info("UIA resolved original=%d current=%d", binding.number, number)
        self.tree = []
        try:
            send_pointer(self.space, point, True, stop)
            check_cancel(stop)
            return self.verify_uia(current, stop)
        except ValueError as error:
            dispatch = active_dispatch.get()
            raise self.refresh_error(error, delivered=dispatch is None or dispatch.clicked) from error

    def prepare_edit(self, name: str, args: dict) -> str:
        """Keep a copy of the exact edit value considered during approval."""
        handle = self.editor(args["control"])[0]
        previous = read_text(handle)
        args["expected"] = (handle, previous)
        args["text"] = compose_edit(name, previous.replace("\r\n", "\n"), args)
        if len(args["text"]) > MAX_CHARS:
            raise ValueError("合并后超过编辑上限，原文未改")
        if previous != self.written.get(handle, ""):
            return "修改非助手写入的内容：" + args["text"][:160]
        return ""

    def approve_reason(self, name: str, args: dict) -> str:
        """Allow verified navigation without prompting, preserving action-specific approvals."""
        self.require_access(name)
        if name == "uia_action":
            return self.prepare_uia(args)
        if name == "open_app":
            return ""  # resolve_app already validated the local GUI target.
        if name in WRITES:
            return self.prepare_edit(name, args)
        if name == "press_button":
            return self.prepare_native(args)
        if name == "visual_draft":
            visual_input.validate_draft(args["text"])
            view = self.current()
            if view[1]!=self.observed[1]:
                raise ValueError("窗口变化，先重新观察")
            args["native"]=self.bind_native(view,args)
            args["bounds"]=view[1]
            return ""
        if name == "click":
            return self.prepare_point(args)
        return ""

    def edit(self, args: dict, stop: Event) -> str:
        """Send the edit only to the requested current control."""
        field=self.editor(args["control"])
        if args["expected"]!=(field[0],read_text(field[0])):
            raise ValueError("编辑框内容已变，未覆盖。请重新读取")
        result=replace_text(self.space,field,args["text"],stop)
        self.tree = []
        self.written[field[0]]=read_text(field[0])
        self.observed=self.inspect()
        return result

    def perform_pointer(self, name: str, args: dict, stop: Event) -> str:
        """Check bound native target, deliver once, then capture fresh evidence."""
        view = self.current()
        if name == "press_button":
            target = target_button(view, args["label"])
            if any(target[key] != args[key] for key in ("role", "name")):
                raise ValueError("按钮已变，请重新观察")
            args.update(target)
        if name == "click" and args.get("bounds") != view[1]:
            raise ValueError("已确认的点击位置失效，请重新观察")
        if name != "move_pointer" and self.bind_native(view, args) != args.get("native"):
            raise ValueError("已确认的目标变化，请重新观察")
        position = coordinates(view[1], args)
        self.tree = []
        result = send_pointer(self.space, position, name != "move_pointer", stop)
        check_cancel(stop)
        return result + "；" + self.observe()

    def perform(self, name: str, args: dict, stop: Event) -> str:
        """Execute one action per model call and return factual observations."""
        check_cancel(stop)
        self.require_access(name)
        if name=="open_app":
            return self.open(args["record"],stop)
        if name=="uia_action" or (name=="click" and "proposal" in args):
            return self.execute_uia(args, stop)
        if name=="visual_draft":
            point=coordinates(args["bounds"],args)
            try:
                return visual_input.enter_draft(self.space,args,point,stop)
            finally:
                show_at(self.space,self.app,"observe")
        if name=="read_text":
            original=read_text(self.editor(args["control"])[0])
            return f"共 {len(original)} 字符 · 编辑框开头内容："+original[:PREVIEW_CHARS]
        if name in WRITES:
            return self.edit(args,stop)
        if name=="observe":
            return self.observe()
        if name in ("press_button", "click", "move_pointer"):
            return self.perform_pointer(name, args, stop)
        if name=="system_usage":
            return describe_usage()
        if name=="create_sheet":
            return write_sheet(args["csv"])
        raise ValueError("不支持此项操作")
