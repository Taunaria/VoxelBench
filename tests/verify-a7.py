"""Recompute the control decisions and exhaustively score all 512 possible paths."""
from hashlib import sha256
from itertools import product
import json
from pathlib import Path
from statistics import median, stdev
import sys

if not __debug__:
    raise RuntimeError("Run without -O")
root = Path(sys.argv[1])
raw = (root / "a7.jsonl").read_bytes()
summary = json.loads((root / "summary.json").read_bytes())
header, *runs, end = map(json.loads, raw.splitlines())
assert header["Profile"] == "a7-smoke-v1" and header["RunId"] == end["RunId"]
assert sha256((root / "a5.jsonl").read_bytes()).hexdigest() == header["Calibration"]
assert summary["Context"] == {**header, **end, "A5Profile": "a5-smoke-v1", "RawSha256": sha256(raw).hexdigest()}
formats = {"FullBool": "Binary", "Binary": "FullBool", "FullUInt32": "Flex", "Flex": "FullUInt32"}
modes = ["Fest", "A5", "Sofort", "S", "D", "N", "SD", "SN", "DN", "SDN"]
counts = {"Pendel": [3, 5]*4+[3], "Grenze": [2, 6]*4+[2], "Stabil": [0]*9, "Vielfalt": [8]*9, "Sprung": [0]*2+[8]*4+[0]*3}
cases = iter(summary["Cases"])
last = header["StartedUtc"]
cells = switches = steps = 0
hashes = {}


def cost(path, active, is_static, spreads):
    total = 0
    for target, delta in zip(path, spreads, strict=True):
        total += 100 + delta*target + 2*(active != target) + (not is_static)
        active = target
    return total


for (n, initial, scenario), run in zip(product((8, 16), formats, counts), runs, strict=True):
    assert last <= run["StartedUtc"] < run["EndedUtc"] <= end["EndedUtc"]
    last = run["EndedUtc"]
    p = run["Probe"]
    mask = initial in ("FullBool", "Binary")
    kind = "bool" if mask else "uint32"
    assert (p["Edge"], p["Type"], p["Start"], p["Scenario"]) == (n, kind, initial, scenario)
    assert p["Calibration"] == header["Calibration"] and p["A5Profile"] == "a5-smoke-v1"
    assert p["VerifiedCellsPerStep"] == n**3 and len(p["Reads"]) == 1024 and p["Seed"] == 1098
    trace = json.dumps(dict(edits=p["Steps"], reads=p["Reads"]), separators=(",", ":")).encode()
    assert sha256(trace).hexdigest() == p["TraceSha256"] == hashes.setdefault((n, kind, scenario), p["TraceSha256"])
    data = [0]*n**3
    spreads = []
    for edit, marked in zip(p["Steps"], counts[scenario], strict=True):
        for w in edit["Writes"]:
            assert w["Write"] and 0 <= w["Index"] < n**3
            data[w["Index"]] = w["Value"]
        assert set(data) <= ({0, 1} if mask else {1, 2, 2**32-1})
        assert data[:8].count(1 if mask else 2**32-1) == marked
        spreads.append((4-marked)*10)
    full = initial.startswith("Full")
    best = min(cost(path, full, all(x == full for x in path), spreads) for path in product([True, False], repeat=9))
    group = []
    for mode, variant in zip(modes, p["Variants"], strict=True):
        case = next(cases)
        group.append(case)
        assert case["Mode"] == mode == variant["Mode"] and case["Scenario"] == scenario
        assert (case["Edge"], case["Type"], case["Start"]) == (n, kind, initial)
        assert case["PeakRssBytes"] == run["PeakRssBytes"] and case["OverBudget"] == 0
        assert len(variant["Trials"]) == 3
        cpu, times, ticks = [], [], []
        for t in variant["Trials"]:
            active, previous, delayed = initial, -3, 0
            path, changed = [], []
            for i, (row, delta) in enumerate(zip(t["Rows"], spreads, strict=True)):
                assert row["Source"] == active and row["Spread"] == delta
                source = active.startswith("Full")
                net = (delta if source else -delta) - 5
                rules = "" if mode == "Sofort" else mode
                swap = (mode not in ("Fest", "A5") and net > 0 and
                        ("D" not in rules or i-previous >= 3) and ("N" not in rules or net > 12) and
                        ("S" not in rules or net > ((100+delta)*0.10 if source else 18)))
                assert swap == row["Attempt"] == row["Changed"]
                if swap:
                    changed.append(i+1)
                    active, previous = formats[active], i
                    switches += 1
                elif net > 0:
                    delayed += 1
                assert row["Target"] == active and not row["OverBudget"]
                assert row["HeldBytes"] <= header["Held"] and row["PeakBytes"] <= header["Peak"]
                path.append(active.startswith("Full"))
                ticks.append(row["Ticks"])
                cells += n**3
                steps += 1
            assert cost(path, full, mode == "Fest", spreads) == case["ModelCost"]
            assert case["BestModelCost"] == best and case["MissedUnits"] == case["ModelCost"] - best >= 0
            assert case["DeferredSteps"] == delayed and case["SwitchSteps"] == changed
            assert case["Changes"] == case["Attempts"] == len(changed)
            assert case["PeakBytes"] == max(r["PeakBytes"] for r in t["Rows"])
            assert t["TotalTicks"] == t["SetupTicks"] + sum(ticks[-9:]) + t["CleanupTicks"]
            times.append(t["TotalTicks"] * (1e6/p["Frequency"]))
            cpu.append(t["CpuNs"]/1000)
        assert (case["TotalUs"], case["SdUs"], case["MaxUs"]) == (median(times), stdev(times), max(ticks)*(1e6/p["Frequency"]))
        assert (case["CpuUs"], case["CpuSdUs"]) == (median(cpu), stdev(cpu)) and min(cpu) > 0
    for c in group:
        assert c["ExtraVsObservedMinUs"] == c["CpuUs"] - min(x["CpuUs"] for x in group)
        assert c["ExtraVsFixedUs"] == c["CpuUs"] - group[0]["CpuUs"]
        assert c["ExtraVsImmediateUs"] == c["CpuUs"] - group[2]["CpuUs"]
assert next(cases, None) is None
print(f"Verified {len(runs)} probes, {len(summary['Cases'])} cases, {steps} steps, {switches} switches, "
      f"{cells} cell checks, {steps*1024} read results")
