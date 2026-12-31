"""Local device metadata and Core Audio output. O(endpoints + displays + cameras), no input injection."""
from __future__ import annotations

import ctypes as api
import os
import subprocess
from collections.abc import Iterator
from contextlib import contextmanager
from pathlib import Path
from threading import Event
from uuid import UUID

from backend.operations import schema

LABELS = {"get_volume": "读取系统音量", "set_volume": "调整系统音量",
          "set_mute": "设置系统静音", "list_devices": "查看设备"}
KINDS = ("audio", "display", "camera", "all")
MUTE_STATES = {"mute": True, "unmute": False}
TOOLS = [
    schema("get_volume", "读取 Windows 默认输出的当前音量和静音状态。", {}),
    schema("set_volume", "用户明确指定目标百分比时调整系统音量。不改变静音状态。",
           {"percent": {"type": "integer", "minimum": 0, "maximum": 100}}),
    schema("set_mute", "仅当用户明确要求时静音或取消系统输出静音。不是暂停助手或麦克风。",
           {"state": {"type": "string", "enum": list(MUTE_STATES)}}),
    schema("list_devices", "列出音频端点、显示器或摄像头，不启动采集。",
           {"kind": {"type": "string", "enum": list(KINDS)}}),
]

# COM method slots correspond to Windows SDK mmdeviceapi.h and endpointvolume.h.
POINTER = api.c_void_p
INTEGER = api.c_int
SCALAR = api.c_float
OLE = api.WinDLL("ole32")
OLE.CoInitializeEx.argtypes = [POINTER, api.c_uint]
OLE.CoCreateInstance.argtypes = [POINTER, POINTER, api.c_uint, POINTER, POINTER]
OLE.CoUninitialize.argtypes = []
OLE.CoUninitialize.restype = None
OLE.PropVariantClear.argtypes = [POINTER]
MULTITHREADED, CHANGED_MODE = 0, -2147417850
IN_PROCESS, ALL_SERVERS = 1, 23
ENUMERATOR = UUID("bcde0395-e52f-467c-8e3d-c4579291692e").bytes_le
ENUMERATOR_INTERFACE = UUID("a95664d2-9614-4f35-a746-de8db63617e6").bytes_le
VOLUME_INTERFACE = UUID("5cdf2c82-841e-4546-9722-0cf74078229a").bytes_le
FRIENDLY_NAME = UUID("a45c254e-df1c-4efd-8020-67d146a850e0").bytes_le + (14).to_bytes(4, "little")
RELEASE, ENUM_ENDPOINTS, GET_DEFAULT = 2, 3, 4
ACTIVATE, OPEN_PROPERTIES, GET_VALUE = 3, 4, 5
GET_COUNT, GET_ENDPOINT = 3, 4
WRITE_LEVEL, READ_LEVEL, WRITE_MUTE, READ_MUTE = 7, 9, 14, 15
RENDER, CAPTURE, MULTIMEDIA, ACTIVE = 0, 1, 1, 1
READ_ONLY, WIDE_STRING = 0, 31
TIMEOUT = 8
POWERSHELL = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
PRELUDE = "$ErrorActionPreference='Stop';[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);"
# Fixed inventory statements. No user strings or model arguments enter the interpreter.
QUERIES = {
    "display": "Add-Type -AssemblyName System.Windows.Forms;"
               "[System.Windows.Forms.Screen]::AllScreens | ForEach-Object {"
               "'{0} {1}x{2} {3}' -f $_.DeviceName,$_.Bounds.Width,$_.Bounds.Height,"
               "$(if($_.Primary){'主屏'}else{'副屏'})}",
    "camera": "Get-CimInstance Win32_PnPEntity -Filter \"Present=TRUE AND "
              "(PNPClass='Camera' OR PNPClass='Image')\" | ForEach-Object {"
              "'{0} ({1}, {2})' -f $_.Name,$_.PNPClass,$_.Status}",
}


class PropertyValue(api.Structure):
    """PROPVARIANT header and largest inline value, on both x86 and x64."""

    _fields_ = [("variant", api.c_ushort), ("reserved", api.c_ushort * 3),
                ("value", POINTER), ("extra", POINTER)]


def _check(result: int) -> None:
    """Surface a Core Audio HRESULT with context."""
    if result < 0:
        raise OSError(f"Windows 音频接口调用失败 0x{result & 0xFFFFFFFF:08X}")


def _invoke(interface: POINTER, slot: int, *arguments: object) -> None:
    """Dispatch one typed Windows COM call. Each non-scalar argument is a pointer."""
    table = api.cast(interface, api.POINTER(api.POINTER(POINTER))).contents
    kinds = [type(arg) if isinstance(arg, (INTEGER, SCALAR)) else POINTER for arg in arguments]
    method = api.WINFUNCTYPE(INTEGER, POINTER, *kinds)(table[slot])
    result = method(interface, *arguments)
    if slot != RELEASE:
        _check(result)


@contextmanager
def _acquire(parent: POINTER, slot: int, *arguments: object) -> Iterator[POINTER]:
    """Own exactly one COM reference on its acquiring thread."""
    reference = POINTER()
    _invoke(parent, slot, *arguments, api.byref(reference))
    try:
        yield reference
    finally:
        _invoke(reference, RELEASE)


@contextmanager
def _enumerator() -> Iterator[POINTER]:
    """Balance initialization for both existing and new COM apartments."""
    result = OLE.CoInitializeEx(None, MULTITHREADED)
    if result != CHANGED_MODE:
        _check(result)
    enumerator = POINTER()
    try:
        _check(OLE.CoCreateInstance(ENUMERATOR, None, IN_PROCESS, ENUMERATOR_INTERFACE,
                                    api.byref(enumerator)))
        yield enumerator
    finally:
        if enumerator.value:
            _invoke(enumerator, RELEASE)
        if result >= 0:
            OLE.CoUninitialize()


