"""Per-call, local EIKO audit log. O(message bytes) work and a bounded background queue."""
from __future__ import annotations

import base64
import json
import logging
import os
import queue
import re
import secrets
import threading
import time
import wave
from contextlib import ExitStack
from datetime import datetime
from pathlib import Path
from typing import Any, NamedTuple

ROOT = Path(os.environ.get("LOCALAPPDATA", Path.home())) / "EIKO" / "Sessions"
RATE, WIDTH, CHANNELS = 16_000, 2, 1
MAX_QUEUED = 512
MAX_ARGUMENT = 4096
MAX_NESTING = 4
MAX_SECONDS = 3600
TERMINAL = {"done", "failed", "cancelled", "unverified", "state_changed"}
CONTROL = {"follow_window","barge", "interrupt", "decision", "resume", "reset_workspace"}
OUTPUT = {"view","turn", "interrupted", "barged", "note", "status", "error", "ready", "pointer", "task", "workspace"}
STATE_NAMES = {"unverified":"尚未验证", "state_changed":"状态已变", "pending": "排队", "approval": "等待确认", "running": "执行中",
               "done": "完成", "failed": "失败", "cancelled": "已取消"}
SAFE_FIELDS = set("""
percent page kind mode id task_id tool name label revision state action app active goal next purpose phase
control x y frame_id arguments args status success elapsed_ms duration_ms wait_ms
reason error message error_type exception verified changed target attempt role selected enabled frame age_ms
verification relocated original_control current_control retry_count width height window hwnd view
frames nodes calls retries retry method job_id count matched confidence source
hold dispatch interrupt_ack unit unit_index wall_ms sequence score index tool_call_id
""".split())
SECRET = re.compile(
    r"(?i)(?:密码|口令|验证码|密钥|授权码|password|passcode|authorization|api[_-]?key|cookie|token)"
    r"[\s:：=是]+(?:bearer\s+)?[^\s，。；,;]+|(?:bearer\s+|sk-)[a-z0-9._~-]{8,}"
)
URL = re.compile(r"(?i)https?://[^\s]+")
LOGGER = logging.getLogger(__name__)


class Entry(NamedTuple):
    """Use wall time for display and monotonic time for ordering and latency."""
    when: str
    elapsed_ms: int
    kind: str
    fields: dict[str, Any]


def _scrub(text: str) -> str:
    """Hide common inline credentials and private URL parameters."""
    return SECRET.sub("[凭据已隐藏]", URL.sub("[链接已隐藏]", text))


def _filter(fields: dict[str, Any], depth: int = 0) -> dict[str, Any]:
    """Keep structural metadata, excluding screen content, form values and internal reasoning."""
    clean = {}
    for key, value in fields.items():
        if key not in SAFE_FIELDS:
            continue
        if isinstance(value, str):
            clean[key] = _scrub(value[:MAX_ARGUMENT])
        elif isinstance(value, dict) and depth < MAX_NESTING:
            clean[key] = _filter(value, depth + 1)
        elif isinstance(value, (bool, int, float)) or value is None:
            clean[key] = value
    return clean


def _audio_enabled(option: bool | None) -> bool:
    """Do not treat a string from a remote request as a recording opt-in."""
    if option is None:
        return os.getenv("EIKO_LOG_AUDIO") == "1"
    return option is True


