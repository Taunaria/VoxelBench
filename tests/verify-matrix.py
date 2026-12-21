"""Independently verify one real --matrix import against its original files."""
from datetime import datetime
from hashlib import sha256
from itertools import product
import json
from pathlib import Path
from statistics import median, stdev
import sys

source, report_path = map(Path, sys.argv[1:])
raw = report_path.parent / "raw"
report = report_path.read_text(encoding="utf-8")
assert "12/12 gültige Paare" in report and "Diagnose" in report
assert len(list(source.iterdir())) == len(list(raw.iterdir())) == 36
for original in source.iterdir():
    assert original.read_bytes() == (raw / original.name).read_bytes()

blocks = report.split("Rohdaten: raw/")[1:]
assert len(blocks) == 12
runs, intervals = set(), []
for edge, pattern in product((8, 16), ("Sparse", "Checkerboard")):
    # Original offset 0, x varies fastest. The coordinate stream wraps at volume.
    cells = [((31*x + 17*y + 13*z) % 19 == 0 if pattern == "Sparse" else (x+y+z) % 2 == 0)
             for z, y, x in product(range(edge), repeat=3)]
    queries = [cells[i % len(cells)] for i in range(1024)]
    size = f"{edge}x{edge}x{edge}"
    for op, value in (("IsSet", sum(queries)), ("CountSetBits", sum(cells)),
                      ("CountClearBits", cells.count(False))):
        name = f"{size}-{pattern}-{op}.json"
        block, = (b for b in blocks if b.startswith(name + " "))
        check = json.loads((raw / (name + ".check.json")).read_bytes())
        data = (raw / name).read_bytes()
        log = (raw / (name + ".log")).read_bytes()
        assert sha256(data).hexdigest() == check["Sha256"] in block
        assert sha256(log).hexdigest() == check["LogSha256"]
        assert (check["SizeLabel"], check["Pattern"], check["Operation"]) == (size, pattern, op)
        assert check["Binary"] == check["Full"] == value
        assert check["CellsChecked"] == len(cells) and check["QueriesChecked"] == 1024
        runs.add(check["RunId"])
        intervals.append(tuple(datetime.fromisoformat(check[k]) for k in ("StartedUtc", "FinishedUtc")))
        if op == "IsSet":
            assert f"{min(1024, len(cells))}/{len(cells)} Zellen" in block
        for warning in ("MinIterationTime", "Failed to set up high priority"):
            if warning.encode() in log:
                assert warning in block
        unit = "1024 Abfragen" if op == "IsSet" else "Chunk"
        rows = json.loads(data)["Benchmarks"]
        assert sorted(r["Method"] for r in rows) == ["Binary_" + op, "Full_" + op]
        for row in rows:
            samples = [m["Nanoseconds"] / m["Operations"] for m in row["Measurements"]
                       if (m["IterationMode"], m["IterationStage"]) == ("Workload", "Result")]
            line, = (s for s in block.splitlines() if s.startswith("  " + row["Method"] + " |"))
            allocated = row["Memory"]["BytesAllocatedPerOperation"]
            assert f"n={len(samples)} | Median {median(samples):.3f} ns/{unit}" in line
            assert f"Standardabweichung {stdev(samples):.3f} ns/{unit}" in line
            assert f"allokiert {allocated} B/{unit}" in line
            print(edge, pattern, row["Method"], value, samples, allocated)

intervals.sort()
assert len(runs) == 1 and all(a < b for a, b in intervals)
assert all(a[1] <= b[0] for a, b in zip(intervals, intervals[1:]))
print("Verified 12 serial pairs, 24 methods and 36 files.")
