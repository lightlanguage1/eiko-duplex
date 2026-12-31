"""Read a Windows GUI application catalog without launching targets.

Discovery costs O(registrations + shortcuts + candidate header bytes), with
O(candidates) memory. Matching is linear in the total catalog name length.
"""

import json
import logging
import os
import re
import subprocess
import unicodedata
import winreg
from collections.abc import Iterator
from itertools import chain
from pathlib import Path

Record = dict[str, str]
LOGGER = logging.getLogger(__name__)
SYSTEM = Path(os.environ["SystemRoot"]) / "System32"
POWERSHELL = SYSTEM / "WindowsPowerShell" / "v1.0" / "powershell.exe"
APP_PATHS = r"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths"
APPLICATIONS = r"SOFTWARE\Classes\Applications"
VIEWS = (winreg.KEY_WOW64_64KEY, winreg.KEY_WOW64_32KEY)
TIMEOUT_SECONDS = 12
PE_POINTER = 60
PE_HEADER_BYTES = 96
GUI_SUBSYSTEM = 2
DLL_FLAG = 0x2000
# Display translations never add executables to the discovered set.
TRANSLATIONS = {
    "et": ("WPS 表格", "WPS Excel", "金山表格"),
    "wps": ("WPS 文字", "金山文字", "WPS Writer"),
    "wpp": ("WPS 演示", "WPS PPT", "金山演示"),
    "code": ("Visual Studio Code", "VS Code"),
    "notepad": ("记事本", "notepad"),
    "mspaint": ("画图", "paint"),
    "charmap": ("字符映射表", "character map"),
    "calc": ("计算器", "calculator"),
    "winword": ("微软文字", "word"),
    "excel": ("微软表格", "excel"),
    "powerpnt": ("演示文稿", "powerpoint"),
    "snippingtool": ("截图工具", "snipping tool"),
    "wechat": ("微信", "wechat"),
    "weixin": ("微信", "weixin"),
    "feishu": ("飞书", "feishu"),
    "dingtalk": ("钉钉", "dingtalk"),
}
BLOCKED = re.compile(
    r"浏览器|磁盘|还原|系统设置|管理工具|管理器|控制面板|系统工具|命令提示|终端|脚本|注册表|远程桌面|"
    r"安装|卸载|修复|升级|更新|清理|重置|配置|管理员|驱动|安全中心|防火墙|关机|重启|"
    r"browser|chrome|firefox|opera(?:gx)?\b|edgewebview|msedge|iexplore|brave|vivaldi|"
    r"waterfox|chromium|safari|seamonkey|librewolf|yandex|360se|360chrome|sogouexplorer|"
    r"setup|install|unins|uninst|unwise|updat|upgrade|repair|cleanup|maintenance|"
    r"admin|elevat|debug|diagnos|powershell|terminal|command prompt|script|autohotkey|"
    r"autoit|shutdown|reboot|registry|regedit|driver|security|firewall|remote desktop|"
    r"tweak|unins|cleaner|partition|recovery|backup|elevation|system tools|管理控制台|service|daemon|helper|crash|handler|bootstrap|background|taskmgr|control panel|"
    r"diskpart|diskmgmt|taskschd|credential|system32[\\/]windowsPowerShell", re.I
)
BLOCKED_STEMS = re.compile(
    r"cmd|conhost|wt|pwsh|bash|sh|zsh|wsl.*|mintty|git-bash|explorer|shell.*|"
    r"python.*|pyw?|ruby.*|node.*|perl.*|javaw?|dotnet|lua.*|php.*|mshta|"
    r"rundll.*|reg.*|msiexec|control|mmc|mstsc|msconfig|msinfo32|cleanmgr|"
    r"taskkill|tasklist|runas|schtasks|eventvwr|perfmon|resmon|dcomcnfg|"
    r"odbcad32|compmgmtlauncher|computerdefaults|systemproperties.*|cert.*|"
    r"cmdkey|net.*|bcdedit|utilman|osk|magnify|narrator|optionalfeatures|"
    r"sdclt|recdisc|recoverydrive|wsreset|winver|dxdiag|dfrgui|quickassist|"
    r"windbg|winrm|wbem.*|disk.*|clean.*|taskschd.*|msra|odbc.*|iscsicpl|"
    r"verifier|systemreset|winhlp32|perf.*|winrs|lodctr|rstrui|slui|"
    r"useraccountcontrolsettings|compmgmt|comexp|sysprep|defrag|azman|"
    r"control.*|wusa|wuauclt|ftp|telnet|"
    r"printui|printmanagement|iexpress|msdt|rasphone|shellexperiencehost|"
    r"edge|arc|zen|iexplorer|tor|start|putty|ssh|winscp|teamviewer|anydesk", re.I
)
LOCAL_EXE = re.compile(r'[A-Za-z]:\\[^:"<>|?*\x00-\x1f]+\.exe', re.I)
OPEN_COMMAND = re.compile(r'(?:"([^"]+\.exe)"|([^"]+?\.exe))(?:\s+(?:"%[1l]"|%[1l]))?', re.I)
SHORTCUT_SCRIPT = r"""
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$shell = New-Object -ComObject WScript.Shell
$records = New-Object 'System.Collections.Generic.List[object]'
$forbiddenFlags = 0x20 -bor 0x1000
foreach ($folder in @('Programs','CommonPrograms')) {
    $root = [Environment]::GetFolderPath($folder)
    if (!$root -or $root -notmatch '^[A-Za-z]:\\') { continue }
    Get-ChildItem -LiteralPath $root -Filter '*.lnk' -File -Recurse -ErrorAction SilentlyContinue |
    ForEach-Object {
        $file = $_
        try {
            $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($file.FullName))
            try {
                if ($reader.ReadUInt32() -ne 76) { return }
                $reader.BaseStream.Position = 20
                if ($reader.ReadUInt32() -band $forbiddenFlags) { return }
            } finally { $reader.Dispose() }
            $link = $shell.CreateShortcut($file.FullName)
            if (!$link.Arguments -and $link.TargetPath -match '^[A-Za-z]:\\.*\.exe$') {
                $records.Add([pscustomobject]@{name=$file.BaseName;path=$link.TargetPath})
            }
        } catch { Write-Verbose $_.Exception.Message }
    }
}
ConvertTo-Json -InputObject $records.ToArray() -Compress
"""