class JournalFiles:
    """Own all file descriptors exclusively on the journal thread."""

    def __init__(self, directory: Path, files: ExitStack) -> None:
        """Create a unique call directory without silently appending to an existing session."""
        directory.mkdir(mode=0o700, parents=True, exist_ok=False)
        self.directory = directory
        self.files = files
        self.events = files.enter_context((directory / "events.jsonl").open("x", encoding="utf8", buffering=1))
        self.dialogue = files.enter_context((directory / "dialogue.txt").open("x", encoding="utf8", buffering=1))
        self.starts: dict[str, int] = {}
        self.spoken: list[str] = []
        self.first_fragment: Entry | None = None
        self.audio: wave.Wave_write | None = None
        self.part = 0

    def _wave(self) -> wave.Wave_write:
        """Rotate long sessions before the RIFF size limit."""
        if self.audio and self.audio.getnframes() < RATE * MAX_SECONDS:
            return self.audio
        if self.audio:
            self.audio.close()
        self.part += 1
        suffix = "" if self.part == 1 else f"-{self.part:03d}"
        filename = self.directory / f"microphone{suffix}.wav"
        self.audio = self.files.enter_context(wave.open(str(filename), "wb"))
        self.audio.setparams((CHANNELS, WIDTH, RATE, 0, "NONE", "not compressed"))
        return self.audio

    def _write_audio(self, entry: Entry) -> None:
        """Store one valid PCM packet and map its WAV offset to session time."""
        samples = base64.b64decode(entry.fields.pop("pcm"), validate=True)
        if len(samples) != RATE * WIDTH:
            raise ValueError("Invalid PCM size")
        output = self._wave()
        entry.fields.update(part=self.part, offset_frames=output.getnframes())
        output.writeframes(samples)
        self._write_record(entry)

    def _write_record(self, entry: Entry) -> None:
        """Keep metadata distinct from the event envelope."""
        self.events.write(json.dumps(entry._asdict(), ensure_ascii=False) + "\n")

    def _line(self, entry: Entry, label: str, text: str) -> None:
        """Render a timestamped line without allowing payloads to impersonate log headings."""
        content = text.replace("\r\n", "\n").replace("\r", "\n").replace("\n", "\n    ")
        self.dialogue.write(f"{entry.when[11:23]}  {label}  {content}\n")

    def _flush_reply(self, end: Entry) -> None:
        """Combine deltas before credential filtering to handle secrets spanning packets."""
        if not self.first_fragment:
            return
        text = _scrub("".join(self.spoken))
        first = self.first_fragment
        packet = dict(text=text, ended_by=end.kind, first_ms=first.elapsed_ms)
        self._write_record(end._replace(kind="assistant", fields=packet))
        self._line(first, "EIKO", text)
        self.first_fragment = None
        self.spoken.clear()

    def _task(self, entry: Entry) -> None:
        """Measure each stage from the arrival of the pending packet."""
        fields = entry.fields
        task_id = str(fields.get("id", ""))
        stage = fields.get("state", "")
        start = self.starts.setdefault(task_id, entry.elapsed_ms)
        fields["duration_ms"] = entry.elapsed_ms - start
        if stage in TERMINAL:
            self.starts.pop(task_id, None)
        label = f"{fields.get('label', '')} · {STATE_NAMES.get(stage, stage)} · {fields['duration_ms']} ms"
        self._line(entry, label, fields.get("reason") or fields.get("verification", ""))

    def write(self, entry: Entry) -> None:
        """Persist only visible assistant replies, direct commands and approved metadata."""
        if entry.kind == "voice" and "pcm" in entry.fields:
            self._write_audio(entry)
            return
        if entry.kind == "delta":
            self.first_fragment = self.first_fragment or entry
            self.spoken.append(entry.fields["text"])
            return
        if entry.kind in {"turn", "barge", "interrupt", "end", "error", "command", "listen"}:
            self._flush_reply(entry)
        if entry.kind == "task":
            self._task(entry)
        elif entry.kind == "tool":
            self._line(entry, "调用", json.dumps(entry.fields, ensure_ascii=False))
        elif entry.kind == "relocation":
            self._line(entry, "控件核验", json.dumps(entry.fields, ensure_ascii=False))
        elif entry.kind == "command":
            self._line(entry, "用户", entry.fields["text"])
        elif entry.kind in CONTROL or entry.kind in {"note", "error", "start", "end", "tool", "tool_call"} or "error_type" in entry.fields:
            self._line(entry, entry.kind, str(entry.fields))
        self._write_record(entry)


