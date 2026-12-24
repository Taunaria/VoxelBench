#!/usr/bin/env python3
"""Serial diagnostic field probes. Results are not a performance recommendation."""
import hashlib
from datetime import datetime
import json
import math
import os
from pathlib import Path
import platform
import re
import statistics
import subprocess
import sys
import uuid
from measurement_plan import DIGEST, validate_batch

ROOT = Path(__file__).resolve().parents[1]
DLL = ROOT / "artifacts/bin/VoxelBench/release/VoxelBench.dll"
FIXTURE = ROOT / "datasets/d1-1.1.json"
EXPECTED = "5a559e70b32f78ef0b8965559672f4effdace8dbd1a236729d5d3e236f2ef804"
OPERATIONS = {"read48", "write48", "reset48", "insert48", "range64x64", "convert-full"}


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def percentile(values, fraction):
    return sorted(values)[math.ceil(len(values) * fraction) - 1]


def main(controlled):
    two_blocks = sys.argv[2:] == ["--two-blocks"]
    if not ((two_blocks and sys.argv[1] == "10") or
            (len(sys.argv) == 2 and sys.argv[1].isdigit() and 1 <= int(sys.argv[1]) <= 1000)):
        raise SystemExit("usage: run-d3-diagnostic.py <samples 1..1000> or run-d3-diagnostic.py 10 --two-blocks")
    requested = int(sys.argv[1])
    if platform.system() != "Darwin":
        raise SystemExit("diagnostic currently requires macOS /usr/bin/time -l")
    if not DLL.is_file() or sha(FIXTURE) != EXPECTED:
        raise SystemExit("Release DLL missing or D1 fixture checksum mismatch")
    output = ROOT / "artifacts/d3-diagnostic" / uuid.uuid4().hex
    output.mkdir(parents=True, exist_ok=False)
    print(output, flush=True)
    dll_hash = sha(DLL)
    runs = []
    contexts = []
    fixture = json.loads(FIXTURE.read_bytes())
    expected_cases = {}
    for name in ("compact", "scatter", "density"):
        for phase, state in enumerate(fixture["field"]["series"][name]["phases"]):
            if state["n"] < 48:
                continue
            for edge in (16, 32, 64):
                for variant in range(4):
                    expected_cases[(name, phase, edge, variant)] = (state["n"], state["sha256"])

    def probe(calibration, series):
        directory = output / "calibration" if calibration else output
        directory.mkdir(exist_ok=True)
        count = 1 if calibration else requested
        if sha(DLL) != dll_hash or sha(FIXTURE) != EXPECTED:
            raise ValueError("input changed")

        load_before = subprocess.run(["uptime"], capture_output=True, text=True, check=True).stdout.strip()
        env = os.environ.copy()
        env["DOTNET_TieredCompilation"] = "0"
        cmd = ["/usr/bin/time", "-l", "dotnet", str(DLL), "d3-probe", str(FIXTURE), str(count), str(series)]
        proc = subprocess.run(cmd, capture_output=True, env=env)
        (directory / f"{series}.json").write_bytes(proc.stdout)
        (directory / f"{series}.stderr.txt").write_bytes(proc.stderr)
        load_after = subprocess.run(["uptime"], capture_output=True, text=True, check=True).stdout.strip()
        rss_match = re.search(rb"^\s*(\d+)\s+maximum resident set size", proc.stderr, re.MULTILINE)
        contexts.append({"series": series, "command": cmd, "load_before": load_before,
                         "load_after": load_after, "exit_code": proc.returncode,
                         "peak_rss_bytes": int(rss_match.group(1)) if rss_match else None})
        (directory / "context.json").write_text(json.dumps({"runs": contexts}, indent=2), encoding="utf-8")
        if proc.returncode:
            raise SystemExit(proc.returncode)
        run = json.loads(proc.stdout)
        if (run["Method"] != 2 or run["Series"] != series or run["FixtureSha256"] != EXPECTED or len(run["Cases"]) != 108
                or not rss_match or int(rss_match.group(1)) <= 0
                or run["Calibration"]["Allocated"] != 64 * 4120
                or run["Calibration"]["Held"] != run["Calibration"]["Allocated"]
                or run["ProcessId"] <= 0 or run["TimestampFrequency"] <= 0):
            raise SystemExit(f"invalid probe {series}; evidence retained in {output}")
        start = datetime.fromisoformat(run["Started"])
        end = datetime.fromisoformat(run["Finished"])
        if end < start or any(r["ProcessId"] == run["ProcessId"] for r in runs) or (
                runs and start < datetime.fromisoformat(runs[-1]["Finished"])):
            raise SystemExit(f"overlapping or repeated process {series}; evidence retained in {output}")
        if runs and any(run[key] != runs[0][key] for key in ("Runtime", "Os", "ProcessorCount", "TimestampFrequency")):
            raise SystemExit(f"inconsistent environment {series}; evidence retained in {output}")
        if two_blocks and run.get("LayoutWarmups") != 12:
            raise ValueError("missing common warmup")
        keys = set()
        for case in run["Cases"]:
            key = (case["Scenario"], case["Phase"], case["Edge"], case["Variant"])
            if (key in keys or key not in expected_cases or
                    (case["Count"], case["Hash"]) != expected_cases[key] or len(case["Samples"]) != count * len(OPERATIONS)):
                raise SystemExit(f"invalid case {key}; evidence retained in {output}")
            if (two_blocks and case["Scenario"] in ("compact", "scatter") and case["Phase"] == 0
                    and case["Variant"] in (0, 3) and (case["Count"], case["TimedLayout"], case["Switches"]) != (48, "Sparse", 0)):
                raise ValueError("unexpected sparse starting state")
            keys.add(key)
            if {sample["Operation"] for sample in case["Samples"]} != OPERATIONS:
                raise SystemExit(f"missing operation {key}; evidence retained in {output}")
            if any(sum(s["Operation"] == op for s in case["Samples"]) != count for op in OPERATIONS):
                raise SystemExit(f"incomplete samples {key}; evidence retained in {output}")
            if any(s["Ticks"] <= 0 or s["AllocatedBytes"] < 0 for s in case["Samples"]):
                raise SystemExit(f"invalid sample {key}; evidence retained in {output}")
        if keys != expected_cases.keys():
            raise SystemExit(f"incomplete case matrix {series}; evidence retained in {output}")
        traces = run.get("Traces", [])
        trace_keys = {(c["Scenario"], c["Edge"], c["Variant"]) for c in traces}
        expected_traces = ({("density", e, v) for e in (16, 32, 64) for v in range(4)} |
                           {("instances", 0, v) for v in range(4)} |
                           {(s, e, v) for s in ("volume-compact", "volume-scatter")
                            for e in (16, 32, 64) for v in range(4)})
        if len(traces) != 40 or trace_keys != expected_traces:
            raise SystemExit(f"incomplete trace matrix {series}; evidence retained in {output}")
        for trace in traces:
            expected_switches = 2 if trace["Scenario"] == "density" and trace["Variant"] == 3 else 0
            expected_operation = ("density-trace" if trace["Scenario"] == "density" else
                                  "instance-trace" if trace["Scenario"] == "instances" else "volume-trace")
            if (trace["FinalCount"] != 0 or trace["Switches"] != expected_switches
                    or len(trace["Samples"]) != min(count, 5)
                    or (trace["Scenario"].startswith("volume-") and trace.get("Heap") is None)
                    or any(s["Operation"] != expected_operation or s["Ticks"] <= 0 or s["AllocatedBytes"] < 0
                           for s in trace["Samples"])):
                raise SystemExit(f"invalid trace {series}; evidence retained in {output}")
        for group in (run["Cases"], traces):
            order = {}
            for c in group:
                key = (c["Scenario"], c.get("Phase"), c["Edge"])
                order.setdefault(key, []).append(c["Variant"])
            if any(seq != [(i+series-1)%4 for i in range(4)] for seq in order.values()):
                raise ValueError("variant order")
        for case in run["Cases"] + traces:
            for sample in case["Samples"]:
                validate_batch(sample, case["Scenario"], run["TimestampFrequency"], run["ClockStepTicks"])
        runs.append(run)
        return (end-start).total_seconds()

    def run(calibration, series):
        if not calibration and series == 1:
            runs.clear()
            contexts.clear()
        return probe(calibration, series)

    def summarize():
        summary = []
        for key in sorted((c["Scenario"], c["Phase"], c["Edge"], c["Variant"]) for c in runs[0]["Cases"]):
            matched = [next(c for c in r["Cases"] if (c["Scenario"], c["Phase"], c["Edge"], c["Variant"]) == key) for r in runs]
            if len({c["Hash"] for c in matched}) != 1:
                raise SystemExit(f"state hashes differ for {key}; evidence retained in {output}")
            held = [c["RetainedBytes"] for c in matched]
            retained = (statistics.median(held) if all(v is not None and v > 0 for v in held)
                        and max(held) - min(held) <= .05 * statistics.median(held) else None)
            for op in sorted(OPERATIONS):
                values = [s["Ticks"] / s["Batch"] * 1e9 / run["TimestampFrequency"] for run, case in zip(runs, matched)
                          for s in case["Samples"] if s["Operation"] == op]
                allocations = [s["AllocatedBytes"] / s["Batch"] for case in matched for s in case["Samples"] if s["Operation"] == op]
                medians = [statistics.median(s["Ticks"] / s["Batch"] * 1e9 / run["TimestampFrequency"]
                            for s in case["Samples"] if s["Operation"] == op) for run, case in zip(runs, matched)]
                summary.append({"scenario": key[0], "phase": key[1], "edge": key[2], "variant": key[3], "operation": op,
                                "n": len(values), "p50_ns": percentile(values, .50), "p95_ns": None,
                                "median_allocated_bytes": statistics.median(allocations), "process_medians_ns": medians,
                                "retained_bytes_estimate": retained})
        trace_scenarios = ([("density", e) for e in (16, 32, 64)] + [("instances", 0)] +
                           [(s, e) for s in ("volume-compact", "volume-scatter") for e in (16, 32, 64)])
        for scenario, edge in trace_scenarios:
            for variant in range(4):
                matched = [next(c for c in run["Traces"] if (c["Scenario"], c["Edge"], c["Variant"]) == (scenario, edge, variant)) for run in runs]
                values = [sample["Ticks"] / sample["Batch"] * 1e9 / run["TimestampFrequency"] for run, trace in zip(runs, matched)
                          for sample in trace["Samples"]]
                allocations = [sample["AllocatedBytes"] / sample["Batch"] for trace in matched for sample in trace["Samples"]]
                medians = [statistics.median(sample["Ticks"] / sample["Batch"] * 1e9 / run["TimestampFrequency"]
                           for sample in trace["Samples"]) for run, trace in zip(runs, matched)]
                held = [trace["RetainedBytes"] for trace in matched] if scenario.startswith("volume-") else []
                retained = (statistics.median(held) if held and all(v is not None and v > 0 for v in held)
                            and max(held) - min(held) <= .05 * statistics.median(held) else None)
                summary.append({"scenario": scenario, "edge": edge, "variant": variant,
                                "operation": "density-trace" if scenario == "density" else "instance-trace" if scenario == "instances" else "volume-trace", "n": len(values), "p50_ns": percentile(values, .50),
                                "p95_ns": None, "median_allocated_bytes": statistics.median(allocations),
                                "process_medians_ns": medians, "switches": matched[0]["Switches"],
                                "retained_bytes_estimate": retained})
        metadata = {"twoBlocks": two_blocks, "adaptive": 1, "method": 2, "planSha256": DIGEST, "repetitions": requested, "runs": contexts, "fixture_sha256": EXPECTED, "dll_sha256": sha(DLL),
                    "python": platform.python_version(), "platform": platform.platform(),
                    "raw_sha256": {f"{n}.json": sha(output / f"{n}.json") for n in range(1, len(runs)+1)},
                    "limitations": "Diagnostic only; full D1 matrix and threshold validity remain unverified. Peak RSS is per process."}
        (output / "context.json").write_text(json.dumps(metadata, indent=2), encoding="utf-8")
        (output / "summary.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
        print("D3 diagnostic OK", len(summary), "rows; no performance recommendation")


        if sha(DLL) != dll_hash:
            raise ValueError("DLL changed")
        subprocess.run([sys.executable, "-B", ROOT/"tests/verify-d3-archive.py", output], check=True)
        groups = {}
        for row in summary:
            key = row["scenario"], row.get("phase"), row["edge"], row["operation"]
            groups.setdefault(key, {})[row["variant"]] = row["process_medians_ns"]
        return groups

    controlled(ROOT, "d3", run, summarize, 12, output, design="d3", two_blocks=two_blocks)


if __name__ == "__main__":
    from measurement_guard import controlled
    main(controlled)
