"""Export anonymous numerical counters and recalculate descriptive statistics. O(n log n), O(n)."""
from __future__ import annotations

import argparse
import csv
import json
import math
import re
from pathlib import Path
from statistics import mean, median
from typing import Iterable, Sequence

ROOT = Path(__file__).resolve().parent
SPLIT_SECONDS = 2.0
UNIT_MS = 1000
GPU_HEADER = "segment,elapsed_ms,gpu,vram_mib,util_pct,power_w,system_used_gib"
UNIT_HEADER = "session,unit,wall_ms,queue_ms,non_spoken_steps"
REPLAY_HEADER = "case,input_s,prepare_s,first_text_s,first_audio_s,turn_s,output_s"
NUMBER = r"(\d+(?:\.\d+)?)"
UNIT_PATTERN = re.compile(r"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d,\d+ unit (\d+) wall="
                          + NUMBER + " queue=" + NUMBER + r" steps=(\d+)$")
TIMINGS = ("input_seconds", "load", "text", "audio", "turn", "duration")
DEVICES = {0: "RTX 3080", 1: "RTX 2080 Ti"}
Row = Sequence[float]


def numbers(values: Iterable[object]) -> list[float]:
    """Reject non-finite values and arbitrary text before writing counters."""
    result = [float(value) for value in values]
    if not all(math.isfinite(value) and value >= 0 for value in result):
        raise ValueError("Unexpected measurement")
    return result


def measurement_path(source: Path, filename: str) -> Path:
    """Use grouped measurements and accept prior standalone exports."""
    local=source/"benchmarks"/"local"/"results"/filename
    return local if local.is_file() else source/filename


def device_rows(source: Path) -> Iterable[Row]:
    """Remove absolute time and assign local acquisition segment indices."""
    segment, start, previous = 0, 0.0, 0.0
    with measurement_path(source,"resources.csv").open(encoding="utf-8-sig", newline="") as stream:
        for record in csv.reader(stream):
            stamp, device, memory, usage, power, system = numbers(record)
            if device not in DEVICES or usage > 100 or stamp < previous:
                raise ValueError("Invalid device index, utilization or sampling order")
            if not segment or stamp - previous > SPLIT_SECONDS:
                segment += 1
                start = stamp
            previous = stamp
            yield segment, round((stamp - start) * 1000), int(device), memory, usage, power, system


def unit_rows(source: Path) -> Iterable[Row]:
    """Ignore all log content except exact engine metric records."""
    session, previous = 0, -1
    with (source / "performance.log").open(encoding="utf-8-sig", errors="replace") as stream:
        for line in stream:
            match = UNIT_PATTERN.fullmatch(line.rstrip())
            if not match:
                continue
            index, wall, queue, steps = numbers(match.groups())
            if index == 0:
                session += 1
            elif index != previous + 1 or not session:
                raise ValueError("Incomplete sequence in performance log")
            previous = index
            yield session, int(index), wall, queue, int(steps)


def replay_rows(source: Path) -> Iterable[Row]:
    """Keep six whitelisted timings, never conversation text."""
    for case, name in enumerate(("voice", "screen"), 1):
        report = json.loads(measurement_path(source,f"{name}-result.json").read_text(encoding="utf-8-sig"))
        yield [case, *numbers(report[key] for key in TIMINGS)]


def export_csv(header: str, rows: Iterable[Row], filename: str) -> None:
    """Serialize numeric measurements with consistent line endings."""
    samples = list(rows)
    if not samples:
        raise ValueError(f"Empty measurement set for {filename}")
    with (ROOT / filename).open("w", encoding="utf8", newline="") as stream:
        writer = csv.writer(stream, lineterminator="\n")
        writer.writerow(header.split(","))
        writer.writerows(samples)


def read_csv(filename: str, header: str) -> list[list[float]]:
    """Validate the stored measurements without accessing the original logs."""
    with (ROOT / filename).open(encoding="utf8", newline="") as stream:
        reader = csv.reader(stream)
        if next(reader) != header.split(","):
            raise ValueError(f"Unexpected schema for {filename}")
        return [numbers(row) for row in reader]


def describe_devices(rows: list[list[float]]) -> None:
    """Show device-level peaks for every acquisition block and the complete sample."""
    print("segment gpu samples span_s peak_mib mean_util_pct peak_util_pct peak_power_w peak_system_gib")
    for segment in [0, *sorted({int(row[0]) for row in rows})]:
        for device in DEVICES:
            group = [row for row in rows if (not segment or row[0] == segment) and row[2] == device]
            if not group:
                continue
            _, times, _, memory, usage, power, system = zip(*group)
            span = (max(times) - min(times)) / 1000 if segment else "-"
            print(segment or "all", device, len(group), span, int(max(memory)), round(mean(usage), 2),
                  int(max(usage)), max(power), max(system))


def describe_units(rows: list[list[float]]) -> None:
    """Use nearest-rank P95 and a conventional median over all logged units."""
    print("sessions", len({row[0] for row in rows}))
    print("group counter count median_ms p95_ms max_ms above_1s")
    groups = {"all": rows, "steps=1": [row for row in rows if row[4] == 1],
              "steps>1": [row for row in rows if row[4] > 1]}
    for name, group in groups.items():
        if not group:
            continue
        for index, label in [(2, "wall"), (3, "queue")]:
            values = sorted(row[index] for row in group)
            upper = values[math.ceil(len(values) * 0.95) - 1]
            print(name, label, len(values), round(median(values), 3), round(upper, 3),
                  round(values[-1], 3), sum(value > UNIT_MS for value in values))


def describe_replays(rows: list[list[float]]) -> None:
    """Compare first packets with the WAV endpoint and final scheduled input frame."""
    print("case prepare_s input_s text_s audio_s turn_s output_s text_gap_s audio_gap_s audio_after_frame_s")
    for case, duration, prepare, text, audio, turn, output in rows:
        print(int(case), prepare, duration, text, audio, turn, output, round(text - duration, 3),
              round(audio - duration, 3), round(audio - math.ceil(duration), 3))


def main() -> None:
    """Recompute by default. Export only when explicit input log location is supplied."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--export-from", type=Path, help="Replace numeric CSVs using local measurement logs.")
    source = parser.parse_args().export_from
    if source:
        export_csv(GPU_HEADER, device_rows(source), "devices.csv")
        export_csv(UNIT_HEADER, unit_rows(source), "units.csv")
        export_csv(REPLAY_HEADER, replay_rows(source), "replays.csv")
    describe_devices(read_csv("devices.csv", GPU_HEADER))
    describe_units(read_csv("units.csv", UNIT_HEADER))
    describe_replays(read_csv("replays.csv", REPLAY_HEADER))


if __name__ == "__main__":
    main()
