"""Resolve UI Automation controls across ordered snapshots. O(nodes × depth) time, O(nodes) space."""
from dataclasses import dataclass

from backend.navigation_policy import is_navigation

Rows = list[dict]


@dataclass(frozen=True)
class ControlBinding:
    """Keep the original target and stable ancestor identities, never sibling ordering."""

    root: int
    parents: tuple[tuple, ...]
    target: dict
    number: int


def ancestor_path(rows: Rows, number: int) -> tuple[tuple, ...]:
    """Walk the provider's pre-order tree, rejecting malformed or cyclic parents."""
    path = []
    while number:
        row = rows[number - 1]
        parent = row["parent"]
        if type(parent) is not int or not 0 <= parent < number:
            raise ValueError("控件层级无效")
        if parent:
            ancestor = rows[parent - 1]
            path.append((ancestor["role"], tuple(ancestor["identity"]), ancestor["handle"],
                         ancestor.get("automation", "")))
        number = parent
    return tuple(path)


def bind_control(rows: Rows, number: int) -> ControlBinding:
    """Capture action identity before showing any approval or waiting for the user."""
    if type(number) is not int or not 1 <= number <= len(rows):
        raise ValueError("目标编号不在当前控件树中")
    return ControlBinding(rows[0]["handle"], ancestor_path(rows, number), dict(rows[number-1]), number)


def matching_controls(binding: ControlBinding, rows: Rows) -> list[int]:
    """Return candidates only inside the observed window and original parent path."""
    if not rows or binding.root != rows[0]["handle"]:
        return []
    original = binding.target
    fields = ("role", "handle", "automation")
    return [number for number, row in enumerate(rows, 1)
            if all(row.get(key) == original.get(key) for key in fields)
            and ancestor_path(rows, number) == binding.parents]


def relocate(binding: ControlBinding, rows: Rows) -> int:
    """Require exact identity for consequential actions, allow unique view-only replacement."""
    original = binding.target
    candidates = matching_controls(binding, rows)
    same_identity = [number for number in candidates
                     if rows[number-1]["identity"] == original["identity"]]
    if not same_identity and is_navigation(original["role"], original["label"]):
        same_identity = [number for number in candidates if rows[number-1]["label"] == original["label"]]
    if len(same_identity) != 1:
        raise ValueError("原控件不存在、父级变化或匹配不唯一")
    number = same_identity[0]
    target = rows[number-1]
    if target["label"] != original["label"] or target.get("selected") != original.get("selected"):
        raise ValueError("目标名称或选中状态已变化，原操作失效")
    return number


def readback(binding: ControlBinding, rows: Rows) -> str:
    """Describe only observed state changes. Disappearance does not prove success."""
    original = binding.target
    candidates = matching_controls(binding, rows)
    same = [rows[number-1] for number in candidates
            if rows[number-1]["identity"] == original["identity"]]
    if len(same) != 1:
        return "原控件无法唯一追踪，未验证操作结果"
    current = same[0]
    changes = [f"{key} {original.get(key)} → {current.get(key)}"
               for key in ("label", "selected", "enabled")
               if original.get(key) != current.get(key)]
    if changes:
        return "目标状态变化：" + "；".join(changes)
    return "目标状态无变化，未验证操作结果"
