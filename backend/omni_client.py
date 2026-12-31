"""MiniCPM-o 5.5 /backend client for Windows. O(samples + JPEG bytes) per unit.

Run one events() consumer concurrently with the chunk() producer. Each unit
may finish decoding before the server sends any of its speech samples.
"""

import asyncio
from backend import context_policy
import base64
import io
import logging
import json
import wave
from array import array
from collections.abc import AsyncIterator
from contextlib import suppress
from typing import Any
from urllib.parse import urlsplit

from websockets.exceptions import ConnectionClosed
from websockets.legacy.client import WebSocketClientProtocol, connect

INPUT_RATE = 16_000
OUTPUT_RATE = 24_000
PCM_BYTES = 2
PCM_SCALE = 1 << 15
START_TIMEOUT = 480
CLOSE_TIMEOUT = 3
MAX_MESSAGE = 8 << 20
Event = dict[str, Any]
Message = dict[str, Any]


def _backend_url(url: str) -> str:
    """Resolve the server root to a duplex socket endpoint."""
    parts = urlsplit(url)
    schemes = {"http": "ws", "https": "wss", "ws": "ws", "wss": "wss"}
    if parts.scheme not in schemes or not parts.hostname:
        raise ValueError("Expected an HTTP or WebSocket server URL")
    path = parts.path.rstrip("/")
    if not path.endswith("/backend"):
        path += "/backend"
    return parts._replace(scheme=schemes[parts.scheme], path=path).geturl()


def _decode_input(audio: str) -> bytes:
    """Require one complete second of mono 16-bit little-endian samples."""
    samples = base64.b64decode(audio, validate=True)
    if len(samples) != INPUT_RATE * PCM_BYTES:
        raise ValueError(f"Expected 1 s of 16 kHz PCM16, received {len(samples)} bytes")
    return samples


def _encode_input(samples: bytes) -> str:
    """Convert Windows PCM16 to the backend's raw float32 format."""
    floats = array("f", (sample / PCM_SCALE for sample in array("h", samples)))
    return base64.b64encode(floats).decode("ascii")


def _validate_image(image: str) -> None:
    """Reject malformed base64 and non-JPEG input before sending."""
    content = base64.b64decode(image, validate=True)
    if not content.startswith(b"\xff\xd8\xff") or not content.endswith(b"\xff\xd9"):
        raise ValueError("Expected a base64 JPEG frame")


def _convert_sample(sample: float) -> int:
    """Saturate model output to the PCM16 range."""
    return round(max(-1.0, min(sample, 1.0)) * (PCM_SCALE - 1))


def _encode_wave(audio: str, sample_rate: int = OUTPUT_RATE) -> str:
    """Wrap float32 speech in a complete browser-playable PCM16 WAV."""
    floats = array("f", base64.b64decode(audio, validate=True))
    samples = array("h", map(_convert_sample, floats))
    buffer = io.BytesIO()
    with wave.open(buffer, "wb") as output:
        output.setnchannels(1)
        output.setsampwidth(PCM_BYTES)
        output.setframerate(sample_rate)
        output.writeframes(samples.tobytes())
    return base64.b64encode(buffer.getvalue()).decode("ascii")


def _parse_message(raw: str | bytes) -> Message:
    """Validate the event envelope."""
    message = json.loads(raw)
    if not isinstance(message, dict) or not isinstance(message.get("type"), str):
        raise ValueError("Malformed Omni server event")
    return message


def _describe_error(message: Message) -> str:
    """Preserve server diagnostics without echoing user media."""
    reason = message.get("reason") or message["type"]
    detail = message.get("diagnostic") or message.get("message") or ""
    return f"Omni {reason} {detail}".strip()


def _build_session(video: bool, tools: list[Message] | None, instructions: str) -> Message:
    """FC rejects top-level instructions, tools, and legacy voice fields."""
    payload: Message = {"mode": "full_duplex", "use_tts": True,
                        "input_mode": "omni" if video else "audio"}
    if tools:
        segments = [{"kind": "text", "text": instructions}] if instructions else []
        capacity = context_policy.engine_capacity()
        window = context_policy.fc_window(capacity)
        logging.info("FC context=%d config=%s", capacity, window)
        payload.update(config=window, fc_duplex=True, generate_audio=True,
                       non_spoken_budget_while_listening=45,non_spoken_budget_while_speaking=25,
                       system={"segments": segments, "tools": tools})
    elif instructions:
        payload["system_prompt"] = instructions
    return {"type": "session.init", "payload": payload}


def _tool_names(tools: list[Message] | None) -> set[str]:
    """Allow only named functions declared for this session."""
    names: set[str] = set()
    for schema in tools or []:
        function = schema.get("function")
        name = function.get("name") if isinstance(function, dict) else None
        if schema.get("type") != "function" or not isinstance(name, str) or not name.strip():
            raise ValueError("Expected a named OpenAI function schema")
        if name in names:
            raise ValueError(f"Duplicate tool name: {name}")
        names.add(name)
    return names


