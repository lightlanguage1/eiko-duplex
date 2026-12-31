"""Session-owned, immutable file versions. O(characters + cells) per document operation."""
import csv
import hashlib
import io
import re
import uuid
from importlib.util import find_spec
from pathlib import Path
from threading import Event

from backend.native_apps import MAX_CHARS, OUTPUT, check_cancel
from backend.operations import schema

MAX_ROWS = 200
MAX_COLUMNS = 50
MAX_BYTES = 1024 * 1024
MAX_STEM = 80
TEXT = {"type": "string"}
FORMATS = [".txt", ".md"] + ([".docx"] if find_spec("docx") else [])
SNAPSHOT = re.compile(r" · 快照 ([0-9a-f]{32}\.txt)\Z")
LABELS = dict(create_sheet="新建表格", create_document="新建文档", list_files="列出本次文件",
              read_file="回读文件", revise_file="另存修改版")
TOOLS = [
    schema("create_sheet", "新建本地 XLSX，首行列名，英文逗号分列，换行分行。", {"csv": TEXT}),
    schema("create_document", "仅用户明确要求独立文档时使用。不要为应用编辑另存。只给文件名和正文。支持 " + "、".join(FORMATS),
           {"filename": TEXT, "text": TEXT}),
    schema("list_files", "列出本次会话创建的文件及版本。", {}),
    schema("read_file", "用列表中的完整文件名回读本次文件。表格返回 CSV。", {"file": TEXT}),
    schema("revise_file", "仅用户要求修改文件时，替换文件中唯一片段并另存，表格仅修改单元格内文字。",
           {"file": TEXT, "old": TEXT, "new": TEXT}),
]
FIELDS = {entry["function"]["name"]: entry["function"]["parameters"]["properties"] for entry in TOOLS}
Contents = str | list[list[str]]


def validate_arguments(name: str, arguments: dict) -> None:
    """Accept only the declared, bounded text fields."""
    if name not in FIELDS or arguments.keys() != FIELDS[name].keys():
        raise ValueError("文件操作参数不完整")
    for key, value in arguments.items():
        if not isinstance(value, str) or len(value) > MAX_CHARS or "\0" in value:
            raise ValueError("文件参数格式错误或过长")
        if not value.strip() and key != "new":
            raise ValueError("缺少参数 " + key)


def validate_filename(filename: str) -> str:
    """Reject paths, Windows device names, streams and ambiguous filenames."""
    if not re.fullmatch(r"[\w -]+(?:\.[\w -]+)*", filename) or filename != filename.strip():
        raise ValueError("请只提供文件名，不含路径或特殊符号")
    path = Path(filename)
    if path.is_reserved() or len(path.stem) > MAX_STEM or path.suffix.lower() not in FORMATS:
        raise ValueError("请使用短文件名和以下扩展名 " + "、".join(FORMATS))
    return filename


def parse_rows(source: str) -> list[list[str]]:
    """Parse CSV with quoted, multiline cells and enforce worksheet limits."""
    try:
        rows = list(csv.reader(io.StringIO(source), strict=True))
    except csv.Error as error:
        raise ValueError("CSV 格式错误") from error
    if not 0 < len(rows) <= MAX_ROWS or any(not 0 < len(row) <= MAX_COLUMNS for row in rows):
        raise ValueError("表格需有 1 至 200 行，每行 1 至 50 列")
    return rows


def render_contents(contents: Contents) -> str:
    """Represent literal cells as escaped CSV for the model."""
    if isinstance(contents, str):
        return contents
    stream = io.StringIO()
    csv.writer(stream, lineterminator="\n").writerows(contents)
    return stream.getvalue().removesuffix("\n")


def revise_contents(contents: Contents, old: str, new: str) -> Contents:
    """Change a unique literal without allowing changes to CSV structure."""
    values = [contents] if isinstance(contents, str) else [value for row in contents for value in row]
    if sum(value.count(old) for value in values) != 1:
        raise ValueError("请提供仅出现一次的原文片段")
    if isinstance(contents, str):
        return contents.replace(old, new)
    return [[value.replace(old, new) for value in row] for row in contents]


def encode_sheet(rows: list[list[str]]) -> bytes:
    """Force string cells, including formula-like input."""
    from openpyxl import Workbook

    workbook = Workbook()
    for i, row in enumerate(rows, 1):
        for j, value in enumerate(row, 1):
            workbook.active.cell(i, j, value).data_type = "s"
    stream = io.BytesIO()
    workbook.save(stream)
    return stream.getvalue()


def decode_sheet(payload: bytes) -> list[list[str]]:
    """Read the actual serialized worksheet and reject formulas."""
    from openpyxl import load_workbook

    workbook = load_workbook(io.BytesIO(payload))
    try:
        rows = []
        for row in workbook.active.rows:
            if any(cell.data_type == "f" for cell in row):
                raise ValueError("表格含公式，无法读取")
            rows.append([cell.value or "" for cell in row if cell.value is not None or cell.data_type != "n"])
        return rows
    finally:
        workbook.close()


