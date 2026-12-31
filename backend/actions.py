"""Non-blocking MiniCPM tool dispatcher. O(apps) inventory and one private executor per call."""
import asyncio
from backend.context_policy import SessionReuse, signature
from backend.native_apps import InputDispatch, active_dispatch
import base64
from collections import deque
from backend import artifacts
from backend.app_pool import AppPool
import io
import logging
import json
import secrets
import threading
import time
from backend import attached_window
from backend import shell_tools
from backend import system_tools
from backend import device_tools
from backend import file_tools
from backend.session_journal import SessionJournal
from functools import partial

from dataclasses import dataclass,field

from aiohttp import web
from PIL import Image

from backend import catalog
from backend import web_reader
import research_library
from backend.background_search import SearchSession
from backend import dynamic_web
from backend import pointer
from backend.operations import usage
from backend.tools_omni import TOOLS,PROMPT
from backend.workbench import WRITES

ORIGIN="127.0.0.1:8797"
FIELDS={tool["function"]["name"]:tool["function"]["parameters"]["properties"] for tool in TOOLS}
LABELS=dict(visual_draft="看图输入草稿并回读",read_text="回读原文",append_text="追加并回读",replace_text="局部修改并回读",browse="后台浏览网页",find_apps="搜索应用",open_app="切到前台",inspect_window="后台查看",observe="观察窗口",edit_text="输入并回读",
            click="点击控件",move_pointer="移动独立光标",system_usage="检查资源",create_sheet="新建表格")
LABELS.update(research_library.LABELS)
LABELS.update(web_search="后台搜索",search_read="阅读搜索来源")
LABELS.update(artifacts.LABELS,plan="任务计划",workspace="查看工作区",press_button="定位按钮",
              read_page="浏览页面",follow_link="打开链接")
LABELS.update(dynamic_web.LABELS,web_open="打开动态网站",uia_action="操作应用控件")
DYNAMIC=set(dynamic_web.LABELS)|{"web_open"}
SYSTEM_LABELS = {**system_tools.LABELS, **file_tools.LABELS, **device_tools.LABELS}
LABELS.update(SYSTEM_LABELS)
if set(FIELDS) != set(LABELS) | {"cancel_task"} or len(FIELDS) != len(TOOLS):
    raise RuntimeError("工具定义与执行入口不一致")
CACHED=None
FRAME_SIZE=(768,576)
FRAME_QUALITY=86
TARGET_RADIUS=24
NORMALIZED_EDGE=1000
FRAME_TIMEOUT=4
CAPTURE_INTERVAL=.48
MAX_FRAME_AGE=2.5
MAX_HISTORY=48
MAX_OBSERVATION=1800
CAPTURE_RETRY=1.0


def encode_observation(frame: dict) -> str:
    """Bound model-frame dimensions off the event loop. O(source pixels)."""
    if not frame.get("image"):
        return ""
    with Image.open(io.BytesIO(base64.b64decode(frame["image"]))) as source:
        picture=source.convert("RGB")
    picture.thumbnail(FRAME_SIZE)
    encoded=io.BytesIO()
    picture.save(encoded,"JPEG",quality=FRAME_QUALITY)
    return base64.b64encode(encoded.getvalue()).decode("ascii")


def check_target_pixels(previous: str, current: str, params: dict) -> None:
    """Compare the actual model-view JPEG region before dispatch. O(frame pixels)."""
    if not previous or not current:
        raise ValueError("缺少已送达的窗口画面，请先 observe 再定位")
    if previous == current:
        return
    with Image.open(io.BytesIO(base64.b64decode(previous))) as before, Image.open(
            io.BytesIO(base64.b64decode(current))) as after:
        if before.size != after.size:
            raise ValueError("窗口尺寸变化，请先 observe 再定位")
        column = round(params["x"] * (before.width - 1) / NORMALIZED_EDGE)
        row = round(params["y"] * (before.height - 1) / NORMALIZED_EDGE)
        region = (column-TARGET_RADIUS, row-TARGET_RADIUS, column+TARGET_RADIUS, row+TARGET_RADIUS)
        if before.crop(region).tobytes() != after.crop(region).tobytes():
            raise ValueError("目标区域已变化，未点击。先 observe 看最新画面，再重新定位")


