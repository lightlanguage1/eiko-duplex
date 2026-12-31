"""Resolve UI Automation controls across ordered snapshots. O(nodes × depth) time, O(nodes) space."""
from dataclasses import dataclass, replace

from backend.navigation_policy import is_navigation

Rows = list[dict]


@dataclass(frozen=True)
class ControlBinding:
    """Keep the original target and stable ancestor identities, never sibling ordering."""

    root: int
    parents: tuple[tuple, ...]
    target: dict
    number: int
    inverse_labels: tuple[str, ...] = ()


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


def inverse_captions(target: dict) -> tuple[str, ...]:
    """Recognize explicit opposite states only for known view-only Chinese toggles."""
    label = target["label"]
    if not is_navigation(target["role"], label):
        return ()
    action, separator, state = label.replace(",", "，").partition("，")
    if action.startswith(("折叠", "收起")) and state == "已展开":
        return tuple("展开" + action[2:] + separator + end for end in ("已折叠", "已收起"))
    if action.startswith("展开") and state in ("已折叠", "已收起"):
        return tuple(start + action[2:] + separator + "已展开" for start in ("折叠", "收起"))
    return ()


def bind_control(rows: Rows, number: int) -> ControlBinding:
    """Capture action identity before showing any approval or waiting for the user."""
    if type(number) is not int or not 1 <= number <= len(rows):
        raise ValueError("目标编号不在当前控件树中")
    binding = ControlBinding(rows[0]["handle"], ancestor_path(rows, number), dict(rows[number-1]), number)
    inverse = inverse_captions(binding.target)
    if not inverse:
        return binding
    family = {binding.target["label"].replace(",", "，"), *inverse}
    matches = [index for index in matching_controls(binding, rows)
               if rows[index-1]["label"].replace(",", "，") in family]
    return replace(binding, inverse_labels=inverse) if matches == [number] else binding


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


def replacement_caption(binding: ControlBinding, rows: Rows, candidates: list[int]) -> str:
    """Require a unique opposite state at the original location under the same parent."""
    original = binding.target
    if not binding.inverse_labels or not original.get("bounds"):
        return ""
    family = {original["label"].replace(",", "，"), *binding.inverse_labels}
    matches = [rows[index-1] for index in candidates
               if rows[index-1]["label"].replace(",", "，") in family]
    if len(matches) != 1:
        return ""
    current = matches[0]
    if not current.get("identity") or not current["enabled"] or current.get("bounds") != original["bounds"]:
        return ""
    if current["label"].replace(",", "，") in binding.inverse_labels:
        return current["label"]
    return ""


def readback(binding: ControlBinding, rows: Rows) -> str:
    """Describe only observed state changes. Disappearance does not prove success."""
    original = binding.target
    candidates = matching_controls(binding, rows)
    same = [rows[number-1] for number in candidates
            if rows[number-1]["identity"] == original["identity"]]
    if not same:
        caption = replacement_caption(binding, rows, candidates)
        if caption:
            return f"目标状态变化：同位置出现反向控件 {original['label']} → {caption}"
    if len(same) != 1:
        return "原控件无法唯一追踪，未验证操作结果"
    current = same[0]
    changes = [f"{key} {original.get(key)} → {current.get(key)}"
               for key in ("label", "selected", "enabled")
               if original.get(key) != current.get(key)]
    if changes:
        return "目标状态变化：" + "；".join(changes)
    return "目标状态无变化，未验证操作结果"