def encode_document(extension: str, contents: Contents) -> bytes:
    """Serialize a bounded plain document or worksheet."""
    if not isinstance(contents, str):
        return encode_sheet(contents)
    if extension != ".docx":
        return contents.encode("utf-8-sig")
    from docx import Document

    document = Document()
    for paragraph in contents.split("\n"):
        document.add_paragraph(paragraph)
    stream = io.BytesIO()
    document.save(stream)
    return stream.getvalue()


def decode_document(extension: str, payload: bytes) -> Contents:
    """Extract content from a verified session file."""
    if extension == ".xlsx":
        return decode_sheet(payload)
    if extension == ".docx":
        from docx import Document

        document = Document(io.BytesIO(payload))
        return "\n".join(paragraph.text for paragraph in document.paragraphs)
    return payload.decode("utf-8-sig").replace("\r\n", "\n").replace("\r", "\n")


def read_payload(path: Path) -> bytes:
    """Read a bounded regular file under the fixed output directory."""
    if path.resolve() != path or not path.is_file():
        raise ValueError("文件路径已变化或文件不存在")
    with path.open("rb") as stream:
        payload = stream.read(MAX_BYTES + 1)
    if len(payload) > MAX_BYTES:
        raise ValueError("文件过大")
    return payload


def write_version(filename: str, payload: bytes, stop: Event, versioned: bool) -> Path:
    """Create exclusively, retaining the requested name when available."""
    OUTPUT.mkdir(exist_ok=True)
    if OUTPUT.resolve() != OUTPUT:
        raise ValueError("输出目录已重定向")
    path = OUTPUT / filename
    if versioned or path.exists() or path.is_symlink():
        path = path.with_name(f"{path.stem[:MAX_STEM]}_{uuid.uuid4().hex}{path.suffix}")
    check_cancel(stop)
    with path.open("xb") as stream:
        stream.write(payload)
    return path


class Artifacts:
    """Keep a session-local allowlist of exact filenames and verified file digests."""

    def __init__(self) -> None:
        """Start with no access to files from earlier sessions."""
        self._digests: dict[str, bytes] = {}

    @property
    def names(self) -> list[str]:
        """List session files in creation order."""
        return list(self._digests)

    def register_snapshot(self, detail: str) -> None:
        """Register only the final GUID from a trusted native edit receipt."""
        match = SNAPSHOT.search(detail)
        if match:
            filename = match.group(1)
            payload = read_payload(OUTPUT / filename)
            self._digests.setdefault(filename, hashlib.sha256(payload).digest())

    def _read_file(self, filename: str) -> Contents:
        """Check membership before filesystem access and integrity before decoding."""
        if filename not in self._digests:
            raise ValueError("请从本次会话文件列表选择文件")
        path = OUTPUT / filename
        payload = read_payload(path)
        if hashlib.sha256(payload).digest() != self._digests[filename]:
            raise ValueError("文件已被外部修改，请重新创建")
        return decode_document(path.suffix.lower(), payload)

    def _create_file(self, filename: str, contents: Contents, stop: Event) -> str:
        """Publish a new filename only after byte and content verification."""
        if isinstance(contents, str):
            contents = contents.replace("\r\n", "\n").replace("\r", "\n")
        if len(render_contents(contents)) > MAX_CHARS:
            raise ValueError("文件内容过长")
        extension = Path(filename).suffix.lower()
        payload = encode_document(extension, contents)
        path = write_version(filename, payload, stop, filename in self._digests)
        saved = read_payload(path)
        if saved != payload or decode_document(extension, saved) != contents:
            raise ValueError("文件回读不一致")
        self._digests[path.name] = hashlib.sha256(saved).digest()
        summary = "" if isinstance(contents, str) else f"{len(contents)} 行 × {max(map(len, contents))} 列 "
        return f"已回读 {summary}· {path}"

    def perform(self, name: str, args: dict, stop: Event) -> str:
        """Dispatch one bounded operation without accepting an arbitrary path."""
        check_cancel(stop)
        validate_arguments(name, args)
        if name == "list_files":
            return "\n".join(self.names) or "本次会话暂无文件"
        if name == "create_document":
            return self._create_file(validate_filename(args["filename"]), args["text"], stop)
        if name == "create_sheet":
            return self._create_file(uuid.uuid4().hex + ".xlsx", parse_rows(args["csv"]), stop)
        contents = self._read_file(args["file"])
        if name == "read_file":
            return render_contents(contents)
        revised = revise_contents(contents, args["old"], args["new"])
        return self._create_file(args["file"], revised, stop)
