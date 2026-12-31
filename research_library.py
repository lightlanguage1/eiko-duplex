"""Read the existing local library via its CLI. O(returned text), no web or model."""
from __future__ import annotations

import asyncio
import json
import os
import subprocess
import sys
from pathlib import Path
from threading import Event

from backend.operations import schema

MAP_ROOT = Path(os.environ.get("EIKO_RESEARCH_MAP",r"F:\研究\stream-memory-lab\research_map"))
LIMIT = 1650
TIMEOUT = 25
INDEX = {"type":"integer","minimum":1,"maximum":999999}
QUERY = {"type":"string","maxLength":360}
TOOLS = [
    schema("knowledge_search","查本地论文、算子实现、研究地图与实验结果。返回资料编号和页码。",{"query":QUERY}),
    schema("knowledge_page","按本地资料编号与页码查原文片段，不访问网络。",{"number":INDEX,"page":INDEX}),
    schema("research_journal","只读个人研究日志，按关键词查实验结果、限制和下一步。最近记录传最近。",{"query":QUERY}),
]
LABELS = {"knowledge_search":"查本地知识库","knowledge_page":"读本地资料","research_journal":"查研究日志"}


def command_arguments(name: str, params: dict) -> list[str]:
    """Only allow three read operations. Never pass user-provided file paths."""
    if name=="research_journal":
        return ["journal"]
    if name=="knowledge_page":
        number,page=params["number"],params["page"]
        if any(type(value)!=int or not 1<=value<=INDEX["maximum"] for value in (number,page)):
            raise ValueError("需要有效的资料编号和页码")
        return ["ask","--",f"#{number}/{page}"]
    if name=="knowledge_search":
        return ["ask","--",params["query"]]
    raise ValueError("未知本地查询")


def run_reader(arguments: list[str]) -> list[dict]:
    """Read the same compressed SQLite archive used by the desktop research map."""
    if not (MAP_ROOT/"library"/"knowledge.sqlite3").is_file():
        raise ValueError("本地知识库未连接。请检查研究盘，不会自动转到联网搜索。")
    command=[sys.executable,"-B","-X","utf8",str(MAP_ROOT/"knowledge.py"),*arguments]
    try:
        reply=subprocess.run(command,cwd=MAP_ROOT,capture_output=True,timeout=TIMEOUT,
                             creationflags=subprocess.CREATE_NO_WINDOW)
    except subprocess.TimeoutExpired as error:
        raise ValueError("本地检索超时，请缩小主题范围") from error
    if reply.returncode:
        raise ValueError("本地资料未读到，请核对编号和页码")
    return json.loads(reply.stdout.decode("utf8"))


def format_sources(rows: list[dict], single: bool) -> str:
    """Preserve source type, page and symbols without exposing filesystem paths."""
    snippets=[]
    for record in rows[:1 if single else 3]:
        where=f"#{record['number']}/{record['page']} 共{record['pages']}页"
        symbol=" ".join(filter(None,(record.get("symbol"),record.get("lines"))))
        excerpt=record["content"][:1350 if single else 400]
        snippets.append(f"{where} · {record['kind']} · {record['title']} {symbol}\n{excerpt}")
    return "\n\n".join(snippets)[:LIMIT] or "本地未找到相关资料，请换关键词或明确编号。"


def format_journal(rows: list[dict], query: str) -> str:
    """Report experimental limitations together with findings."""
    term=query.strip().casefold()
    entries=[]
    for record in rows:
        fields=" ".join(str(record[key]) for key in ("topic","title","result","caveat","next"))
        if term not in {"最近","最新","全部"} and term not in fields.casefold():
            continue
        entries.append(f"#{record['number']} {record['date']} {record['topic']} · {record['title']}\n"
                       f"结果 {record['result'][:240]}\n限制 {record['caveat'][:120]}\n下一步 {record['next'][:90]}")
        if len(entries)>=3:
            break
    return "\n\n".join(entries)[:LIMIT] or "没有匹配的研究日志。"


async def query_library(name: str, params: dict, stop: Event) -> str:
    """Keep audio responsive. Discard results of cancelled operations."""
    if stop.is_set():
        raise InterruptedError
    arguments=command_arguments(name,params)
    rows=await asyncio.to_thread(run_reader,arguments)
    if stop.is_set():
        raise InterruptedError
    if name=="research_journal":
        return format_journal(rows,params["query"])
    return format_sources(rows,name=="knowledge_page")
