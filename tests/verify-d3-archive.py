#!/usr/bin/env python3
"""Independent recomputation of D3 diagnostic output from archived process samples."""
import hashlib
from datetime import datetime
import json
import math
from pathlib import Path
import statistics
import sys


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def percentile(values, numerator):
    values = sorted(values)
    return values[(len(values) * numerator + 99) // 100 - 1]


def retained_from_heap(heap, roots=4):
    first = heap["Single"] - heap["Empty"]
    second = heap["Both"] - heap["Single"]
    if (first <= 0 or second <= 0 or first > heap["FirstAllocated"] or second > heap["SecondAllocated"] or
            min(first, second) < heap["PayloadBytes"] * roots or abs(second - first) > first * .05 or
            abs(heap["Released"] - heap["Empty"]) > first * .05):
        return None
    return (first + second) / (2 * roots)


def verify(directory):
    directory = Path(directory)
    fixture_path = Path(__file__).resolve().parents[1] / "datasets/d1-1.1.json"
    fixture = json.loads(fixture_path.read_bytes())
    context = json.loads((directory / "context.json").read_bytes())
    summary = json.loads((directory / "summary.json").read_bytes())
    if sha(fixture_path) != context["fixture_sha256"]:
        raise ValueError("fixture checksum mismatch")
    expected_cases = {}
    for name in ("compact", "scatter", "density"):
        for phase, state in enumerate(fixture["field"]["series"][name]["phases"]):
            if state["n"] >= 48:
                for edge in (16, 32, 64):
                    for variant in range(4):
                        expected_cases[(name, phase, edge, variant)] = (state["n"], state["sha256"])
    runs = []
    count = len(context["runs"])
    adaptive = context.get("adaptive") == 1
    method = context.get("method", 1)
    if method == 2:
        plan = Path(__file__).resolve().parents[1]/"tools/measurement-plan-v2.json"
        if not adaptive or sha(plan) != context["planSha256"]:
            raise ValueError("plan mismatch")
        batches = json.loads(plan.read_bytes())["batch"]
    if method not in (1, 2) or count not in ((12, 24) if method == 2 else (8, 16) if adaptive else (5,)):
        raise ValueError("incomplete series")
    for series in range(1, count+1):
        path = directory / f"{series}.json"
        if sha(path) != context["raw_sha256"][path.name]:
            raise ValueError(f"raw checksum mismatch {series}")
        run = json.loads(path.read_bytes())
        if run.get("Method", 1) != method:
            raise ValueError("mixed methods")
        if method == 2:
            if run["ClockStepTicks"] <= 0:
                raise ValueError("invalid clock")
            for case in run["Cases"] + run["Traces"]:
                repetitions = context["repetitions"]
                if "Phase" not in case:
                    repetitions = min(repetitions, 5)
                for sample in case["Samples"]:
                    op = sample["Operation"]
                    if (sample["Batch"] != batches[op] or sample["Ticks"] < 50 * run["ClockStepTicks"]
                            or sample["Ticks"]*1_000_000 < 2*run["TimestampFrequency"]
                            or sum(s["Operation"] == op for s in case["Samples"]) != repetitions):
                        raise ValueError("broken batch")
        if (run["Series"] != series or run["FixtureSha256"] != context["fixture_sha256"] or
                run["TimestampFrequency"] <= 0 or run["Calibration"]["Allocated"] != 64 * 4120 or
                run["Calibration"]["Held"] != 64 * 4120 or context["runs"][series-1]["exit_code"] != 0 or
                not context["runs"][series-1]["peak_rss_bytes"]):
            raise ValueError(f"run identity mismatch {series}")
        start, end = datetime.fromisoformat(run["Started"]), datetime.fromisoformat(run["Finished"])
        if end < start or runs and start < datetime.fromisoformat(runs[-1]["Finished"]):
            raise ValueError("process overlap")
        case_keys = set()
        for case in run["Cases"]:
            key = (case["Scenario"], case["Phase"], case["Edge"], case["Variant"])
            if key in case_keys or key not in expected_cases or (case["Count"], case["Hash"]) != expected_cases[key]:
                raise ValueError(f"unexpected case {key}")
            case_keys.add(key)
        if case_keys != expected_cases.keys():
            raise ValueError("incomplete cases")
        traces = {(t["Scenario"], t["Edge"], t["Variant"]) for t in run["Traces"]}
        expected_traces = ({("density", e, v) for e in (16, 32, 64) for v in range(4)} |
                           {("instances", 0, v) for v in range(4)} |
                           {(s, e, v) for s in ("volume-compact", "volume-scatter")
                            for e in (16, 32, 64) for v in range(4)})
        if traces != expected_traces or len(run["Traces"]) != 40:
            raise ValueError("incomplete traces")
        for trace in run["Traces"]:
            switches = 2 if trace["Scenario"] == "density" and trace["Variant"] == 3 else 0
            if trace["FinalCount"] != 0 or trace["Switches"] != switches:
                raise ValueError("trace state mismatch")
        runs.append(run)
    if len({r["ProcessId"] for r in runs}) != count:
        raise ValueError("duplicate process")
    rows = {}
    for row in summary:
        key = (row["scenario"], row.get("phase"), row["edge"], row["variant"], row["operation"])
        if key in rows:
            raise ValueError(f"duplicate summary row {key}")
        rows[key] = row
    if len(rows) != 688:
        raise ValueError("incomplete summary")
    for key, row in rows.items():
        name, phase, edge, variant, operation = key
        values, allocated, medians, held = [], [], [], []
        for run in runs:
            if operation in ("density-trace", "instance-trace", "volume-trace"):
                matches = [c for c in run["Traces"] if (c["Scenario"], c["Edge"], c["Variant"]) == (name, edge, variant)]
            else:
                matches = [c for c in run["Cases"] if (c["Scenario"], c["Phase"], c["Edge"], c["Variant"]) == (name, phase, edge, variant)]
            if len(matches) != 1:
                raise ValueError(f"case missing or duplicated {key}")
            samples = [s for s in matches[0]["Samples"] if s["Operation"] == operation]
            if not samples or any(s["Ticks"] <= 0 or s["AllocatedBytes"] < 0 for s in samples):
                raise ValueError(f"bad samples {key}")
            values.extend(s["Ticks"] / (s["Batch"] if method == 2 else 1) * 1e9 / run["TimestampFrequency"] for s in samples)
            allocated.extend(s["AllocatedBytes"] / (s["Batch"] if method == 2 else 1) for s in samples)
            medians.append(statistics.median(s["Ticks"] / (s["Batch"] if method == 2 else 1) * 1e9 / run["TimestampFrequency"] for s in samples))
            if operation not in ("density-trace", "instance-trace"):
                estimated = retained_from_heap(matches[0]["Heap"])
                if matches[0]["RetainedBytes"] != estimated:
                    raise ValueError(f"heap estimate mismatch {key}")
                held.append(estimated)
        retained = (statistics.median(held) if held and all(v is not None and v > 0 for v in held)
                    and max(held) - min(held) <= .05 * statistics.median(held) else None)
        if (row["n"] != len(values) or not math.isclose(row["p50_ns"], percentile(values, 50)) or
                (row["p95_ns"] is not None if adaptive else not math.isclose(row["p95_ns"], percentile(values, 95))) or
                not math.isclose(row["median_allocated_bytes"], statistics.median(allocated)) or
                len(row["process_medians_ns"]) != len(medians) or
                any(not math.isclose(a, b) for a, b in zip(row["process_medians_ns"], medians)) or
                row["retained_bytes_estimate"] != retained):
            raise ValueError(f"summary mismatch {key}")
    return len(rows)


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("usage: python3 tests/verify-d3-archive.py <archive>")
    print(f"D3 raw summary verified: {verify(sys.argv[1])} rows")
