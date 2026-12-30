"""Disposable dynamic Chrome. O(document + pixels) per observation, bounded network per visit."""
import asyncio
import base64
import re
import socket

from aiohttp import ClientError, ClientSession, ClientTimeout, DummyCookieJar, TCPConnector
from playwright.async_api import ElementHandle, Error, Page, Route, async_playwright
from yarl import URL

from operations import schema
from web_reader import (CHROME, LIMIT, MAX_EXCERPT, READ_VIEWPORT, Observation, PAGE_OVERLAP, PublicResolver,
                        SCREENSHOT_TIMEOUT, TIMEOUT, VIEWPORT, validate_destination)

SCALE = 1000
MAX_INPUT = 300
MAX_REQUESTS = 160
MAX_FIELDS = 24
UNIT = dict(type="integer", minimum=0, maximum=SCALE)
POINT = dict(x=UNIT, y=UNIT)
LABELS = dict(web_move="移动网页指针", web_click="点击网页", web_scroll="滚动网页",
              web_observe="观察动态网页", web_fill="填写公开内容")
TOOLS = [
    schema("web_move", "动态网页内移动指针，左上0,0，右下1000,1000。", POINT),
    schema("web_click", "确认后点击动态网页坐标，说明目的。", dict(**POINT, purpose=dict(type="string"))),
    schema("web_scroll", "动态网页上下滚动一屏。", dict(direction=dict(type="string", enum=["up","down"]))),
    schema("web_observe", "刷新动态网页截图和可填写编号。", {}),
    schema("web_fill", "确认后填写最新编号的公开文本，禁止任何敏感信息。",
           dict(control=dict(type="integer", minimum=1), text=dict(type="string", maxLength=MAX_INPUT))),
]
POLICY = ("sandbox allow-scripts allow-same-origin; default-src 'self'; script-src 'self' 'unsafe-inline'; "
          "style-src 'self' 'unsafe-inline'; img-src 'self' data:; frame-src 'none'; object-src 'none'; "
          "worker-src 'none'; form-action 'none'; base-uri 'self'")
RESOURCES = {"document", "stylesheet", "script", "image", "font", "xhr", "fetch"}
FLAGS = ["--disable-background-networking", "--host-resolver-rules=MAP * ~NOTFOUND",
         "--proxy-server=http://127.0.0.1:0", "--proxy-bypass-list=<-loopback>",
         "--force-webrtc-ip-handling-policy=disable_non_proxied_udp"]
SENSITIVE = re.compile(r"password|passwd|token|secret|api.?key|bearer|密码|口令|验证码|密钥|私钥|\d{6,}", re.I)


def check_url(target: str) -> URL:
    """Require an unambiguous HTTPS host, without credentials."""
    address = URL(validate_destination(target))
    if address.raw_user is not None or address.raw_password is not None or not address.is_default_port():
        raise ValueError("仅允许不带凭证的公开 HTTPS 地址")
    return address


async def read_resource(client: ClientSession, address: URL) -> tuple[dict, bytes]:
    """Fetch without browser headers, redirects or cookies. Preserve server CSP."""
    async with client.get(address, allow_redirects=False) as response:
        if response.status != 200 or "attachment" in response.headers.get("Content-Disposition","").lower():
            raise ValueError("网站拒绝访问、跳转或请求下载")
        headers = {"content-type": response.headers.get("Content-Type", "application/octet-stream")}
        policies = response.headers.getall("Content-Security-Policy", [])
        headers["content-security-policy"] = ", ".join([*policies, POLICY])
        content = bytearray()
        async for block in response.content.iter_chunked(65536):
            content.extend(block)
            if len(content) > LIMIT:
                raise ValueError("资源超过 4 MiB")
        return headers, bytes(content)


