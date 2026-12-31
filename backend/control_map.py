"""Apply the OpenSkydive geometry and label filters to owned controls. O(n²), n<=64."""
import json
import subprocess
from pathlib import Path

BRIDGE=Path(__file__).resolve().parents[1] / "skydive" / "controls.js"
TIMEOUT=3

def bounds(rect: tuple) -> dict:
    """Translate device bounds into the OpenSkydive snapshot format."""
    left,top,right,bottom=rect
    return dict(x=left,y=top,width=right-left,height=bottom-top)

def map_buttons(view: tuple,label: str="") -> dict:
    """Expose only observable private labels and coordinates, never handles."""
    _,rect,rows=view
    controls=[dict(id=str(i),role=role,name=name,**bounds(area))
              for i,(_,role,name,area) in enumerate(rows,1) if role=="button" and name]
    if not controls:
        return dict(controls=[],selected=None)
    snapshot=dict(bounds=bounds(rect),controls=controls,label=label)
    reply=subprocess.run(["node",str(BRIDGE)],input=json.dumps(snapshot),text=True,
        encoding="utf-8",capture_output=True,check=True,timeout=TIMEOUT,
        creationflags=subprocess.CREATE_NO_WINDOW)
    return json.loads(reply.stdout)

def target_button(view: tuple,label: str) -> dict:
    """Reject absent, ambiguous and overlapping labels instead of guessing."""
    target=map_buttons(view,label)["selected"]
    if not target:
        raise ValueError("按钮不存在或不唯一，请重新观察并核对名称")
    return target