def capture_front(handle: int) -> str:
    """Capture only a selected and still-foreground app. O(window pixels)."""
    if handle != attached_window.foreground_handle():
        return ""
    attached_window.ensure_visible_content(handle)
    bounds=pointer.rectangle(handle)
    if handle != attached_window.foreground_handle():
        return ""
    frame=pointer.render(handle,bounds.right-bounds.left,bounds.bottom-bounds.top)
    if not frame or handle != attached_window.foreground_handle():
        return ""
    return encode_observation({"image":frame})


async def preload(app: web.Application) -> None:
    """Discover applications outside the WebSocket loop."""
    global CACHED
    CACHED=asyncio.create_task(asyncio.to_thread(catalog.discover))


async def resources(request: web.Request) -> web.Response:
    """Sample without blocking incoming speech."""
    if request.host!=ORIGIN:
        raise web.HTTPForbidden()
    return web.json_response(await asyncio.to_thread(usage),headers={"Cache-Control":"no-store"})


def validate(name: str, args: dict) -> None:
    """Check the complete native function call, rejecting unknown fields."""
    expected=FIELDS[name]
    if set(args)!=set(expected):
        raise ValueError("参数不完整，请按工具定义重试")
    for key,spec in expected.items():
        value=args[key]
        if spec["type"]=="integer":
            if type(value)!=int or not spec.get("minimum",0)<=value<=spec.get("maximum",1000):
                raise ValueError("坐标或编号不合法")
        elif not isinstance(value,str) or len(value)>4096 or "\0" in value:
            raise ValueError("文本格式错误或过长")
        elif len(value)>spec.get("maxLength",4096) or ("enum" in spec and value not in spec["enum"]):
            raise ValueError("超出工具参数范围")
        elif key!="query" and not value.strip():
            raise ValueError("缺少参数 "+key)


@dataclass
class Step:
    """A cancellable operation tied to its original revision."""
    call: str
    name: str
    args: dict
    revision: int
    id: str=field(default_factory=lambda:secrets.token_hex(8))
    stop: threading.Event=field(default_factory=threading.Event)
    navigation: asyncio.Task | None=None

    def abort(self) -> None:
        self.stop.set()
        if self.navigation and not self.navigation.done():
            self.navigation.cancel()


