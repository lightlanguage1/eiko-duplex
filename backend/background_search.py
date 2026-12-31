"""Session-local search without browser state. O(response bytes) time and space."""
from __future__ import annotations

import asyncio
import ipaddress
import re
import xml.etree.ElementTree as xml
from dataclasses import dataclass
from html.parser import HTMLParser
from threading import Event
from urllib.parse import urlencode

import aiohttp
from backend.web_reader import PublicResolver
from yarl import URL

from backend.web_reader import fetch_document, validate_destination

SEARCH_ENDPOINT = "https://www.bing.com/search?"
MAX_RESULTS = 5
MAX_FEED = 256 * 1024
MAX_QUERY = 240
RESULT_SIZE = 1700
TIMEOUT = 9
FAKE_NETWORK = ipaddress.ip_network("198.18.0.0/15")


@dataclass(frozen=True)
class SearchHit:
    """Keep sources scoped to the call that requested them."""
    title: str
    link: str
    summary: str


def build_query(query: str) -> str:
    """Send only explicit search text to a fixed HTTPS endpoint."""
    phrase = " ".join(query.split())
    if not phrase or len(phrase)>MAX_QUERY:
        raise ValueError("搜索词应为1至240字")
    return SEARCH_ENDPOINT+urlencode(dict(format="rss",q=phrase))


async def download_feed(query: str, stop: Event) -> bytes:
    """No redirects, credentials or cookie persistence."""
    if stop.is_set():
        raise InterruptedError
    async with aiohttp.ClientSession(timeout=aiohttp.ClientTimeout(total=TIMEOUT)) as client:
        async with client.get(URL(build_query(query),encoded=True),allow_redirects=False) as response:
            if response.status!=200:
                raise ValueError(f"搜索服务 HTTP {response.status}")
            payload=bytearray()
            async for chunk in response.content.iter_chunked(16384):
                if stop.is_set():
                    raise InterruptedError
                payload.extend(chunk)
                if len(payload)>MAX_FEED:
                    raise ValueError("搜索结果超出读取上限")
            return bytes(payload)


def parse_results(payload: bytes) -> list[SearchHit]:
    """Keep distinct public HTTPS sources. Reject document declarations."""
    if b"<!DOCTYPE" in payload.upper() or b"<!ENTITY" in payload.upper():
        raise ValueError("未获得可用搜索结果")
    try:
        root=xml.fromstring(payload.decode("utf8"))
    except (xml.ParseError,UnicodeError) as error:
        raise ValueError("搜索接口未返回可用订阅源") from error
    hits: dict[str,SearchHit]={}
    for node in root.findall("./channel/item"):
        try:
            link=validate_destination(node.findtext("link") or "")
        except ValueError:
            continue
        title=" ".join((node.findtext("title") or "").split())
        snippet=" ".join((node.findtext("description") or "").split())
        if title and len(link)<=1024:
            hits.setdefault(link,SearchHit(title[:90],link,snippet[:140]))
        if len(hits)>=MAX_RESULTS:
            break
    return list(hits.values())


class ArticleText(HTMLParser):
    """Extract visible static paragraphs without loading subresources."""
    SKIP={"script","style","noscript","nav","svg","header","footer","template"}

    def __init__(self) -> None:
        super().__init__()
        self.depth=0
        self.parts: list[str]=[]
        self.article: list[str]=[]
        self.in_article=False

    def handle_starttag(self, tag: str, attrs: list) -> None:
        if tag=="article":
            self.in_article=True
        self.depth+=int(tag in self.SKIP)

    def handle_endtag(self, tag: str) -> None:
        if tag=="article":
            self.in_article=False
        self.depth=max(0,self.depth-int(tag in self.SKIP))

    def handle_data(self, text: str) -> None:
        if not self.depth and text.strip():
            self.parts.append(" ".join(text.split()))
            if self.in_article:
                self.article.append(self.parts[-1])


class SourceResolver(PublicResolver):
    """Use verified public A records when the local DNS service emits proxy aliases."""
    async def resolve(self, host: str, port: int=443, family: int=2) -> list:
        try:
            return await super().resolve(host,port,family)
        except ValueError:
            addresses=await asyncio.get_running_loop().getaddrinfo(host,port,family=family)
            if not addresses or not all(ipaddress.ip_address(row[4][0]) in FAKE_NETWORK for row in addresses):
                raise
        async with aiohttp.ClientSession(timeout=aiohttp.ClientTimeout(total=5)) as client:
            async with client.get("https://dns.google/resolve",params={"name":host,"type":"A"},
                                  allow_redirects=False) as response:
                response.raise_for_status()
                reply=await response.json(content_type=None)
        records=[ipaddress.IPv4Address(entry["data"]) for entry in reply.get("Answer",[]) if entry["type"]==1]
        if not records or not all(address.is_global and not address.is_multicast for address in records):
            raise ValueError("无法验证来源的公网地址")
        return [dict(hostname=host,host=str(address),port=port,family=family,proto=6,flags=0)
                for address in records]


def relevant_hits(query: str, hits: list[SearchHit]) -> list[SearchHit]:
    """Reject unrelated feeds and retain requested model numbers."""
    terms=re.findall(r"[a-z0-9]{2,}|[\u4e00-\u9fff]+",query.casefold())
    numbers=set(re.findall(r"\d{3,}",query))
    anchors={term for term in terms if term.isascii()}
    for term in terms:
        if not term.isascii():
            anchors.update(term[i:i+2] for i in range(len(term)-1))
    selected=[]
    for hit in hits:
        words=(hit.title+" "+hit.summary+" "+hit.link).casefold()
        if all(number in words for number in numbers) and (not anchors or any(key in words for key in anchors)):
            selected.append(hit)
    return selected


class SearchSession:
    """Keep numbered results across turns without touching the desktop target."""
    def __init__(self) -> None:
        self.hits: list[SearchHit]=[]

    async def search(self, query: str, stop: Event) -> str:
        """Replace stale results only with a fresh, successful request."""
        self.hits=[]
        hits=relevant_hits(query,parse_results(await download_feed(query,stop)))
        if not hits and not stop.is_set() and len(query)<MAX_QUERY-2:
            hits=relevant_hits(query,parse_results(await download_feed('"'+query+'"',stop)))
        if stop.is_set():
            raise InterruptedError
        self.hits=hits
        if not hits:
            return "没有找到相关来源。换关键词再查，勿猜测。"
        entries=[f"[{number}] {hit.title} ({hit.link if len(hit.link)<=90 else URL(hit.link).host}) {hit.summary}"
                 for number,hit in enumerate(hits,1)]
        return "仅搜索摘要，未读正文。用 search_read 按编号查原文。\n"+"\n".join(entries)

    async def read(self, number: int, stop: Event) -> str:
        """Read only an existing result, never an arbitrary model-provided address."""
        if stop.is_set():
            raise InterruptedError
        if not 1<=number<=len(self.hits):
            raise ValueError("请先搜索并选择实际结果编号")
        hit=self.hits[number-1]
        document=await fetch_document(hit.link,stop,SourceResolver())
        parser=ArticleText()
        await asyncio.to_thread(parser.feed,document.decode("utf8",errors="replace"))
        body=" ".join(parser.article or parser.parts)
        if not body:
            raise ValueError("未读到正文，请换来源")
        return f"来源[{number}] {hit.title} {hit.link}\n静态页面摘录："+body[:RESULT_SIZE-len(hit.link)-120]