def _speech_delta(message: Message) -> Event | None:
    """The native writer separates text steps from float PCM packets."""
    if message.get("audio"):
        rate = message.get("sample_rate", OUTPUT_RATE)
        if not isinstance(rate, int) or rate <= 0:
            raise ValueError("Invalid speech sample rate")
        return {"type": "audio", "audio": _encode_wave(message["audio"], rate)}
    text = "".join(step["text"] for step in message.get("steps", [])
                   if step.get("kind") == "text" and isinstance(step.get("text"), str))
    return {"type": "text", "text": text} if text else None


class OmniClient:
    """Own one duplex session with a single writer and a single reader."""

    def __init__(self, url: str = "http://127.0.0.1:19095") -> None:
        """Prepare a session without connecting."""
        self._url = _backend_url(url)
        self._socket: WebSocketClientProtocol | None = None
        self._reset_session(False, set())

    def _reset_session(self, video: bool, names: set[str]) -> None:
        """Discard all per-session tracking, including old tool identifiers."""
        self._video = video
        self._names = names
        self._seen: set[str] = set()
        self._pending: set[str] = set()
        self._tool_starts: dict[str, int] = {}
        self._invalid_unit = -100
        self._next_unit = 0
        self._interrupted_through = -1
        self._mute_reply = False
        self._speaking = False
        self._cancel_through = -1

    def interrupt(self, cancel: bool) -> None:
        """Mute stale output immediately, without waiting for another 1 s input."""
        self._interrupted_through = self._next_unit - 1
        self._mute_reply = self._mute_reply or self._speaking
        self._speaking = False
        if cancel:
            self._cancel_through = self._next_unit - 1

    async def start(self, video: bool = True, tools: list[Message] | None = None,
                    instructions: str = "") -> None:
        """Open native function calling only when tools are supplied."""
        if self._socket is not None:
            raise RuntimeError("Close the existing Omni session before starting another")
        names = _tool_names(tools)
        command = json.dumps(_build_session(video, tools, instructions), allow_nan=False)
        connection = await connect(self._url, compression=None, ping_interval=None,
                                   close_timeout=CLOSE_TIMEOUT, max_size=MAX_MESSAGE)
        try:
            await connection.send(command)
            reply = _parse_message(await asyncio.wait_for(connection.recv(), START_TIMEOUT))
            if reply["type"] != "session.created":
                raise RuntimeError(_describe_error(reply))
        except (Exception, asyncio.CancelledError):
            await connection.close()
            raise
        self._reset_session(video, names)
        self._socket = connection

    async def result(self, call_id: str, content: str) -> None:
        """Queue one result for the next prefill, rejecting duplicate replies."""
        connection = self._require_connection()
        if call_id not in self._pending:
            raise ValueError("Unknown or already answered tool call")
        command = json.dumps({"type": "input.tool_result", "tool_call_id": call_id,
                              "content": content}, ensure_ascii=False)
        self._pending.remove(call_id)
        await connection.send(command)

    async def notify(self, content: str) -> None:
        """Queue an independent event for the next FC input unit."""
        connection = self._require_connection()
        if not self._names:
            raise RuntimeError("Standalone events require a tool session")
        await connection.send(json.dumps({"type": "input.standalone_event",
                                          "content": content}, ensure_ascii=False))

    def _require_connection(self) -> WebSocketClientProtocol:
        """Protect send and receive calls outside a session."""
        if self._socket is None:
            raise RuntimeError("Omni session has not started")
        return self._socket

    def _build_unit(self, audio: str, image: str, force_listen: bool) -> Message:
        """Package exactly one audio unit with an optional synchronized frame."""
        unit: Message = {"input_id": f"unit-{self._next_unit}", "sample_rate": INPUT_RATE,
                         "audio_base64": _encode_input(_decode_input(audio)),
                         "force_listen": force_listen}
        if self._video and image:
            _validate_image(image)
            unit["video_frames"] = [image]
        return {"type": "input.append", "input": unit}

    async def chunk(self, audio: str, image: str, force_listen: bool = False) -> list[Event]:
        """Send a unit. Only explicit interruption produces immediate local events."""
        connection = self._require_connection()
        message = self._build_unit(audio, image, force_listen)
        if force_listen:
            self._mute_reply = self._mute_reply or (bool(self._names) and self._speaking)
            self._interrupted_through = self._next_unit
            self._speaking = False
        self._next_unit += 1
        await connection.send(json.dumps(message))
        return [{"type": "listen"}, {"type": "turn"}] if force_listen else []

    def _malformed(self, message: Message) -> Event:
        """Never interpret free-form malformed output as an action."""
        unit = message.get("unit_index", self._next_unit)
        retry = unit - self._invalid_unit > 10
        self._invalid_unit = unit
        logging.warning("Malformed tool output, unit=%s",unit)
        return {"type":"invalid","retry":retry}

    def _complete_call(self, message: Message) -> Event | None:
        """Accept the structured done payload once. Never parse model prose."""
        call_id = message.get("tool_call_id")
        call = message.get("call")
        if not isinstance(call_id, str) or not call_id or call_id in self._seen:
            return None
        self._seen.add(call_id)
        first_unit=self._tool_starts.pop(call_id,message.get("unit_index",-1))
        if message.get("error") or not isinstance(call, dict):
            return self._malformed(message)
        name, arguments = call.get("name"), call.get("arguments")
        if not isinstance(name, str) or name not in self._names or not isinstance(arguments, dict):
            return self._malformed(message)
        self._pending.add(call_id)
        if self._cancel_through >= 0 and first_unit <= self._cancel_through:
            return {"type":"superseded","id":call_id}
        return {"type": "tool", "id": call_id, "name": name, "arguments": arguments}

    def _speech_end(self, message: Message) -> Event | None:
        """Preserve natural tail audio while suppressing interrupted units."""
        unit = message["unit_index"]
        boundary = message.get("reason") in {"listen", "turn_eos"}
        if self._mute_reply:
            self._interrupted_through = max(unit, self._interrupted_through)
            self._mute_reply = not boundary
            return None
        if unit <= self._interrupted_through:
            return None
        was_speaking = self._speaking
        self._speaking = not boundary
        return {"type": "turn"} if boundary and was_speaking else None

    def _translate_native(self, message: Message) -> Event | None:
        """Keep non-spoken reasoning private and route tool calls independently."""
        kind = message["type"]
        if kind=="response.unit.metrics":
            logging.info("unit %s wall=%s queue=%s steps=%s", message.get("unit_index"),
                         message.get("wall_clock_ms"),message.get("queue_wait_ms"),message.get("non_spoken_steps"))
        if kind == "response.tool_call.begin":
            call_id=message.get("tool_call_id")
            if isinstance(call_id,str) and call_id not in self._seen:
                self._tool_starts.setdefault(call_id,message.get("unit_index",-1))
            return None
        if kind == "response.tool_call.done":
            return self._complete_call(message)
        if kind == "response.warning":
            return {"type": "status", "text": str(message.get("message", "Omni warning"))}
        if kind == "response.spoken.end":
            return self._speech_end(message)
        if kind not in {"response.spoken.delta", "response.spoken.delta.audio"}:
            return None
        if self._mute_reply or message.get("unit_index", -1) <= self._interrupted_through:
            return None
        event = _speech_delta(message)
        if event and event["type"] == "text":
            self._speaking = True
        return event

    def _translate_event(self, message: Message) -> Event | None:
        """End a reply on its first natural LISTEN, preserving late speech."""
        if self._names:
            return self._translate_native(message)
        if message["type"] == "response.done" or message.get("kind") == "listen":
            logging.info("engine timing %s", json.dumps(message.get("metrics", {})))
        if message["type"] not in {"response.done", "response.output.delta"}:
            return None
        if self._interrupted_through >= 0 and message.get("unit_index", -1) <= self._interrupted_through:
            return None
        if message["type"] == "response.done":
            # Every speaking unit emits done, even in the middle of a sentence.
            self._speaking = True
            return None
        kind = message.get("kind")
        if kind == "text" and message.get("text"):
            self._speaking = True
            return {"type": "text", "text": message["text"]}
        if kind == "audio" and message.get("audio"):
            return {"type": "audio", "audio": _encode_wave(message["audio"])}
        if kind == "listen" and self._speaking:
            self._speaking = False
            return {"type": "turn"}
        return None

    async def events(self) -> AsyncIterator[Event]:
        """Read server deltas independently of input and report terminal errors."""
        connection = self._require_connection()
        try:
            while self._socket is connection:
                raw = await connection.recv()
                if self._socket is not connection:
                    return
                message = _parse_message(raw)
                if message["type"] in {"session.closed", "error"}:
                    yield {"type": "error", "text": _describe_error(message)}
                    return
                event = self._translate_event(message)
                if event:
                    yield event
        except (ConnectionClosed, ValueError, TypeError, KeyError, OSError) as error:
            if self._socket is connection:
                yield {"type": "error", "text": f"Omni stream failed: {error}"}

    async def close(self) -> None:
        """Release the native session and wake the reader. Safe to repeat."""
        connection, self._socket = self._socket, None
        if connection is not None:
            try:
                with suppress(ConnectionClosed, asyncio.TimeoutError):
                    command = connection.send('{"type":"session.close"}')
                    await asyncio.wait_for(command, CLOSE_TIMEOUT)
            finally:
                await connection.close()