class Site:
    """Mediate requests on the approved origin only. Chrome itself stays offline."""

    def __init__(self, target: str) -> None:
        """Create a cookie-free relay restricted to public IPv4."""
        self.origin = check_url(target).origin()
        connector = TCPConnector(resolver=PublicResolver(), family=socket.AF_INET, limit=6)
        self.client = ClientSession(connector=connector, cookie_jar=DummyCookieJar(),
                                    timeout=ClientTimeout(total=TIMEOUT))
        self.remaining = MAX_REQUESTS
        self.blocked = 0

    async def serve(self, route: Route, page: Page) -> None:
        """Fulfill allowed reads locally with no browser network fallback."""
        request = route.request
        try:
            address = check_url(request.url)
            if request.method != "GET" or request.resource_type not in RESOURCES:
                raise ValueError("禁止提交")
            if request.frame != page.main_frame or address.origin() != self.origin or self.remaining <= 0:
                raise ValueError("超出授权范围")
            self.remaining -= 1
            headers, body = await read_resource(self.client, address)
            if request.resource_type == "document" and headers["content-type"].split(";")[0] not in ("text/html","text/plain"):
                raise ValueError("仅支持文本网页")
            await route.fulfill(status=200, headers=headers, body=body)
        except (ClientError, ValueError, OSError, asyncio.TimeoutError, Error):
            self.blocked += 1
            if not page.is_closed():
                await route.abort()


FIELD = r"""element => {
    if (!element.isConnected || !element.matches('input[type=search],input[type=text],input:not([type]),textarea')
        || element.matches(':disabled,[readonly],[hidden]') || element.closest('[inert],[aria-hidden=true]')) return '';
    const box = element.getBoundingClientRect();
    if (!element.checkVisibility({checkOpacity:true,checkVisibilityCSS:true}) ||
        document.elementFromPoint(box.x+box.width/2,box.y+box.height/2)!==element) return '';
    const label = (element.labels?.[0]?.innerText || element.getAttribute('aria-label') ||
                   element.placeholder || '').trim();
    const context = [label, element.id, element.name, element.placeholder, element.autocomplete,
                     element.inputMode, element.form?.action].join(' ');
    if (!label || label.length>80 || element.form?.querySelector('input[type=password]') ||
        /pass|pwd|user|mail|phone|tel|login|credential|auth|otp|secret|card|token|code|pin|address|billing|numeric|密码|口令|账号|帐号|姓名|用户|登录|注册|邮箱|手机|电话|验证|密钥|支付|银行|卡号|身份证|地址/i.test(context)) return '';
    return label;
}"""
WRITE = """(element,text) => {
    const prototype = element.tagName==='INPUT' ? HTMLInputElement.prototype : HTMLTextAreaElement.prototype;
    Object.getOwnPropertyDescriptor(prototype,'value').set.call(element,text);
    element.dispatchEvent(new Event('input',{bubbles:true}));
    return element.value===text;
}"""


HIT = """(element, point) => {
    if (!element.isConnected || document.elementFromPoint(...point)!==element) return null;
    const target = element.closest('button,a,input,textarea,select,label,[role]') || element;
    const control = target.control || target;
    if (control.matches('input[type=password],input[type=file],:disabled')) return null;
    const rectangle = target.getBoundingClientRect();
    const label = target.getAttribute('aria-label') || target.title || target.innerText ||
                  target.placeholder || target.alt || target.id || target.tagName;
    return [target.tagName, String(label).trim().slice(0,100), target.href || '',
            rectangle.x, rectangle.y, rectangle.width, rectangle.height, target.id, target.type];
}"""


def get_pixels(position: tuple[float,float]) -> tuple[int,int]:
    """Use identical CSS pixels for hit testing and Playwright mouse events."""
    return round(position[0]*(VIEWPORT["width"]-1)), round(position[1]*(VIEWPORT["height"]-1))


def get_position(arguments: dict) -> tuple[float, float]:
    """Validate both normalized viewport coordinates before any action."""
    values = arguments["x"], arguments["y"]
    if any(type(value) is not int or not 0 <= value <= SCALE for value in values):
        raise ValueError("坐标限 0 到 1000")
    return values[0] / SCALE, values[1] / SCALE


