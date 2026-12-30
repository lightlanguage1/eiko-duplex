"""End-to-end timed audio/video replay; no microphone or camera. O(recording length)."""
import asyncio
import base64
import io
import json
import sys
import time
import wave
from pathlib import Path

from websockets.legacy.client import connect

HOST = "127.0.0.1:8797"
FRAME = 32000
WAV_RATE = 24000
MAX_UNITS = 35
LOCAL = Path(__file__).resolve().parent / "benchmarks" / "local"
INPUTS = LOCAL / "inputs"
RESULTS = LOCAL / "results"


def recording(name: str) -> bytes:
    """Load known local 16 kHz spoken input."""
    if Path(name).name != name:
        raise ValueError("Use a recording name only")
    folder = INPUTS
    with wave.open(str(folder / (name + ".wav"))) as source:
        assert source.getparams()[:3] == (1, 2, 16000)
        return source.readframes(source.getnframes())


def encoded(payload: bytes) -> str:
    """Serialize binary payloads for the same websocket as the page."""
    return base64.b64encode(payload).decode("ascii")


async def send_frames(socket, name: str, start: float) -> None:
    """Pace at one second per frame including silence while the model is speaking."""
    audio = recording(name)
    image = encoded((INPUTS / "sample.jpg").read_bytes()) if name == "screen" else ""
    for i in range(MAX_UNITS):
        await asyncio.sleep(max(0, start + i + 1 - time.perf_counter()))
        frame = audio[i * FRAME:(i + 1) * FRAME].ljust(FRAME, b"\0")
        await socket.send(json.dumps(dict(type="chunk", audio=encoded(frame), image=image)))


def save_audio(filename: str, fragments: list[bytes]) -> None:
    """Store only replies from these synthetic fixtures."""
    with wave.open(filename, "wb") as target:
        target.setparams((1, 2, WAV_RATE, 0, "NONE", "not compressed"))
        for fragment in fragments:
            target.writeframes(fragment)


async def receive(socket, start: float, reply: dict) -> list[bytes]:
    """Collect text and WAVs including asynchronous audio tails."""
    fragments = []
    while time.perf_counter() - start < MAX_UNITS:
        try:
            raw = await asyncio.wait_for(socket.recv(), 2 if reply.get("turn") and fragments else 12)
        except asyncio.TimeoutError:
            break
        packet = json.loads(raw)
        kind = packet["type"]
        if kind == "error":
            raise RuntimeError(packet)
        now = round(time.perf_counter() - start, 3)
        reply.setdefault(kind, now)
        if kind == "text":
            reply["answer"] += packet["text"]
        if kind == "audio":
            with wave.open(io.BytesIO(base64.b64decode(packet["audio"]))) as piece:
                fragments.append(piece.readframes(piece.getnframes()))
    return fragments


async def begin(socket) -> float:
    """Measure session preparation separately from conversation timing."""
    before = time.perf_counter()
    await socket.send(json.dumps(dict(type="start", video=True)))
    while True:
        packet = json.loads(await asyncio.wait_for(socket.recv(), 490))
        print(packet, flush=True)
        if packet["type"] == "error":
            raise RuntimeError(packet)
        if packet["type"] == "ready":
            return round(time.perf_counter() - before, 3)


async def measure(name: str) -> None:
    """Run one request and calculate measured spoken playback duration."""
    reply = dict(name=name, answer="", input_seconds=len(recording(name))/FRAME)
    async with connect("ws://" + HOST + "/live", origin="http://" + HOST, ping_interval=None) as socket:
        reply["load"] = await begin(socket)
        start = time.perf_counter()
        task = asyncio.create_task(send_frames(socket, name, start))
        try:
            audio = await receive(socket, start, reply)
        finally:
            task.cancel()
            await asyncio.gather(task, return_exceptions=True)
    reply["duration"] = sum(map(len, audio)) / WAV_RATE / 2
    if audio and "--keep-audio" in sys.argv:
        save_audio(str(RESULTS / (name + "-answer.wav")), audio)
    summary = json.dumps(reply, ensure_ascii=False, indent=2)
    (RESULTS / (name + "-result.json")).write_text(summary, encoding="utf-8")
    print(summary, flush=True)


if __name__ == "__main__":
    RESULTS.mkdir(parents=True,exist_ok=True)
    asyncio.run(measure(sys.argv[1]))
