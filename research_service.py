"""Start or reuse the local research service. O(process count) on cold start only."""
import asyncio
import json
import os
import sys
import logging
import socket
import subprocess
import time
import urllib.request
from pathlib import Path

import psutil
from research_library import MAP_ROOT

LIBRARY = "http://127.0.0.1:8796"
PORT = 8796
START_GUARD_PORT = 18796
WAIT_SECONDS = 35
POLL_SECONDS = .5
CLIENT = urllib.request.build_opener(urllib.request.ProxyHandler({}))


def is_ready() -> bool:
    """Verify the actual knowledge service, not just the presence of a listener."""
    try:
        with CLIENT.open(LIBRARY+"/library/stats",timeout=3) as response:
            counts=json.loads(response.read(8192))
            return isinstance(counts,dict) and {"symbols","research_pdfs","logs"}<=counts.keys()
    except (OSError,ValueError):
        return False


def has_worker() -> bool:
    """Check for an existing launcher and its child before spawning."""
    for process in psutil.process_iter(["name","cmdline"]):
        if not (process.info["name"] or "").lower().startswith("python"):
            continue
        if not any(Path(arg).name=="chat_local.py" for arg in process.info["cmdline"] or ()):
            continue
        try:
            if Path(process.cwd()).resolve()==MAP_ROOT.resolve():
                return True
        except (psutil.NoSuchProcess,psutil.AccessDenied) as error:
            logging.debug("Research worker unavailable: %s",error)
    return False


def launch_library() -> subprocess.Popen:
    """Use the original virtual environment without launching a second inference model."""
    python=MAP_ROOT.parent/".venv"/"Scripts"/"python.exe"
    python=Path(os.environ.get("EIKO_RESEARCH_PYTHON") or (python if python.is_file() else sys.executable))
    if not python.is_file() or not (MAP_ROOT/"chat_local.py").is_file():
        raise FileNotFoundError("研究库入口或原有虚拟环境不可用")
    with socket.socket() as probe:
        probe.bind(("127.0.0.1",PORT))
    logs=Path(__file__).parent/"logs"/"services"
    logs.mkdir(parents=True,exist_ok=True)
    with (logs/"research.log").open("ab") as output:
        return subprocess.Popen([str(python),"-B","chat_local.py"],cwd=MAP_ROOT,
                                creationflags=subprocess.CREATE_NO_WINDOW,stdout=output,
                                stderr=subprocess.STDOUT,stdin=subprocess.DEVNULL)


def ensure_research() -> str:
    """Serialize competing launches. Never stop a working service."""
    if is_ready():
        return "reused"
    if not (MAP_ROOT/"library"/"knowledge.sqlite3").is_file():
        raise FileNotFoundError("找不到本地知识库")
    deadline=time.monotonic()+WAIT_SECONDS
    with socket.socket() as guard:
        try:
            guard.bind(("127.0.0.1",START_GUARD_PORT))
        except OSError as error:
            logging.info("Research launch guard busy: %s",error)
            child=None
        else:
            child=None if has_worker() or is_ready() else launch_library()
        while time.monotonic()<deadline:
            if is_ready():
                return "started" if child else "reused"
            if child and child.poll() is not None:
                raise RuntimeError("研究库进程已退出，请查看 logs/services/research.log")
            time.sleep(POLL_SECONDS)
    raise TimeoutError("研究库服务未就绪，未重复启动")


async def start_research() -> None:
    """The voice gateway stays usable if the optional research disk is disconnected."""
    try:
        status=await asyncio.to_thread(ensure_research)
        logging.info("Research library %s",status)
    except (OSError,RuntimeError) as error:
        logging.warning("Research library not ready: %s",error)


if __name__=="__main__":
    print(ensure_research())
