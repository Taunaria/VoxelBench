"""Cross-check an imported VoxelNexus --smoke file using only Python's standard library."""
import json
from pathlib import Path
from statistics import median
import sys

source, report_path = map(Path, sys.argv[1:])
assert source.read_bytes() == report_path.with_name("raw.jsonl").read_bytes()
records = [json.loads(line) for line in source.read_bytes().splitlines()]
assert len(records) == 34 and records[0]["smoke"] and records[-1]["record"] == "finished"
rows = {(r["pattern"], r["mode"]): r for r in records[1:-1] if r["unit"] == "chunk"}
assert len(rows) == 16
report = report_path.read_text(encoding="utf-8").splitlines()
assert sum("Zeitverhältnis" in line for line in report) == 8


def check_metrics(row, line):
    assert row["edge"] == 8 and row["type"] == "uint32"
    samples = row["samples"]
    assert len(samples) == 5 and "n=5 |" in line
    ns = median(s["nanoseconds"] for s in samples)
    allocated = median(s["allocatedBytes"] for s in samples)
    assert f"{ns:.3f} ns/Chunk | {allocated:.3f} B/Chunk" in line
    assert f"RSS {row['peakResidentBytes']} B" in line
    return ns


for pattern in ("Homogeneous", "Random"):
    for mode in ("ToFlex", "ToFull", "FullRoundtrip", "FlexRoundtrip"):
        prefix = f"8³ {pattern} uint32 {mode} |"
        i, = (i for i, line in enumerate(report) if line.startswith(prefix))
        opt = check_metrics(rows[pattern, mode], report[i + 1])
        naive = check_metrics(rows[pattern, "Naive" + mode], report[i + 2])
        ratio = f"{naive / opt:.3f}" if opt else "n/a (Nenner 0)"
        assert report[i + 3].endswith("naiv/optimiert = " + ratio)
        print(pattern, mode, naive, "/", opt, "=", ratio)
