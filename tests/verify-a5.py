"""Recompute the static and selected costs in one trusted A5 smoke archive."""
from hashlib import sha256
import json
from math import isclose
from pathlib import Path
from statistics import median
import sys

folder = Path(sys.argv[1])
raw = (folder / "a5.jsonl").read_bytes()
table = json.loads((folder / "summary.json").read_bytes())
assert table["RawSha256"] == sha256(raw).hexdigest()
assert table["Context"]["Profile"] == "a5-smoke-v1"
header, *trials, end = map(json.loads, raw.splitlines())
assert header["Context"]["RunId"] == table["Context"]["RunId"] == end["RunId"]
assert len(trials) == 72
probes = {(p["InputSha256"], p["Source"], p["Workload"]): p for p in (t["Probe"] for t in trials)}
assert len(probes) == len(trials)
training, test = table["Calibration"], table["Cases"]
assert len(training) == 30 and len(test) == 84
for field in ("Pattern", "InputSha256", "TraceSha256"):
    assert not {r[field] for r in training}.intersection(r[field] for r in test)
seen = set()
for row in test:
    key = row["Key"]
    index = row["InputSha256"], key["From"], key["Workload"]
    p = probes[index]
    seen.add((index, row["Return"]))
    assert p["VerifiedCells"] == 512 and p["Changes"] == key["Changes"]
    assert row["TraceSha256"] == p["TraceSha256"]
    assert not row["Prediction"]["Switch"] and row["Selected"]["Format"] == key["From"]
    allowed = {"FullBool", "Binary"} if key["Type"] == "bool" else {"FullUInt32", "Flex"}
    assert {row["FixedSource"]["Format"], row["FixedTarget"]["Format"]} == allowed
    target = ["Forward", "Access"] + (["Back"] if row["Return"] else [])
    for name, phases in (("FixedSource", ["Control"]), ("FixedTarget", target),
                         ("Selected", ["Analysis", "Control"])):
        for field, column, factor in (("Ticks", "Ns", 1e9 / p["Frequency"]), ("Bytes", "AllocatedBytes", 1)):
            values = [sum(pair[phase][field] for phase in phases) for pair in p["Samples"]]
            assert len(values) == 6 and isclose(row[name][column], median(values) * factor)
        path, limits = row[name], table["Limits"]
        if path["Fits"] is not None:
            assert path["Fits"] == all(path[k] <= limits[k] for k in ("HeldBytes", "PeakBytes"))
    fixed = [row["FixedSource"], row["FixedTarget"]]
    best = None if any(c["Fits"] is None for c in fixed) else min(
        (c for c in fixed if c["Fits"]), key=lambda c: c["Ns"], default=None)
    assert row["Best"] == (best and best["Format"])
    if best:
        assert isclose(row["ExtraNs"], row["Selected"]["Ns"] - best["Ns"])
assert len(seen) == len(test)
print("A5 smoke verified: 72 probes, 30 calibration trials, 42 test trials, 84 decisions.")
