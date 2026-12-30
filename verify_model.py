"""Validate GGUF component sizes and optional local hashes. O(total bytes), O(1) buffer."""
import argparse
import hashlib
import json
from pathlib import Path

MANIFEST = Path(__file__).with_name("model-manifest.json")
CHUNK_BYTES = 4 * 1024 * 1024


def digest_file(path: Path) -> str:
    """Read a single GGUF incrementally without mapping the entire file."""
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(CHUNK_BYTES), b""):
            digest.update(chunk)
    return digest.hexdigest()


def check_model(folder: Path, full: bool) -> int:
    """Check only files from the tracked manifest, reporting all missing components."""
    failures = 0
    entries = json.loads(MANIFEST.read_text(encoding="utf-8-sig"))
    for name, (length, digest) in entries.items():
        path = folder / name
        matches = path.is_file() and path.stat().st_size == length
        if matches and full:
            matches = digest_file(path) == digest
        print("OK" if matches else "CHECK", name)
        failures += int(not matches)
    return int(failures != 0)


def main() -> int:
    """Validate sizes by default. Pass --sha256 for full content checks."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--sha256", action="store_true")
    options = parser.parse_args()
    return check_model(options.folder, options.sha256)


if __name__ == "__main__":
    raise SystemExit(main())