class SessionJournal:
    """Queue one independent log per authorized local session without blocking event delivery."""

    def __init__(self, audio: bool | None = None, root: Path = ROOT) -> None:
        """Initialize an isolated writer. Original voice recording requires explicit opt-in."""
        stamp = datetime.now().strftime("%Y%m%d-%H%M%S")
        self.directory = root / f"{stamp}_{secrets.token_hex(4)}"
        self.audio = _audio_enabled(audio)
        self._start = time.monotonic_ns()
        self._entries: queue.Queue[Entry] = queue.Queue(MAX_QUEUED)
        self._closing = threading.Event()
        self._lock = threading.Lock()
        self._dropped = 0
        self._worker = threading.Thread(target=self._drain, daemon=True, name="eiko-journal")
        self._worker.start()
        self._enqueue("start", {"record_voice": self.audio})

    def _entry(self, kind: str, fields: dict[str, Any]) -> Entry:
        """Stamp on receipt, before any disk delay."""
        when = datetime.now().astimezone().isoformat(timespec="milliseconds")
        return Entry(when, (time.monotonic_ns() - self._start) // 1_000_000, kind, fields)

    def _enqueue(self, kind: str, fields: dict[str, Any]) -> None:
        """Never stall the call if a delayed disk cannot keep up."""
        with self._lock:
            if self._closing.is_set():
                return
            try:
                self._entries.put_nowait(self._entry(kind, fields))
            except queue.Full:
                self._dropped += 1
                if self._dropped == 1:
                    LOGGER.warning("Session journal over capacity, dropping events")

    def _drain(self) -> None:
        """Keep IO failures separate from call control and report loss without disclosing content."""
        try:
            with ExitStack() as files:
                writer = JournalFiles(self.directory, files)
                while not self._closing.is_set() or not self._entries.empty():
                    try:
                        entry = self._entries.get(timeout=.2)
                    except queue.Empty:
                        continue
                    self._persist(writer, entry)
                writer.write(self._entry("end", {"dropped": self._dropped}))
        except OSError as failure:
            self._closing.set()
            LOGGER.error("Session journal IO failure %s", type(failure).__name__)

    def _persist(self, writer: JournalFiles, entry: Entry) -> None:
        """Ignore invalid media packets without losing subsequent events."""
        try:
            writer.write(entry)
        except (ValueError, TypeError, wave.Error) as failure:
            self._dropped += 1
            LOGGER.warning("Journal rejected %s packet: %s", entry.kind, type(failure).__name__)

    def input(self, frame: dict[str, Any]) -> None:
        """Record the actual command or opt-in audio. Never copy image or video fields."""
        kind = frame.get("type")
        if kind == "chunk":
            fields = {"has_image": bool(frame.get("image"))}
            if self.audio and isinstance(frame.get("audio"), str):
                fields["pcm"] = frame["audio"]
            self._enqueue("voice", fields)
        elif kind == "command" and isinstance(frame.get("text"), str):
            self._enqueue("command", {"text": _scrub(frame["text"])})
        elif isinstance(kind, str) and kind in CONTROL:
            self.event(kind, **{key: frame[key] for key in ("id", "action", "revision", "hold", "enabled") if key in frame})

    def _task_fields(self, packet: dict[str, Any], fields: dict[str, Any]) -> None:
        """Store a click verdict but never the appended application observation or form payload."""
        detail = str(packet.get("detail", ""))
        if fields.get("state") in {"failed", "cancelled"}:
            fields["reason"] = _scrub(detail.partition("已刷新，请按新")[0])
        elif detail.startswith("已发送一次点击。"):
            verdict, separator, _ = detail.partition("。核对画面后再判断")
            if separator:
                fields["verification"] = _scrub(verdict)
        elif detail.startswith("已后台连接已有窗口"):
            fields["verification"] = "已连接已有窗口，未发送点击"

    def output(self, packet: dict[str, Any]) -> None:
        """Call after successful transport. Incoming observations and model reasoning stay private."""
        kind = packet.get("type")
        if kind == "text" and isinstance(packet.get("text"), str):
            self._enqueue("delta", {"text": packet["text"]})
        elif kind == "audio":
            self._enqueue("playback", {"encoded_length": len(packet.get("audio", ""))})
        elif isinstance(kind, str) and kind in OUTPUT:
            fields = _filter(packet)
            if kind in {"error", "note", "status"}:
                fields["message"] = _scrub(str(packet.get("text", "")))
            if kind == "task":
                self._task_fields(packet, fields)
            self._enqueue(kind, fields)

    def event(self, kind: str, /, **fields: Any) -> None:
        """Record explicit tool and verification metadata, excluding form contents and image bytes."""
        self._enqueue(kind, _filter(fields))

    def error(self, kind: str, exception: BaseException, /, **fields: Any) -> None:
        """Log the actual reason without a traceback, frame locals or media buffers."""
        fields.update(error_type=type(exception).__name__, message=str(exception).partition("已刷新，请按新")[0])
        self.event(kind, **fields)

    def close(self) -> None:
        """Flush queued events and the final partial reply. Use asyncio.to_thread in a gateway."""
        with self._lock:
            self._closing.set()
        self._worker.join(timeout=5)
        if self._worker.is_alive():
            LOGGER.warning("Session journal is still flushing")
