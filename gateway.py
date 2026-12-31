"""Local-only duplex relay. O(frame bytes) processing with bounded websocket buffers."""
import asyncio
import json
import logging
from pathlib import Path

from aiohttp import web, WSMsgType
from backend.omni_client import OmniClient
from backend.actions import preload, resources, Tasks
from backend.session_journal import SessionJournal
from backend.system_tools import local_time
from research_service import start_research
from collections.abc import AsyncIterator

PORT = 8797
HOST = "127.0.0.1"
ORIGIN = f"http://{HOST}:{PORT}"
INDEX = Path(__file__).parent / "ui" / "index.html"
SESSION = asyncio.Lock()
MAX_FRAME = 2 << 20


async def home(request: web.Request) -> web.StreamResponse:
    """Return only the local interface, with no cloud resources."""
    return web.FileResponse(INDEX, headers={
        "Cache-Control": "no-store", "X-Frame-Options": "DENY",
        "Permissions-Policy": "camera=(self), microphone=(self)",
        "Content-Security-Policy": "default-src 'self'; script-src 'self' 'unsafe-inline' blob:; "
        "style-src 'self' 'unsafe-inline'; media-src 'self' blob:; worker-src blob:; "
        "connect-src 'self' ws://127.0.0.1:8797; img-src 'self' data: blob:",
    })


async def handle_interrupt(frame: dict,client: OmniClient,jobs: Tasks) -> None:
    """Stop stale playback on speech. Explicit stop also aborts pending jobs."""
    cancel=frame["type"]=="interrupt"
    client.interrupt(cancel)
    if cancel:
        jobs.abort_all()
        jobs.held = frame.get("hold") is True
        jobs.schedule(jobs.stop_site())
        await jobs.send(dict(type="note",text="已叫停，已提交的操作不回滚"))
        await jobs.send(dict(type="view",mode="off"))
        await jobs.send({"type":"interrupted"})
        await client.notify("用户按下停止键。立即终止之前的任务，不续做，不重试。")
    else:
        await jobs.send({"type":"barged"})
        logging.info("barge dispatch_ms=%s",int(frame.get("dispatch",0)))


async def collect_media(socket: web.WebSocketResponse, client: OmniClient, jobs: Tasks) -> None:
    """Keep listening to one-second samples while the engine speaks."""
    async for packet in socket:
        if packet.type != WSMsgType.TEXT:
            break
        frame = json.loads(packet.data)
        jobs.journal.input(frame)
        if frame["type"]=="follow_window":
            await jobs.set_follow(frame.get("enabled") is True)
            continue
        if frame["type"]=="playback":
            if all(type(frame.get(k))==int for k in ("buffer_ms","target_ms","underruns")):
                logging.info("playback buffer=%d target=%d gaps=%d",frame["buffer_ms"],frame["target_ms"],frame["underruns"])
            continue
        if frame["type"]=="reset_workspace":
            client.interrupt(True)
            jobs.abort_all()
            jobs.schedule(jobs.reset())
            continue
        if frame["type"]=="resume":
            jobs.held=False
            continue
        if frame["type"]=="command":
            text=frame.get("text","")
            if isinstance(text,str) and 0<len(text.strip())<=1000:
                jobs.held=False
                await client.notify(f"本机时间 {local_time()}。用户本人在聊天框输入："+text.strip())
            continue
        if frame["type"] in ("barge","interrupt"):
            await handle_interrupt(frame,client,jobs)
            continue
        if frame["type"] == "decision" and frame.get("action") in ("cancel","confirm"):
            await jobs.handle(frame)
            continue
        if frame["type"] != "chunk":
            break
        if jobs.held:
            continue
        events = await client.chunk(frame["audio"], jobs.take_image(frame.get("image","")))
        for event in events:
            await jobs.send(event)


async def emit_replies(socket: web.WebSocketResponse, client: OmniClient, jobs: Tasks) -> None:
    """Stream model replies without waiting for another input frame."""
    async for event in client.events():
        if event["type"]=="superseded" or (jobs.held and event["type"]=="tool"):
            await client.result(event["id"],"用户已叫停，过期操作未执行，不要重试。")
        elif jobs.held and event["type"]!="error":
            continue
        elif event["type"]=="invalid":
            await jobs.send(dict(type="note",text="模型的工具参数无效，未执行。"))
            if event["retry"]:
                await client.notify("上次工具格式不合法，没有执行。仅当用户仍要求继续时，核对参数后重新规划一次。")
        elif event["type"] == "tool":
            await jobs.handle(event)
        else:
            await jobs.send(event)


async def relay(socket: web.WebSocketResponse, client: OmniClient, jobs: Tasks) -> None:
    """Cancel both directions together when either side closes."""
    tasks = [asyncio.create_task(operation(socket, client, jobs))
             for operation in (collect_media, emit_replies)]
    try:
        done, _ = await asyncio.wait(tasks, return_when=asyncio.FIRST_COMPLETED)
        for task in done:
            task.result()
    finally:
        for task in tasks:
            task.cancel()
        await asyncio.gather(*tasks, return_exceptions=True)


async def converse(socket: web.WebSocketResponse) -> None:
    """Keep visual processing ready for toggling the camera mid-call."""
    client = OmniClient()
    jobs = None
    journal = None
    try:
        packet = await socket.receive_json(timeout=12)
        if packet.get("type") != "start":
            raise ValueError("请先开始通话")
        await socket.send_json({"type": "status", "text": "正在连接全双工引擎，首次加载请稍候…"})
        journal = SessionJournal(audio=packet.get("log_audio"))
        jobs = Tasks(socket,client,journal)
        await jobs.start()
        await jobs.send({"type": "ready", "interrupt_ack": True, "record_audio":journal.audio})
        if packet.get("follow_window") is True:
            await jobs.set_follow(True)
        await relay(socket, client, jobs)
    except (ConnectionError, OSError, RuntimeError, ValueError, KeyError, TypeError, asyncio.TimeoutError) as error:
        if journal:
            journal.error("session_error",error)
        logging.warning("Session failed: %s", type(error).__name__)
        if not socket.closed:
            await socket.send_json({"type": "error", "text": f"本地引擎连接中断，请检查引擎。{type(error).__name__}"})
    finally:
        try:
            if jobs:
                await jobs.close()
        finally:
            if journal:
                await asyncio.to_thread(journal.close)
            await client.close()


async def live(request: web.Request) -> web.WebSocketResponse:
    """Reject other origins and prevent two clients from sharing a private session."""
    if request.headers.get("Origin") != ORIGIN or request.host != f"{HOST}:{PORT}":
        raise web.HTTPForbidden()
    socket = web.WebSocketResponse(max_msg_size=MAX_FRAME, compress=False)
    await socket.prepare(request)
    if SESSION.locked():
        await socket.send_json({"type": "error", "text": "已有通话，请先在其他页面结束。"})
    else:
        async with SESSION:
            await converse(socket)
    await socket.close()
    return socket


async def research_lifetime(application: web.Application) -> AsyncIterator[None]:
    """Start the library without delaying voice connections, retaining the task."""
    pending=asyncio.create_task(start_research())
    try:
        yield
    finally:
        await pending


if __name__ == "__main__":
    logging.basicConfig(filename="performance.log", level=logging.INFO, format="%(asctime)s %(message)s")
    application = web.Application()
    application.cleanup_ctx.append(research_lifetime)
    application.on_startup.append(preload)
    application.router.add_get('/resources',resources)
    application.add_routes([web.get("/", home), web.get("/live", live)])
    web.run_app(application, host=HOST, port=PORT, access_log=None)