def read_shortcuts() -> Iterator[Record]:
    """Use a fixed, no-profile COM reader. Never run a shortcut or its arguments."""
    try:
        output = subprocess.check_output(
            [str(POWERSHELL), "-NoProfile", "-NonInteractive", "-Command", SHORTCUT_SCRIPT],
            creationflags=subprocess.CREATE_NO_WINDOW, timeout=TIMEOUT_SECONDS,
            stderr=subprocess.PIPE, encoding="utf-8-sig",
        )
    except (OSError, subprocess.SubprocessError, UnicodeError) as error:
        LOGGER.warning("Start menu lookup failed: %s", type(error).__name__)
        return
    try:
        yield from json.loads(output)
    except json.JSONDecodeError:
        LOGGER.warning("Invalid shortcut metadata")


def read_registration(root: winreg.HKEYType, key: str, command: bool) -> str:
    """Extract an executable, discarding standard document placeholders only."""
    suffix = r"\shell\open\command" if command else ""
    with winreg.OpenKey(root, key + suffix) as entry:
        value, kind = winreg.QueryValueEx(entry, "")
    if kind not in (winreg.REG_SZ, winreg.REG_EXPAND_SZ):
        return ""
    value = os.path.expandvars(value.strip())
    if not command:
        return value[1:-1] if value.startswith('"') and value.endswith('"') else value
    match = OPEN_COMMAND.fullmatch(value)
    return (match[1] or match[2]) if match else ""


def read_entries(root: winreg.HKEYType, command: bool) -> Iterator[Record]:
    """Ignore inaccessible or incomplete registrations, including shell verbs."""
    for position in range(winreg.QueryInfoKey(root)[0]):
        try:
            key = winreg.EnumKey(root, position)
            if not key.lower().endswith(".exe"):
                continue
            path = read_registration(root, key, command)
            if path and Path(path).name.casefold() == key.casefold():
                yield {"name": Path(path).stem, "path": path}
        except OSError as error:
            LOGGER.debug("Skipped application entry: %s", error)


