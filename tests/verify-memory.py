"""Cross-check a real, complete P5 archive using only the Python standard library."""
from collections import defaultdict
from datetime import datetime
from hashlib import sha256
from itertools import product
import json
from math import isclose
from pathlib import Path
from statistics import median, stdev
import sys

source, report = map(Path, sys.argv[1:])
summary = json.loads((report.parent / "summary.json").read_bytes())
data = source.read_bytes()
assert (report.parent / "memory.jsonl").read_bytes() == data
assert sha256(data).hexdigest() == summary["Sha256"] in report.read_text(encoding="utf-8")
header, *rows, footer = map(json.loads, data.splitlines())
assert header["Profile"] == "memory-v1"
assert header["RunId"] == footer["RunId"] == summary["Context"]["RunId"]
assert len(rows) == len({row["ProcessId"] for row in rows}) == 360
patterns = ("Air", "Homogeneous", "ThinWalls", "Opening", "Destroyed", "Organic", "Checkerboard", "Random")
keys = set(product((8, 16), ("Sparse", "Checkerboard"), ("Binary", "FullBool")))
keys.update(product((8, 16, 32, 64), patterns, ("FullUInt32", "Flex")))
assert len(summary["Cases"]) == len(keys) == 72
samples = defaultdict(list)
previous = datetime.fromisoformat(header["StartedUtc"])
for row in rows:
    assert row["RunId"] == header["RunId"]
    assert previous <= datetime.fromisoformat(row["StartedUtc"]) < datetime.fromisoformat(row["EndedUtc"])
    previous = datetime.fromisoformat(row["EndedUtc"])
    assert row["Control"]["Allocated"] == row["Control"]["Held"] == 64 * (4096 + 24)
    assert row["AccessBytes"]["Empty"] == 0
    samples[row["Edge"], row["Pattern"], row["Variant"]].append(row)
assert previous <= datetime.fromisoformat(footer["EndedUtc"])

checked = 0
for case in summary["Cases"]:
    edge, pattern, variant = key = case["Edge"], case["Pattern"], case["Variant"]
    keys.remove(key)
    assert [r["Series"] for r in samples[key]] == [1, 2, 3, 4, 5]
    assert not case["Warnings"]
    cells = edge ** 3
    width = 1 if variant in ("Binary", "FullBool") else 4
    if width == 1:
        assert case["Occupied"] == sum((31*x + 17*y + 13*z) % 19 == 0 if pattern == "Sparse"
                                       else (x+y+z) % 2 == 0 for x, y, z in product(range(edge), repeat=3))
    if pattern in ("Air", "Homogeneous"):
        assert case["Occupied"] == (0 if pattern == "Air" else cells)
    values = defaultdict(list)
    for row in samples[key]:
        s, n = row["Storage"], row["N"]
        assert s["Occupied"] == case["Occupied"]
        first = (s["Single"] - s["Empty"]) / n
        second = (s["Both"] - s["Single"]) / n
        assert first > 0 and abs(second - first) <= first * .05
        assert abs(s["Released"] - s["Empty"]) <= n * first * .05
        buffer = s["PayloadBytes"] - width * s["Nodes"]
        if variant != "Flex":
            assert buffer == (cells // 8 if variant == "Binary" else width * cells)
        elif pattern in ("Air", "Homogeneous"):
            assert buffer == 0 and s["Nodes"] == 1
        sizes = dict(Dense=width*cells, Payload=s["PayloadBytes"], Base=width*s["Nodes"],
                     ChildReferences=s["ChildSlots"]*8, ValueBuffer=buffer, RetainedEstimate=(first+second)/2,
                     Create=(s["FirstAllocated"]/n + s["SecondAllocated"]/n)/2)
        assert sizes["RetainedEstimate"] <= sizes["Create"]
        for name, value in sizes.items():
            values[name, "B/Chunk"].append(value)
            values[name, "B/Zelle"].append(value/cells)
        for op, value in row["AccessBytes"].items():
            if op != "Empty":
                values[op, "B/Aufruf"].append(value)
                if op.startswith(("IsSet", "Read", "Write")):
                    values[op, "B/Zugriff"].append(value/(1024 if op == "IsSet" else 4096))
        values["PeakRss", "B/Prozess"].append(row["PeakRssBytes"])
    for metric in case["Metrics"]:
        nums = values.pop((metric["Name"], metric["Unit"]))
        assert metric["N"] == len(nums) == 5 and median(nums) == metric["Median"]
        assert isclose(stdev(nums), metric["SD"], rel_tol=1e-10)
        checked += 1
    assert not values
assert not keys
print(f"Verified 360 serial processes, 72 cases, {checked} medians and sample deviations.")