def _endpoint_name(endpoint: POINTER) -> str:
    """Read PKEY_Device_FriendlyName without opening an audio stream."""
    with _acquire(endpoint, OPEN_PROPERTIES, INTEGER(READ_ONLY)) as properties:
        value = PropertyValue()
        _invoke(properties, GET_VALUE, FRIENDLY_NAME, api.byref(value))
        try:
            if value.variant == WIDE_STRING and value.value:
                return " ".join(api.wstring_at(value.value).split())[:100]
            return "未命名端点"
        finally:
            _check(OLE.PropVariantClear(api.byref(value)))


def _audio_names(enumerator: POINTER, direction: int) -> str:
    """Return active render or capture endpoint captions."""
    names = []
    with _acquire(enumerator, ENUM_ENDPOINTS, INTEGER(direction), INTEGER(ACTIVE)) as devices:
        count = api.c_uint()
        _invoke(devices, GET_COUNT, api.byref(count))
        for index in range(count.value):
            with _acquire(devices, GET_ENDPOINT, INTEGER(index)) as endpoint:
                names.append(_endpoint_name(endpoint))
    return "、".join(names) or "未发现"


def _inventory(kind: str) -> str:
    """List display desktop bounds or present camera and legacy imaging devices."""
    if kind == "audio":
        with _enumerator() as devices:
            return f"音频输出 {_audio_names(devices, RENDER)}；音频输入 {_audio_names(devices, CAPTURE)}"
    process = subprocess.run([str(POWERSHELL), "-NoProfile", "-NonInteractive", "-Command",
                              PRELUDE + QUERIES[kind]], capture_output=True, timeout=TIMEOUT,
                             creationflags=subprocess.CREATE_NO_WINDOW)
    title = "显示器（桌面坐标尺寸）" if kind == "display" else "摄像头和图像设备"
    if process.returncode:
        raise RuntimeError(f"{title}查询失败，退出码 {process.returncode}")
    names = process.stdout.decode("utf-8-sig").strip().splitlines()
    return title + " " + ("、".join(names) or "未发现")


def _validate(name: str, args: dict) -> None:
    """Reject unknown commands, extra fields, noninteger volume and relative requests."""
    keys = {"get_volume": set(), "set_volume": {"percent"},
            "set_mute": {"state"}, "list_devices": {"kind"}}
    if name not in keys or set(args) != keys[name]:
        raise ValueError("设备工具参数不匹配")
    if name == "set_volume" and (type(args["percent"]) is not int or not 0 <= args["percent"] <= 100):
        raise ValueError("请指定 0 到 100 的整数音量")
    if name == "set_mute" and args["state"] not in tuple(MUTE_STATES):
        raise ValueError("请指定静音或取消静音")
    if name == "list_devices" and args["kind"] not in KINDS:
        raise ValueError("未知的设备类别")


def _read_volume(volume: POINTER) -> tuple[int, bool]:
    """Read the endpoint's actual scalar and mute flag."""
    level, muted = SCALAR(), INTEGER()
    _invoke(volume, READ_LEVEL, api.byref(level))
    _invoke(volume, READ_MUTE, api.byref(muted))
    return round(level.value * 100), bool(muted.value)


def _check_cancelled(stop: Event) -> None:
    """Reject work cancelled during endpoint discovery."""
    if stop.is_set():
        raise InterruptedError("已取消设备操作")


def _volume(args: dict, stop: Event) -> str:
    """Set only the requested property on the default output, then read both properties."""
    with _enumerator() as devices:
        with _acquire(devices, GET_DEFAULT, INTEGER(RENDER), INTEGER(MULTIMEDIA)) as endpoint:
            caption = _endpoint_name(endpoint)
            with _acquire(endpoint, ACTIVATE, VOLUME_INTERFACE, INTEGER(ALL_SERVERS), None) as volume:
                return _apply_volume(volume, caption, args, stop)


def _apply_volume(volume: POINTER, caption: str, args: dict, stop: Event) -> str:
    """Use absolute setters so retransmission cannot toggle or compound changes."""
    _check_cancelled(stop)
    if "percent" in args:
        _invoke(volume, WRITE_LEVEL, SCALAR(args["percent"] / 100), None)
    if "state" in args:
        _invoke(volume, WRITE_MUTE, INTEGER(MUTE_STATES[args["state"]]), None)
    level, muted = _read_volume(volume)
    if level != args.get("percent", level) or muted != MUTE_STATES.get(args.get("state"), muted):
        raise RuntimeError(f"回读与请求不符，实际音量 {level}%，静音 {muted}")
    return f"默认播放设备 {caption}，系统音量 {level}%，{'已静音' if muted else '未静音'}"


def perform(name: str, args: dict, stop: Event) -> str:
    """Run on a gateway worker. No desktop input, recording or device switching."""
    _validate(name, args)
    _check_cancelled(stop)
    if name != "list_devices":
        return _volume(args, stop)
    kinds = KINDS[:-1] if args["kind"] == "all" else (args["kind"],)
    descriptions = []
    for kind in kinds:
        _check_cancelled(stop)
        descriptions.append(_inventory(kind))
    return "；".join(descriptions)


if __name__ == "__main__":
    print(perform("get_volume", {}, Event()))
    print(perform("list_devices", {"kind": "all"}, Event()))
