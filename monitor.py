"""Sample actual board and host counters with one persistent nvidia-smi. O(samples)."""
import csv
from pathlib import Path
import sys
import psutil
import time
import subprocess

FIELDS = "index,memory.used,utilization.gpu,power.draw"
period_ms = 500


def monitor(seconds: int) -> None:
    """Append both device counters with timestamps to the measurement file."""
    args = ["nvidia-smi", "--query-gpu=" + FIELDS, "--format=csv,noheader,nounits", "-lms", str(period_ms)]
    folder=Path(__file__).resolve().parent / "benchmarks" / "local" / "results"
    folder.mkdir(parents=True,exist_ok=True)
    start = time.monotonic()
    query = subprocess.Popen(args, stdout=subprocess.PIPE, text=True, creationflags=subprocess.CREATE_NO_WINDOW)
    try:
        with open(folder/"resources.csv", "a", newline="") as output:
            writer = csv.writer(output)
            for line in query.stdout:
                values = [value.strip() for value in line.split(",")]
                memory = psutil.virtual_memory()
                used = round((memory.total - memory.available) / 2**30, 2)
                writer.writerow([round(time.time(), 3), *values, used])
                output.flush()
                if time.monotonic() - start > seconds:
                    break
    finally:
        query.terminate()
        query.wait()


if __name__ == "__main__":
    monitor(int(sys.argv[1]))