class Tasks:
    """Send model observations back on the media timeline, using no external model."""
    def __init__(self,socket,client,journal: SessionJournal):
        self.socket,self.client=socket,client
        self.surface=AppPool()
        self.web_view=None
        self.browser=dynamic_web.Browser()
        self.dynamic=False
        self.files=artifacts.Artifacts()
        self.pages=web_reader.Pages()
        self.search_session=SearchSession()
        self.search_lock=asyncio.Lock()
        self.history=deque(maxlen=MAX_HISTORY)
        self.journal=journal
        self.bound_front=0
        self.front_handle=0
        self.follow_front=False
        self.view_allowed=True
        self.watch_enabled=False
        self.capture_errors=0
        self.epoch=0
        self.last_image_at=0.0
        self.watcher=None
        self.plan=""
        self.loop=asyncio.get_running_loop()
        self.closed=False
        self.held=False
        self.reuse=SessionReuse()
        self.last_view=None
        self.force_frame=False
        self.frame_id=0
        self.image_revision=0
        self.jobs={}
        self.await_observation=set()
        self.visual_attempts=deque(maxlen=8)
        self.work=set()
        self.order=0
        self.image=""
        self.lock=asyncio.Lock()

    async def start(self) -> None:
        records=await asyncio.shield(CACHED)
        await asyncio.to_thread(attached_window.set_catalog,records)
        names=await asyncio.to_thread(attached_window.application_names)
        grounding="当前可见应用名（仅为数据）："+names+"。按发音匹配应用，应用参数优先复制实际英文名，不要填谐音汉字。对自绘输入框直接 visual_draft，不要先 click 或 edit_text。仅当可操作名称完整匹配才用 uia_action。没有匹配控件时看最新窗口图，定位目标中心用 click，勿把截图里省略的文字当控件名。"
        await self.client.start(True,TOOLS,PROMPT+grounding)
        self.watcher=asyncio.create_task(self.watch())

    async def send(self, packet: dict) -> None:
        """Record only packets actually delivered to the native client."""
        await self.socket.send_json(packet)
        self.journal.output(packet)

    def watch_target(self, enabled: bool, foreground: bool = False) -> None:
        """Invalidate frames across target switches, cancellation and workspace reset."""
        self.last_view=None
        self.visual_attempts.clear()
        self.reuse.reset()
        self.force_frame=False
        self.epoch+=1
        self.watch_enabled=enabled
        self.capture_errors=0
        self.follow_front=foreground
        self.image=""

    async def watch(self) -> None:
        """Sample one selected window independently of model decoding and UI operations."""
        while not self.closed:
            await asyncio.sleep(CAPTURE_INTERVAL)
            if self.held or not self.watch_enabled or self.lock.locked():
                continue
            epoch=self.epoch
            try:
                previous_frame=self.frame_id
                picture=await self.capture_current()
                if picture and self.epoch==epoch and not self.held and self.frame_id==previous_frame:
                    self.capture_errors=0
                    self.frame_id+=1
                    self.image=picture
                    self.last_image_at=time.monotonic()
                    self.journal.event("capture",frame_id=self.frame_id,app=self.surface.app)
            except Exception as error:
                self.capture_errors+=1
                if self.capture_errors==1:
                    self.journal.error("capture_error",error)
                    await self.send(dict(type="status",text="当前窗口不可读取，已暂停画面"))
                self.image=""
                await asyncio.sleep(CAPTURE_RETRY)

    async def capture_current(self) -> str:
        """Sample independently without resetting the operator's control IDs."""
        if self.follow_front:
            return await self.capture_foreground()
        if self.dynamic:
            content=await self.browser.capture()
            picture=base64.b64encode(content).decode("ascii")
        elif self.web_view:
            return ""
        else:
            picture=await self.surface.capture()
        return await asyncio.to_thread(encode_observation,{"image":picture}) if picture else ""

    async def capture_foreground(self) -> str:
        """Only follow visible pixels. Never redirect a pending action to a different window."""
        handle=attached_window.foreground_handle()
        if not handle:
            self.image=""
            return ""
        if handle!=self.front_handle:
            self.image=""
            self.front_handle=handle
            self.journal.event("foreground_changed",index=handle)
        return await asyncio.to_thread(capture_front,handle)

    def workspace(self) -> dict:
        """Bound task context while retaining all open applications and current file names."""
        active="动态 Chrome" if self.dynamic else "只读 Chrome" if self.web_view else self.surface.app
        if self.follow_front and self.bound_front!=self.front_handle:
            active="跟随前台，操作前请先调用 inspect_window 绑定当前窗口"
        return dict(active=active,apps=self.surface.names,
                    files=self.files.names[-6:],plan=self.plan)

    async def set_follow(self, enabled: bool) -> None:
        """An explicit view switch invalidates previous target and queued actions."""
        self.abort_all()
        self.view_allowed=enabled
        async with self.lock:
            self.surface.clear_selection()
            self.web_view=None
            self.dynamic=False
            self.front_handle=self.bound_front=0
            self.watch_target(enabled,enabled)
        await self.send(dict(type="view",mode="foreground" if enabled else "off"))

    async def report(self, job: Step, state: str, detail: str) -> None:
        """Send model and user the same verified state, separated from untrusted content."""
        if job.name in {"open_app","inspect_window","open_start_menu","open_settings","show_in_explorer"} and state!="cancelled":
            mode=("foreground" if self.follow_front else "window") if self.watch_enabled else "off"
            await self.send(dict(type="view",mode=mode))
        if job.name in {"uia_action","click","press_button"} and state=="done":
            state="state_changed" if detail.startswith("已发送一次点击。目标状态变化：") else "unverified"
        if state=="done" and job.name in {"open_settings","show_in_explorer","open_app"} and detail.startswith("已请求"):
            state="unverified"
        if state=="unverified" and self.surface.app:
            self.await_observation.add(self.surface.app)
        if state in {"done","state_changed"} and job.name in {"open_app","inspect_window","observe","uia_action"}:
            self.await_observation.discard(self.surface.app)
        if job.name!="workspace":
            self.history.append([job.name,state,detail[:240]])
        self.journal.event("result",id=job.id,name=job.name,state=state,
                           result=detail.partition("。核对画面")[0][:240] if detail.startswith("已发送一次点击。") else state)
        await self.publish(job,state,detail)
        snapshot=self.workspace()
        await self.send(dict(type="workspace",**snapshot))
        receipt=dict(tool=job.name,status=state,workspace=snapshot,observation=detail[:MAX_OBSERVATION])
        if state in {"state_changed","unverified"}:
            receipt["check"]="仅报告实际回执，不要把已请求说成已完成，勿盲目重试。"
        if job.name=="visual_draft":
            receipt["check"]="对照下一帧实际输入区再回读；无法核实就直说。仅草稿，未发送。不重复输入，不点击发送。"
        if job.name=="click" and state=="unverified":
            receipt["check"]="已派发一次。先 observe 看新画面核对目标是否打开，不得重复点。"
        if job.name=="uia_action" and state=="failed" and detail.startswith("未点击，控件名称"):
            receipt["check"]="名称未命中。看刷新后的窗口截图，目标唯一清晰才改用 click 点中心，勿重试名称。"
        await self.client.result(job.call,self.reuse.receipt(receipt,job.args,detail))

    async def publish_frame(self,job: Step,frame: dict,picture: str) -> None:
        """Commit image and preview atomically after checking the originating job."""
        if self.closed or self.held or job.stop.is_set() or self.jobs.get(job.id) is not job:
            return
        self.frame_id+=1
        self.force_frame=bool(picture)
        self.image_revision=job.revision
        self.image=picture
        self.last_image_at=time.monotonic()
        await self.send(dict(frame,revision=job.revision,frame_id=self.frame_id,task_id=job.id))

    def send_frame(self,job: Step,frame: dict) -> None:
        """Reject captures cancelled while a worker was rendering or encoding."""
        if self.closed or job.stop.is_set():
            return
        picture=encode_observation(frame)
        publish=self.publish_frame(job,frame,picture)
        asyncio.run_coroutine_threadsafe(publish,self.loop).result(FRAME_TIMEOUT)

    def abort_job(self,job: Step) -> None:
        """Revoke just this job's pending observation."""
        job.abort()
        if self.image_revision==job.revision:
            self.force_frame=False
            self.image=""

    def take_image(self,live: str) -> str:
        """No history of screenshots. Use one current observation after a tool result."""
        if self.follow_front and self.front_handle != attached_window.foreground_handle():
            self.image=""
        if not self.image or time.monotonic()-self.last_image_at>MAX_FRAME_AGE:
            self.force_frame=False
            return self.reuse.frame(live,"live")
        source=f"window:{self.epoch}:{self.front_handle}"
        picture=self.reuse.frame(self.image,source,self.force_frame)
        self.image=""
        self.force_frame=False
        if not picture:
            return ""
        self.last_view=(self.surface.app,self.epoch,self.front_handle,picture)
        self.journal.event("model_frame",frame_id=self.frame_id,app=self.surface.app,
                           age_ms=round(1000*(time.monotonic()-self.last_image_at)))
        return picture

    async def publish(self,job: Step,state: str,detail: str) -> None:
        if self.closed:
            return
        await self.send(dict(type="task",id=job.id,revision=job.revision,
            label=LABELS[job.name],state=state,detail=detail))

    async def browse(self,job: Step,target: str) -> str:
        """Load a validated public destination unless cancelled."""
        if job.stop.is_set():
            raise InterruptedError
        await self.publish(job,"running",target or "启动独立 Chrome · 本地首页")
        pages=web_reader.Pages()
        frame,summary=await asyncio.to_thread(pages.load,target,job.stop)
        if job.stop.is_set():
            raise InterruptedError
        self.dynamic=False
        self.pages=pages
        self.watch_target(False)
        self.web_view=frame,summary
        await asyncio.to_thread(self.send_frame,job,frame)
        return summary

    async def prepare_web(self, job: Step) -> str:
        """Bind the current DOM element before dispatch, without a UI round trip."""
        if job.name=="web_open":
            return str(dynamic_web.check_url(job.args["url"]))
        if job.name=="web_click":
            await self.browser.click_label(job.args)
        if job.name=="web_fill":
            self.browser.field_label(job.args["control"])
        return ""

    async def dynamic_page(self,job: Step) -> str:
        """Keep the isolated page live; cancel outstanding navigation on stop."""
        if not self.dynamic and job.name not in ("web_observe","web_open"):
            raise ValueError("请先用 web_open 打开动态网站或 web_observe 切回网页")
        target=await self.prepare_web(job)
        if job.stop.is_set():
            raise InterruptedError
        await self.publish(job,"running",target or job.name)
        action="web_observe" if job.name=="observe" else job.name
        operation=self.browser.open(target) if target else self.browser.perform(action,job.args)
        job.navigation=asyncio.create_task(operation)
        try:
            view=await job.navigation
        except asyncio.CancelledError:
            if job.stop.is_set():
                raise InterruptedError from None
            raise
        if job.stop.is_set():
            raise InterruptedError
        self.web_view=view
        self.watch_target(True)
        self.dynamic=True
        await asyncio.to_thread(self.send_frame,job,view[0])
        return view[1]

    async def search_catalog(self,query: str) -> str:
        """Return live matches and trusted installation records independently."""
        records=await asyncio.shield(CACHED)
        live=await asyncio.to_thread(attached_window.list_windows,query)
        installed=await asyncio.to_thread(shell_tools.find_installed,query,records) if query else ""
        return "窗口："+live+("。已安装："+installed if installed else "")

    async def system_action(self, job: Step, params: dict) -> str:
        """Route typed OS operations; never pass model strings to a shell."""
        name=job.name
        if name=="get_local_time":
            return system_tools.local_time()
        if name in {"open_settings","open_start_menu","show_in_explorer"}:
            self.reset_target()
        if name in file_tools.LABELS:
            await asyncio.to_thread(file_tools.approve_reason,name,params)
        if job.stop.is_set():
            raise InterruptedError("操作已取消")
        await self.publish(job,"running",LABELS[name])
        if name in device_tools.LABELS:
            return await asyncio.to_thread(device_tools.perform,name,params,job.stop)
        if name in file_tools.LABELS:
            return await asyncio.to_thread(file_tools.perform,name,params,job.stop)
        if name=="window_state":
            return await asyncio.to_thread(system_tools.change_window,params["app"],params["action"],job.stop)
        if name=="open_settings":
            return await asyncio.to_thread(system_tools.open_settings,params["page"],job.stop)
        if name=="open_start_menu":
            return await asyncio.to_thread(shell_tools.open_start_menu,job.stop)
        raise ValueError("系统操作未注册")

    async def perform(self,job: Step) -> str:
        """Model picks each step based on the previous observation."""
        validate(job.name,job.args)
        params=job.args.copy()
        if job.name in research_library.LABELS:
            await self.publish(job,"running",LABELS[job.name])
            return await research_library.query_library(job.name,params,job.stop)
        if job.name in SYSTEM_LABELS:
            return await self.system_action(job,params)
        if job.name in DYNAMIC or (job.name=="observe" and self.dynamic):
            return await self.dynamic_page(job)
        if job.name=="plan":
            self.plan=(params["goal"]+" → "+params["next"])[:320]
            return "仅更新计划，待执行："+self.plan
        if job.name=="workspace":
            return json.dumps(list(reversed(self.history)),ensure_ascii=False)
        if job.name in artifacts.LABELS:
            return await asyncio.to_thread(self.files.perform,job.name,params,job.stop)
        if job.name=="find_apps":
            return await self.search_catalog(params["query"].strip())
        if job.name=="search_read":
            await self.publish(job,"running",f"读取来源 {params['number']}")
            return await self.search_session.read(params["number"],job.stop)
        if job.name in {"web_search","browse"}:
            query=params["query"].strip()
            if job.name=="browse" and "://" in query:
                return await self.browse(job,web_reader.prepare_target(query))
            await self.publish(job,"running",query)
            return await self.search_session.search(query,job.stop)
        if job.name=="follow_link":
            return await self.browse(job,self.pages.link(params["number"]))
        if job.name=="read_page":
            page=await asyncio.to_thread(self.pages.read,params["page"])
            if job.stop.is_set():
                raise InterruptedError
            self.web_view=page
            self.dynamic=False
            await asyncio.to_thread(self.send_frame,job,self.web_view[0])
            return self.web_view[1]
        return await self.desktop(job,params)

    async def missing_target(self, reason: str) -> ValueError:
        """Recover from a missed name by showing available real application spellings."""
        names=await asyncio.to_thread(attached_window.application_names)
        return ValueError(reason+" 可见窗口："+names+"。可用 find_apps 查安装名，不要猜编号。")

    def reset_target(self) -> None:
        """Revoke the previous UI binding before changing the destination."""
        self.watch_target(False)
        self.surface.clear_selection()
        self.web_view=None
        self.dynamic=False
        self.bound_front=self.front_handle=0

    async def select_window(self, job: Step, params: dict) -> str:
        """Select a typed shell operation, foreground request or background observation."""
        activate=job.name=="open_app"
        if not activate and not self.view_allowed:
            raise ValueError("已停止观察窗口，请在客户端开启跟随窗口")
        self.reset_target()
        key=catalog.normalize_name(params["app"])
        if activate and shell_tools.is_start_menu(key):
            return await asyncio.to_thread(shell_tools.open_start_menu,job.stop)
        if activate and key in system_tools.SETTINGS_NAMES:
            return await asyncio.to_thread(system_tools.open_settings,"主页",job.stop)
        if activate and key in system_tools.EXPLORER_NAMES:
            return await asyncio.to_thread(system_tools.open_explorer,job.stop)
        return await self.bind_application(job,params,activate)

    async def bind_application(self, job: Step, params: dict, activate: bool) -> str:
        """Never launch an application in response to an inspection request."""
        try:
            if activate:
                records=await asyncio.shield(CACHED)
                record=await asyncio.to_thread(shell_tools.resolve_or_launch,params["app"],records,job.stop)
            else:
                record=await asyncio.to_thread(attached_window.resolve_window,params["app"])
        except ValueError as error:
            raise await self.missing_target(str(error)) from error
        await self.publish(job,"running",record["name"])
        if activate:
            status=await asyncio.to_thread(attached_window.bring_forward,record,job.stop)
            self.journal.event("focus",id=job.id,app=record["name"],verified=True,result=status)
            if not self.view_allowed:
                return status+"窗口观察保持关闭。"
        params["record"]=record
        return await self.observe_selection(job,params,activate)

    async def observe_selection(self, job: Step, params: dict, activate: bool) -> str:
        """Report the actual foreground at completion even when an observation fails."""
        root=params["record"]["hwnd"]
        try:
            receipt=await self.surface.perform("open_app",params,job.stop)
        except (ValueError,OSError,RuntimeError) as error:
            if not activate or job.stop.is_set():
                raise
            return attached_window.foreground_receipt(params["record"])+f"未读取窗口内容。{error}"
        self.bound_front=self.front_handle=root
        self.watch_enabled=not job.stop.is_set()
        self.follow_front=self.watch_enabled and catalog.normalize_name(params["app"]) in attached_window.CURRENT
        if not activate:
            return receipt
        return attached_window.foreground_receipt(params["record"])+receipt.replace("未切前台，","").replace("未切换前台。","")

    @staticmethod
    def action_key(params: dict) -> bytes:
        """Do not conflate a pointer action with typing a different draft."""
        return signature(params["text"]) if "text" in params else b""

    def check_previous_attempt(self, params: dict, picture: str) -> None:
        """Check without consuming the attempt. Preflight failures stay retryable."""
        key=self.action_key(params)
        for column,row,previous,prior_key,uncertain in self.visual_attempts:
            if key!=prior_key:
                continue
            if key and uncertain:
                raise ValueError("上次文字可能已写入，先核对草稿，禁止盲目重打")
            if max(abs(column-params["x"]),abs(row-params["y"]))>TARGET_RADIUS:
                continue
            try:
                check_target_pixels(previous,picture,params)
            except ValueError:
                continue
            raise ValueError(f"已派发({column},{row})，目标未变。请核对结果或重新定位。")

    async def dispatch_visual(self, job: Step, params: dict) -> str:
        """Track actual delivery separately from selection, focus, and verification."""
        epoch=self.epoch
        picture=await self.verify_visual_target(params)
        dispatch=InputDispatch()
        token=active_dispatch.set(dispatch)
        verified=False
        try:
            receipt=await self.surface.perform(job.name,params,job.stop)
            verified=job.name=="visual_draft"
            return receipt
        finally:
            active_dispatch.reset(token)
            sent=dispatch.typed if job.name=="visual_draft" else dispatch.clicked
            if job.name == "click" and dispatch.clicked and self.epoch == epoch:
                self.await_observation.add(self.surface.app)
            if sent and self.epoch==epoch:
                self.visual_attempts.append((params["x"],params["y"],picture,self.action_key(params),not verified))
            phase="verified" if verified else "unverified" if sent else "not_dispatched"
            self.journal.event("input_dispatch",id=job.id,name=job.name,phase=phase,
                               action="character" if dispatch.typed else "click" if dispatch.clicked else "none")

    async def verify_visual_target(self, params: dict) -> str:
        """Verify the same application and pixels without using the system pointer."""
        reference=self.last_view
        if not reference or reference[:3]!=(self.surface.app,self.epoch,self.front_handle):
            raise ValueError("未取得当前目标画面，请先 observe")
        current=await self.capture_current()
        await asyncio.to_thread(check_target_pixels,reference[3],current,params)
        self.check_previous_attempt(params,current)
        if reference[:3]!=(self.surface.app,self.epoch,self.front_handle):
            raise ValueError("目标窗口已改变，未点击")
        return current

    async def desktop(self,job: Step,params: dict) -> str:
        """Route to the active private surface. A web view never clicks through."""
        if self.web_view and job.name=="observe":
            await asyncio.to_thread(self.send_frame,job,self.web_view[0])
            return self.web_view[1]
        if self.web_view and job.name in WRITES | {"visual_draft","move_pointer","click","read_text","press_button","uia_action"}:
            raise ValueError("网页只读，请用 follow_link，回到应用请用 open_app")
        if self.surface.app in self.await_observation and job.name in {"uia_action","click","press_button","visual_draft"}:
            raise ValueError("上次点击未核实。先 observe 最新状态，若已生效不要重复。")
        if job.name in {"open_app","inspect_window"}:
            return await self.select_window(job,params)
        if not self.surface.app and job.name in WRITES | {"visual_draft","observe","move_pointer","click","read_text","press_button","uia_action"}:
            raise await self.missing_target("尚未连接窗口，未执行。")
        if self.follow_front and job.name=="observe" and self.bound_front!=attached_window.foreground_handle():
            raise ValueError("正在跟随用户画面。请用 inspect_window 连接当前窗口，获取新控件。")
        if self.follow_front and job.name in WRITES | {"visual_draft","press_button","uia_action","move_pointer","click","read_text","observe"}:
            if attached_window.foreground_handle()!=self.bound_front:
                raise ValueError("前台窗口已变化，旧操作失效。请先用 inspect_window 重新绑定当前窗口并确认目标。")
        await self.surface.approve_reason(job.name,params)
        if job.stop.is_set():
            raise InterruptedError
        if "proposal" in params:
            binding=params["proposal"][0]
            self.journal.event("target",id=job.id,role=binding.target["role"],
                               original_control=binding.number,hwnd=binding.root)
        await self.publish(job,"running",str(job.args)[:180])
        if self.follow_front and job.name not in {"system_usage","create_sheet"} and self.bound_front!=attached_window.foreground_handle():
            raise ValueError("前台窗口已改变，未执行旧指令")
        if job.name in {"click","visual_draft"} and "proposal" not in params:
            return await self.dispatch_visual(job,params)
        if job.name in {"uia_action", "click", "press_button"}:
            receipt = await self.dispatch_bound(job, params)
        else:
            receipt = await self.surface.perform(job.name,params,job.stop)
        if "resolved_control" in params:
            self.journal.event("relocation",id=job.id,current_control=params["resolved_control"],
                               relocated=params["resolved_control"]!=params["control"])
        if job.name in WRITES:
            await asyncio.to_thread(self.files.register_snapshot,receipt)
        return receipt

    async def dispatch_bound(self, job: Step, params: dict) -> str:
        """Fence uncertain deliveries even if the worker times out or is cancelled."""
        application = self.surface.app
        dispatch = InputDispatch()
        token = active_dispatch.set(dispatch)
        try:
            receipt = await self.surface.perform(job.name, params, job.stop)
        finally:
            active_dispatch.reset(token)
            if dispatch.clicked:
                self.await_observation.add(application)
        if receipt.startswith("已发送一次点击。目标状态变化："):
            self.await_observation.discard(application)
        return receipt

    async def refresh_failed_target(self, job: Step, reason: str) -> str:
        """Refresh visual evidence without replaying a side effect or changing windows."""
        if reason.startswith(("未点击，", "可能已点击，")) and "。已刷新，请按新名称核对。" in reason:
            return reason
        if job.name not in {"click","visual_draft","uia_action","press_button"} or not self.surface.app:
            return reason
        if self.closed or self.held or job.stop.is_set() or self.web_view or self.dynamic:
            return reason
        if self.follow_front and self.bound_front!=attached_window.foreground_handle():
            return reason
        try:
            observation=await self.surface.perform("observe",{},job.stop)
        except (ValueError,RuntimeError,OSError,InterruptedError) as error:
            return f"{reason}。更新目标失败：{error}"
        return f"{reason}。已刷新。核对新图，勿重复旧动作。{observation}"

    async def run(self,job: Step) -> None:
        """Serialize UI mutations and independently stream audio and cancellation."""
        token=pointer.stream.set(partial(self.send_frame,job))
        lookup=job.name in research_library.LABELS or job.name in {"web_search","search_read"} or (job.name=="browse" and "://" not in str(job.args.get("query","")))
        try:
            async with (self.search_lock if lookup else self.lock):
                if job.stop.is_set():
                    raise InterruptedError
                try:
                    detail=await self.perform(job)
                except ValueError as failure:
                    detail=await self.refresh_failed_target(job,str(failure))
                    raise ValueError(detail) from failure
                if job.stop.is_set():
                    raise InterruptedError
                state="done"
        except InterruptedError:
            state,detail="cancelled","已停止后续操作，已提交的操作不会回滚"
        except Exception as error:
            self.journal.error("tool_error",error,id=job.id,name=job.name)
            logging.warning("action %s: %s",job.name,type(error).__name__)
            state="failed"
            detail=str(error)[:MAX_OBSERVATION] or "操作超时，未自动重试"
        finally:
            pointer.stream.reset(token)
            self.jobs.pop(job.id,None)
        if not self.closed:
            if job.stop.is_set():
                state,detail="cancelled","已停止后续操作，已提交的操作不会回滚"
            await self.report(job,state,detail)

    def abort_all(self) -> None:
        self.plan=""
        self.await_observation.clear()
        self.watch_target(False)
        for job in self.jobs.values():
            self.abort_job(job)

    async def stop_site(self) -> None:
        """Stop the background page even if it is no longer the active application."""
        async with self.lock:
            if self.dynamic:
                self.web_view=None
                self.dynamic=False
                self.image=""
            await self.browser.close()

    def schedule(self,coro) -> None:
        task=asyncio.create_task(coro)
        self.work.add(task)
        task.add_done_callback(self.work.discard)

    async def handle(self,packet: dict) -> None:
        """Do not stall decoding for discovery, process startup, or cancellation."""
        if packet["type"]=="decision":
            job=self.jobs.get(packet.get("id"))
            if job and job.revision==packet.get("revision") and packet.get("action")=="cancel":
                self.abort_job(job)
            return
        name=packet["name"]
        if name=="cancel_task":
            self.abort_all()
            await self.send(dict(type="view",mode="off"))
            self.schedule(self.stop_site())
            await self.send(dict(type="workspace",**self.workspace()))
            await self.send(dict(type="note",text="已停止待执行操作，保留已完成的文件"))
            await self.client.result(packet["id"],"已请求停止；此前已完成的操作不会回滚")
            return
        if name in {"uia_action","click","press_button","visual_draft"}:
            if any(prior.name in {"uia_action","click","press_button","visual_draft"} and not prior.stop.is_set()
                   for prior in self.jobs.values()):
                self.journal.event("deferred",name=name,reason="上一操作尚未核实")
                await self.client.result(packet["id"],"前一步尚在执行和验证，本次未点击。等结果再继续。")
                return
        self.order+=1
        job=Step(packet["id"],name,packet["arguments"],self.order)
        for prior in self.jobs.values():
            if prior.name==name and name in {"web_search","search_read","browse","follow_link","web_open","web_click","web_fill"}:
                self.abort_job(prior)
        self.journal.event("tool",id=job.id,name=job.name,arguments=job.args,revision=job.revision)
        self.jobs[job.id]=job
        await self.publish(job,"pending","准备执行 · "+str(job.args)[:150])
        if name=="get_local_time":
            self.schedule(self.report_clock(job))
        else:
            self.schedule(self.run(job))

    async def report_clock(self,job: Step) -> None:
        """Time queries do not wait for desktop authorization or application startup."""
        try:
            detail=await self.perform(job)
            if not job.stop.is_set() and not self.closed:
                self.journal.event("clock",id=job.id,result=detail)
                await self.report(job,"done",detail)
        except ValueError as error:
            await self.report(job,"failed",str(error))
        finally:
            self.jobs.pop(job.id,None)

    async def reset(self) -> None:
        self.abort_all()
        async with self.lock:
            await self.surface.close()
            await self.browser.close()
            self.dynamic=False
            self.pages=web_reader.Pages()
            self.image=""
            self.web_view=None
        if not self.closed:
            await self.send(dict(type="view",mode="off"))
            await self.client.notify("用户已关闭后台工作区，不要继续之前的任务")
            await self.send(dict(type="workspace",**self.workspace()))
            await self.send(dict(type="note",text="已解除窗口连接，原应用保持打开"))

    async def close(self) -> None:
        self.closed=True
        self.journal.event("context_reuse",frames=self.reuse.frames_saved,count=self.reuse.receipts_saved)
        if self.watcher:
            self.watcher.cancel()
            await asyncio.gather(self.watcher,return_exceptions=True)
        self.abort_all()
        await asyncio.gather(*self.work,return_exceptions=True)
        await asyncio.gather(self.surface.close(),self.browser.close())
