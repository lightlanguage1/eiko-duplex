"""Bound per-call visual and tool reuse. O(input bytes) lookup, O(1) retained entries."""
from __future__ import annotations

import hashlib
import json
import re
import time
from pathlib import Path

DEFAULT_CAPACITY = 16384
MAX_CAPACITY = 262144
LOG_PREFIX = 256 * 1024
CELL_BUDGET_PER_UNIT = 256
REFRESH_SECONDS = 12.0
RECEIPT_TTL = 8.0
REUSABLE = frozenset({"observe", "find_apps", "list_devices", "list_local_files", "find_local_files"})
CAPACITY_PATTERN = re.compile(rb"(?:EIKO_CONTEXT=|O5 context sizes: LLM n_ctx=)([0-9]+)")


def engine_capacity() -> int:
    """Read the actual launcher or engine header; never assume new settings on an old server."""
    try:
        with (Path(__file__).resolve().parents[1] / "engine.log").open("rb") as stream:
            sizes = CAPACITY_PATTERN.findall(stream.read(LOG_PREFIX))
    except FileNotFoundError:
        return DEFAULT_CAPACITY
    return int(sizes[-1]) if sizes else DEFAULT_CAPACITY


def fc_window(capacity: int) -> dict:
    """FC uses unit thresholds. Keep headroom for prompt, tool results and visual KV cells."""
    if not DEFAULT_CAPACITY <= capacity <= MAX_CAPACITY:
        raise ValueError("不支持的上下文容量")
    return dict(sliding_window_mode="kv_surgery",
                context_max_units=capacity // CELL_BUDGET_PER_UNIT,
                text_sink=min(1024, capacity // 32),
                text_sliding_window=min(8192, capacity // 16))


def signature(value: str) -> bytes:
    """Fingerprint an encoded frame or receipt without storing its contents."""
    return hashlib.blake2b(value.encode("utf8"), digest_size=16).digest()


class SessionReuse:
    """Suppress only identical recent content. Never skip executing an operation."""

    def __init__(self) -> None:
        self.frames_saved = 0
        self.receipts_saved = 0
        self.reset()

    def reset(self) -> None:
        """Drop references at boundaries without clearing lifetime counters."""
        self.frame_key = None
        self.frame_until = 0.0
        self.receipt_key = None
        self.receipt_until = 0.0

    def frame(self, image: str, source: str, force: bool = False) -> str:
        """Always pass changed pixels, explicit observations and periodic refresh frames."""
        if not image:
            return ""
        now = time.monotonic()
        key = (source, signature(image))
        if not force and self.frame_key == key and now < self.frame_until:
            self.frames_saved += 1
            return ""
        self.frame_key = key
        self.frame_until = now + REFRESH_SECONDS
        return image

    def receipt(self, packet: dict, arguments: dict, detail: str = "") -> str:
        """Return a tool result for every call, even when the same observation is repeated."""
        full = json.dumps(packet, ensure_ascii=False, separators=(",", ":"))
        if packet["tool"] not in REUSABLE or packet["status"] != "done":
            self.receipt_key = None
            return full
        now = time.monotonic()
        key = signature(full + json.dumps([arguments, detail], sort_keys=True, ensure_ascii=False))
        short = json.dumps(dict(tool=packet["tool"],status="done",
                               observation="同一目标已重新检查，结果与上一条完全相同。"),ensure_ascii=False)
        if self.receipt_key == key and now < self.receipt_until and len(short) < len(full):
            self.receipts_saved += 1
            return short
        self.receipt_key = key
        self.receipt_until = now + RECEIPT_TTL
        return full