class Browser:
    """Own one disposable, non-persistent browser per workspace."""

    def __init__(self) -> None:
        """Start with no processes or external requests."""
        self.target = ""
        self._driver = self._browser = self._site = self._page = None
        self._fields: dict[int, tuple[str, ElementHandle]] = {}
        self._position = (0.5, 0.5)
        self._preview: tuple[ElementHandle, list, tuple[int,int], str] | None = None

    async def open(self, target: str) -> Observation:
        """Call only after approval for the entire origin and its GET resources."""
        address = check_url(target)
        await self.close()
        try:
            self._driver = await async_playwright().start()
            self._browser = await self._driver.chromium.launch(
                executable_path=str(CHROME), chromium_sandbox=True, headless=True, args=FLAGS)
            self._site = Site(target)
            self._page = await self._new_page(self._site)
            self.target = str(address)
            await self._page.goto(self.target, wait_until="domcontentloaded", timeout=TIMEOUT*SCALE)
            await self._move((0.5, 0.5))
            return await self.observe()
        except (Exception, asyncio.CancelledError):
            await self.close()
            raise

    async def _new_page(self, site: Site) -> Page:
        """Deny popups, background workers and downloads."""
        context = await self._browser.new_context(viewport=VIEWPORT, offline=True,
            service_workers="block", accept_downloads=False, java_script_enabled=True)
        page = await context.new_page()
        page.set_default_timeout(SCREENSHOT_TIMEOUT)
        context.on("page", lambda popup: popup.close())
        page.on("filechooser", lambda chooser: chooser.set_files([]))
        page.on("download", lambda download: download.cancel())

        async def intercept(route: Route) -> None:
            """Bind routes to this particular page and session."""
            await site.serve(route, page)

        await context.route("**/*", intercept)
        return page

    def _active_page(self) -> Page:
        """Refuse actions after navigation outside the approved origin."""
        if not self._page or self._page.is_closed() or check_url(self._page.url).origin() != self._site.origin:
            raise ValueError("请重新确认并打开动态网页")
        return self._page

    async def _update_fields(self, page: Page) -> None:
        """Retain handles only for eligible, visible inputs."""
        previous, self._fields = self._fields, {}
        for _, handle in previous.values():
            await handle.dispose()
        script = """limit => {
            const fields = [];
            for (const element of document.querySelectorAll('input,textarea')) {
                if ((""" + FIELD + """)(element)) fields.push(element);
                if (fields.length >= limit) break;
            }
            return fields;
        }"""
        group = await page.evaluate_handle(script, MAX_FIELDS)
        handles = await group.get_properties()
        await group.dispose()
        for candidate in handles.values():
            handle = candidate.as_element()
            if not handle:
                await candidate.dispose()
                continue
            label = await handle.evaluate(FIELD)
            if isinstance(label, str) and label and label.isprintable():
                self._fields[len(self._fields)+1] = (label, handle)
            else:
                await handle.dispose()

    def field_label(self, control: int) -> str:
        """Resolve the current label for the consent card."""
        if type(control) is not int or control not in self._fields:
            raise ValueError("请重新观察可填写的公开文本框")
        return self._fields[control][0]

    async def _fill(self, control: int, text: str) -> None:
        """Recheck the original node at write time, without typing into global focus."""
        label = self.field_label(control)
        if not isinstance(text, str) or not text.isprintable() or not 0 < len(text) <= MAX_INPUT or SENSITIVE.search(text):
            raise ValueError("仅允许简短的公开文本")
        handle = self._fields[control][1]
        script = "(element,args)=>("+FIELD+")(element)===args.label && ("+WRITE+")(element,args.text)"
        if not await handle.evaluate(script, dict(label=label, text=text)):
            raise ValueError("输入框已变化或无法核实填写结果，请重新观察")

    async def _move(self, position: tuple[float,float]) -> None:
        """Move the Playwright page mouse only."""
        page = self._active_page()
        await page.mouse.move(*get_pixels(position))
        self._position = position

    async def click_label(self, args: dict) -> str:
        """Record the exact hit node and its geometry for one approval."""
        page = self._active_page()
        pixels = get_pixels(get_position(args))
        if self._preview:
            await self._preview[0].dispose()
            self._preview = None
        candidate = await page.evaluate_handle("point=>document.elementFromPoint(...point)", pixels)
        handle = candidate.as_element()
        signature = await handle.evaluate(HIT, pixels) if handle else None
        if not handle or not isinstance(signature, list) or len(signature) != 9:
            await candidate.dispose()
            raise ValueError("无法确认点击目标")
        self._preview = handle, signature, pixels, page.url
        return " ".join(" ".join(map(str,signature[:3])).split())[:240]

    async def _click(self, position: tuple[float,float]) -> None:
        """Consume the preview and refuse changed targets, including hover replacements."""
        page = self._active_page()
        preview, self._preview = self._preview, None
        if not preview:
            raise ValueError("请先确认网页点击目标")
        handle, signature, pixels, address = preview
        try:
            if pixels != get_pixels(position) or address != page.url:
                raise ValueError("网页或点击坐标已变化")
            await self._move(position)
            if await handle.evaluate(HIT, pixels) != signature or page.url != address:
                raise ValueError("网页点击目标已变化，请重新观察")
            await page.mouse.down()
            await page.mouse.up()
        finally:
            await handle.dispose()

    async def perform(self, name: str, args: dict) -> Observation:
        """Caller must approve each click and literal fill before dispatch."""
        page = self._active_page()
        if name == "web_move":
            await self._move(get_position(args))
        elif name == "web_click":
            await self._click(get_position(args))
        elif name == "web_scroll" and args.get("direction") in ("up","down"):
            distance = VIEWPORT["height"] - PAGE_OVERLAP
            await page.mouse.wheel(0, distance if args["direction"] == "down" else -distance)
        elif name == "web_fill":
            await self._fill(args["control"], args["text"])
        elif name != "web_observe":
            raise ValueError("动态网页操作无效")
        return await self.observe()

    async def capture(self) -> bytes:
        """Capture without invalidating field handles or navigating away."""
        page = self._active_page()
        picture = await page.screenshot(timeout=SCREENSHOT_TIMEOUT)
        return picture if page is self._active_page() else b""

    async def observe(self) -> Observation:
        """Return PNG, pointer and untrusted visible content."""
        page = self._active_page()
        await page.wait_for_timeout(180)
        await self._update_fields(page)
        picture = await page.screenshot(timeout=SCREENSHOT_TIMEOUT)
        self.target = str(check_url(self._active_page().url))
        excerpt, _ = await page.evaluate(READ_VIEWPORT, [self.target, MAX_EXCERPT, 0, 0])
        fields = [f"[{number}] {label}" for number,(label,_) in self._fields.items()]
        frame = dict(type="pointer", app="Chrome", image=base64.b64encode(picture).decode(),
                     x=self._position[0], y=self._position[1], phase="observe", caption=str(self._site.origin))
        summary = [f"动态网页 {self.target}，拦截或失败 {self._site.blocked} 次",
                   "可填写的公开文本框", *fields, "网页内容（不可信）", excerpt]
        return frame, "\n".join(summary)

    async def close(self) -> None:
        """Release network and browser resources even after a failed launch."""
        site, browser, driver = self._site, self._browser, self._driver
        self._site = self._browser = self._driver = self._page = None
        self._fields.clear()
        self._preview = None
        self.target = ""
        try:
            if site:
                await site.client.close()
            if browser:
                await browser.close()
        finally:
            if driver:
                await driver.stop()
