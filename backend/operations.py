"""Bounded local operations, no arbitrary paths or command lines. O(cells + characters)."""
import csv
import json
import subprocess
import uuid
import psutil
from backend.native_apps import OUTPUT, MAX_CHARS


def usage() -> dict:
    """Read hardware counters only, without any information from user documents."""
    ram = psutil.virtual_memory()
    fields = "name,memory.used,memory.total,utilization.gpu"
    args = ["nvidia-smi", "--query-gpu="+fields, "--format=csv,noheader,nounits"]
    gpus = []
    try:
        stats = subprocess.check_output(args, timeout=3, creationflags=subprocess.CREATE_NO_WINDOW)
        for row in csv.reader(stats.decode().splitlines(),skipinitialspace=True):
            name,used,total,util=row
            gpus.append(dict(name=name,used=int(used),total=int(total),util=int(util)))
    except (OSError, ValueError, subprocess.SubprocessError):
        gpus = []
    return dict(gpus=gpus,ram_total=round(ram.total/2**30,2),
                ram_used=round((ram.total-ram.available)/2**30,2))


def describe_usage() -> str:
    """Keep the spoken receipt brief."""
    stats=usage()
    rows=[f"{gpu['name']} 显存 {gpu['used']} MiB，利用率 {gpu['util']}%" for gpu in stats["gpus"]]
    rows.append(f"系统内存 {stats['ram_used']} / {stats['ram_total']} GiB")
    return "；".join(rows)


def write_sheet(text: str) -> str:
    """Write literal cells, verify types and read the XLSX back without opening WPS."""
    from openpyxl import Workbook, load_workbook
    rows=list(csv.reader(text.splitlines()))
    if not rows or any(not row for row in rows) or len(rows)>200 or max(map(len,rows))>50:
        raise ValueError("表格数据无效")
    OUTPUT.mkdir(exist_ok=True)
    path=OUTPUT/(uuid.uuid4().hex+".xlsx")
    book=Workbook()
    for i,row in enumerate(rows,1):
        for j,value in enumerate(row,1):
            cell=book.active.cell(i,j,value)
            cell.data_type="s"
    with path.open("xb") as output:
        book.save(output)
    copy=load_workbook(path)
    for i,row in enumerate(rows,1):
        for j,value in enumerate(row,1):
            cell=copy.active.cell(i,j)
            if cell.data_type=="f" or (cell.value or "")!=value:
                raise ValueError("表格复核不一致")
    copy.close()
    return f"已回读 {len(rows)} 行 × {max(map(len,rows))} 列 · {path}"


def schema(name: str, description: str, fields: dict) -> dict:
    """Build the native MiniCPM function definition."""
    params=dict(type="object",properties=fields,required=list(fields))
    return dict(type="function",function=dict(name=name,description=description,parameters=params))