def read_registry() -> Iterator[Record]:
    """Limit registry discovery to machine-wide application registrations."""
    for view in VIEWS:
        for branch in (APP_PATHS, APPLICATIONS):
            try:
                with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, branch, 0, winreg.KEY_READ | view) as root:
                    yield from read_entries(root, branch == APPLICATIONS)
            except OSError as error:
                LOGGER.debug("Unavailable registration branch: %s", error)


def is_gui_binary(path: Path) -> bool:
    """Read the PE header without loading any code from the file."""
    with path.open("rb") as stream:
        if stream.read(2) != b"MZ":
            return False
        stream.seek(PE_POINTER)
        stream.seek(int.from_bytes(stream.read(4), "little"))
        header = stream.read(PE_HEADER_BYTES)
    if len(header) != PE_HEADER_BYTES or header[:4] != b"PE\0\0":
        return False
    flags = int.from_bytes(header[22:24], "little")
    subsystem = int.from_bytes(header[92:94], "little")
    return not flags & DLL_FLAG and subsystem == GUI_SUBSYSTEM


def validate_target(record: Record) -> Path | None:
    """Reject ambiguous path syntax, indirect targets and administrative tools."""
    raw_path = record["path"]
    if not LOCAL_EXE.fullmatch(raw_path) or BLOCKED.search(record["name"]):
        return None
    original = Path(raw_path)
    if ".." in original.parts or BLOCKED_STEMS.fullmatch(original.stem):
        return None
    try:
        resolved = original.resolve(strict=True)
        if resolved != original or BLOCKED.search(str(resolved)):
            return None
        if resolved.is_file() and is_gui_binary(resolved):
            return resolved
    except (OSError, RuntimeError) as error:
        LOGGER.debug("Skipped unavailable target: %s", error)
    return None


def installed_icons() -> Iterator[Record]:
    """Use local program registration metadata. Never invoke uninstall commands."""
    branch=r"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"
    for view in VIEWS:
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE,branch,0,winreg.KEY_READ|view) as root:
            for position in range(winreg.QueryInfoKey(root)[0]):
                try:
                    record=installed_record(root,winreg.EnumKey(root,position))
                    if record:
                        yield record
                except OSError as error:
                    LOGGER.debug("No application metadata: %s",error)


def installed_record(root: winreg.HKEYType,key: str) -> Record | None:
    """Keep only registered application icons which reference local GUI executables."""
    with winreg.OpenKey(root,key) as entry:
        title=winreg.QueryValueEx(entry,"DisplayName")[0]
        icon=winreg.QueryValueEx(entry,"DisplayIcon")[0]
    if not isinstance(icon,str) or not isinstance(title,str):
        return None
    path=re.sub(r",\s*-?\d+$","",icon.strip()).strip('"')
    if re.search(r"redistributable|framework|runtime|\bSDK\b|package cache|vcredist|vc_redist",title+" "+path,re.I):
        return None
    if not LOCAL_EXE.fullmatch(path) or not title.strip() or len(title)>96:
        return None
    return {"name":title,"path":path}


def discover() -> list[Record]:
    """Deduplicate by executable, preferring shortcut captions and local names."""
    catalog: dict[Path, Record] = {}
    for record in chain(read_shortcuts(), read_registry(),installed_icons()):
        if Path(record["path"]) in catalog:
            continue
        path = validate_target(record)
        if path is None or path in catalog:
            continue
        name = TRANSLATIONS.get(path.stem.casefold(), (record["name"],))[0]
        catalog[path] = {"name": name, "path": str(path)}
    return sorted(catalog.values(), key=lambda record: record["name"].casefold())


def normalize_name(name: str) -> str:
    """Keep punctuation such as the plus signs in Notepad++ significant."""
    return "".join(unicodedata.normalize("NFKC", name).casefold().split()).removesuffix(".exe")


def find(records: list[Record], query: str) -> list[Record]:
    """Return every exact match, or all partial candidates if no exact match exists."""
    phrase = normalize_name(query)
    if not phrase:
        return []
    exact: list[Record] = []
    partial: list[Record] = []
    for record in records:
        stem = Path(record["path"]).stem.casefold()
        aliases = (record["name"], stem, *TRANSLATIONS.get(stem, ()))
        names = {normalize_name(alias) for alias in aliases}
        if phrase in names:
            exact.append(record)
        elif any(phrase in name for name in names):
            partial.append(record)
    return exact or partial