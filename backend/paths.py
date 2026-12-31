"""Resolve machine settings relative to the source tree. O(1) path lookups."""
import json
import os
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
LOCAL = ROOT / ".eiko.local.json"


def read_setting(variable: str, key: str) -> str:
    """Environment overrides optional, untracked per-machine settings."""
    if os.environ.get(variable):
        return os.environ[variable]
    if not LOCAL.exists():
        return ""
    return json.loads(LOCAL.read_text(encoding="utf-8-sig")).get(key, "")


MAP_ROOT = (ROOT / (read_setting("EIKO_RESEARCH_MAP", "researchMap") or "research_map")).resolve()
DISTRO = read_setting("EIKO_DISTRO", "distro")
