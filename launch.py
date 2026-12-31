"""Run the owned WSL model service and Windows audio gateway. O(1) control state."""
import os
import psutil
from backend.paths import DISTRO
import socket
import subprocess
import sys
import time
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent
UI = 'http://127.0.0.1:8797'
API = 'http://127.0.0.1:19095'
CLIENT = urllib.request.build_opener(urllib.request.ProxyHandler({}))



def responds(address: str, marker: bytes) -> bool:
    """Check ownership before reusing any listener."""
    try:
        with CLIENT.open(address, timeout=2) as page:
            return marker in page.read(8192)
    except OSError:
        return False


def ensure_free(port: int) -> None:
    """Reject conflicts without stopping an existing program."""
    with socket.socket() as probe:
        probe.bind(('127.0.0.1', port))


def await_service(child: subprocess.Popen, address: str, marker: bytes) -> None:
    """Report process failure or a startup timeout."""
    for _ in range(100):
        if child.poll() is not None:
            raise RuntimeError(f"Startup failed on {address}. See engine.log or gateway.log")
        if responds(address, marker):
            return
        time.sleep(.4)
    raise TimeoutError(address)


def runtime_settings() -> list[str]:
    """Pass only resource controls to WSL. No shell expansion of environment values."""
    names = ("EIKO_DEVICE", "EIKO_CONTEXT", "EIKO_GPU_ORDER", "EIKO_AUDIO_CPU")
    free = psutil.virtual_memory().available // (1024 * 1024)
    return [f"EIKO_HOST_FREE_MIB={free}", *(f"{key}={os.environ[key]}" for key in names if os.environ.get(key))]


def start_engine() -> subprocess.Popen | None:
    """Resolve only our local WSL instance and the dual-GPU executable."""
    if responds(API+'/health', b'comni'):
        return None
    ensure_free(19095)
    args = ['wsl.exe', *(['-d', DISTRO] if DISTRO else []), '--cd', str(ROOT), '--', 'env', *runtime_settings(), 'bash', './inference.sh']
    with (ROOT / "engine-start.log").open("wb") as diagnostic:
        child = subprocess.Popen(args, cwd=ROOT, creationflags=subprocess.CREATE_NO_WINDOW,
                                 stdout=diagnostic, stderr=diagnostic)
    await_service(child, API+'/health', b'comni')
    return child


def start_gateway() -> subprocess.Popen | None:
    """Reuse the local page if available and never launch a second one."""
    if responds(UI, b'MiniCPM-o'):
        return None
    ensure_free(8797)
    with (ROOT/'gateway.log').open('ab') as log:
        child = subprocess.Popen([sys.executable, '-B', 'gateway.py'], cwd=ROOT,
                                 stdout=log, stderr=log, creationflags=subprocess.CREATE_NO_WINDOW)
    await_service(child, UI, b'MiniCPM-o')
    return child


def main() -> None:
    """Keep the launcher alive for Windows process ownership."""
    if '--open' in sys.argv:
        subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-File",
                        str(ROOT / "client" / "Desktop.ps1"), "-Action", "Open"], cwd=ROOT, check=True)
        return
    workers = [worker for worker in (start_engine(), start_gateway()) if worker]
    print(UI, flush=True)
    try:
        while workers and all(worker.poll() is None for worker in workers):
            time.sleep(2)
    finally:
        for worker in workers:
            if worker.poll() is None:
                worker.terminate()


if __name__ == '__main__':
    main()
