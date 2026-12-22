"""Independent comparison of the A6 smoke archive with all 24 serial probes."""
import hashlib
import itertools
import json
from pathlib import Path
import statistics
import sys

root = Path(sys.argv[1])
raw = (root / "a6.jsonl").read_bytes()
summary = json.loads((root / "summary.json").read_bytes())
context = summary["Context"]
assert hashlib.sha256(raw).hexdigest() == context["RawSha256"]
assert hashlib.sha256((root / "a5.jsonl").read_bytes()).hexdigest() == context["Calibration"]
header, *runs, end = map(json.loads, raw.splitlines())
assert context == {**header, **end, "RawSha256": context["RawSha256"], "A5Profile": context["A5Profile"]}
assert header["RunId"] == end["RunId"] and header["Profile"] == "a6-smoke-v1"
last = header["StartedUtc"]
traces = {}
formats = {"FullBool": "Binary", "Binary": "FullBool", "FullUInt32": "Flex", "Flex": "FullUInt32"}
matrix = itertools.product((8, 16), formats, ("Fest", "A5", "Kontrolle"))
switches = cells = 0
for (n, start, mode), run, case in zip(matrix, runs, summary["Cases"], strict=True):
    assert last <= run["StartedUtc"] < run["EndedUtc"] <= end["EndedUtc"]
    last = run["EndedUtc"]
    p = run["Probe"]
    kind = "bool" if start in ("Binary", "FullBool") else "uint32"
    for data in [p, case]:
        assert (data["Edge"], data["Start"], data["Mode"], data["Type"]) == (n, start, mode, kind)
    assert p["Calibration"] == header["Calibration"] and p["A5Profile"] == context["A5Profile"]
    assert p["VerifiedCellsPerStep"] == n**3 and len(p["Reads"]) == 1024
    trace = p["Steps"], p["Reads"], p["TraceSha256"]
    assert traces.setdefault((n, kind), trace) == trace
    assert len(p["Steps"]) == 7 and len(p["Trials"]) == 3
    assert p["Steps"][4]["Writes"][-1] == dict(Index=n**3-1, Write=True, Value=1 if kind == "bool" else 2**32-1)
    assert case["PeakRssBytes"] == run["PeakRssBytes"]
    times, durations = [], []
    for trial in p["Trials"]:
        rows = trial["Rows"]
        assert [r["Step"] for r in rows] == [s["Name"] for s in p["Steps"]]
        active = start
        for r in rows:
            assert r["Source"] == active
            if mode == "Fest" or mode == "A5" and context["A5Profile"] == "a5-smoke-v1":
                assert not r["Attempt"]
            if mode == "Kontrolle":
                assert r["Attempt"]
                if header["Held"] == 524288 and header["Peak"] == 1048576:
                    assert r["Changed"]
            if r["Changed"]:
                assert r["Attempt"] and r["Reason"] == "Gewechselt"
                active = formats[active]
                switches += 1
            assert active == r["Target"]
            assert r["OverBudget"] == (r["PeakBytes"] > header["Peak"] or r["HeldBytes"] > header["Held"])
            cells += n**3
        assert case["Changes"] == sum(r["Changed"] for r in rows)
        assert case["Attempts"] == sum(r["Attempt"] for r in rows)
        assert case["Returns"] == sum(r["Changed"] and r["Target"] == start for r in rows)
        assert case["PeakBytes"] == max(r["PeakBytes"] for r in rows)
        assert case["OverBudget"] == sum(r["OverBudget"] for r in rows)
        assert trial["TotalTicks"] == trial["SetupTicks"] + sum(r["Ticks"] for r in rows) + trial["CleanupTicks"]
        times.append(trial["TotalTicks"] * (1e6 / p["Frequency"]))
        durations.extend(rows)
    worst = max(durations, key=lambda r: r["Ticks"])
    assert case["Slowest"] == worst["Step"] and case["MaxUs"] == worst["Ticks"] * (1e6 / p["Frequency"])
    assert case["TotalUs"] == statistics.median(times) and case["SdUs"] == statistics.stdev(times)
print(f"Verified {len(runs)} cases, {switches} switches and {cells} cell checks across measured trials")
