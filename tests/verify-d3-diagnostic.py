#!/usr/bin/env python3
"""Exercise the serial diagnostic importer with synthetic processes, no timings measured."""
import json
from pathlib import Path
import runpy
import sys
import tempfile
from types import SimpleNamespace

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT/"tools"))
from measurement_plan import batch_size
module = runpy.run_path(str(ROOT / "tools/run-d3-diagnostic.py"))
main = module["main"]
globs = main.__globals__
operations = ["read48", "write48", "reset48", "insert48", "range64x64", "convert-full"]


def run_test(corrupt):
    with tempfile.TemporaryDirectory() as temp:
        root = Path(temp)
        dll = root / "fake.dll"
        dll.write_bytes(b"not a real DLL")
        globs["ROOT"] = root
        globs["DLL"] = dll
        globs["FIXTURE"] = ROOT / "datasets/d1-1.1.json"
        globs["platform"].system = lambda: "Darwin"
        globs["platform"].platform = lambda: "synthetic-test-platform"

        def fake_process(cmd, **kwargs):
            if cmd == ["uptime"]:
                return SimpleNamespace(stdout="test load", returncode=0)
            if cmd[0] == sys.executable:
                return
            series = int(cmd[-1])
            cases = []
            fixture = json.loads((ROOT / "datasets/d1-1.1.json").read_bytes())
            for name in ("compact", "scatter", "density"):
                for phase, state in enumerate(fixture["field"]["series"][name]["phases"]):
                    if state["n"] < 48:
                        continue
                    for edge in [16, 32, 64]:
                        for variant in [(j+series-1)%4 for j in range(4)]:
                            samples = [{"Operation": op, "Ticks": tick, "AllocatedBytes": 0}
                                       for op in operations for tick in [1, 2]]
                            cases.append({"Scenario": name, "Phase": phase, "Edge": edge,
                                          "Variant": variant, "Count": state["n"], "Hash": state["sha256"],
                                          "RetainedBytes": 100, "Samples": samples,
                                          "Heap": {"Empty": 1000, "Single": 1400, "Both": 1800,
                                                   "Released": 1000, "FirstAllocated": 400,
                                                   "SecondAllocated": 400, "PayloadBytes": 0}})
            if corrupt == "sample":
                cases[0]["Samples"].pop()
            if corrupt == "hash":
                cases[0]["Hash"] = "wrong"
            if corrupt == "ticks":
                cases[0]["Samples"][0]["Ticks"] = 0
            traces = [{"Scenario": "density", "Edge": edge, "Variant": variant, "FinalCount": 0, "Switches": 2 if variant == 3 else 0,
                       "Samples": [{"Operation": "density-trace", "Ticks": tick, "AllocatedBytes": 0} for tick in (1, 2)]}
                      for edge in (16, 32, 64) for variant in [(j+series-1)%4 for j in range(4)]]
            traces += [{"Scenario": "instances", "Edge": 0, "Variant": variant, "FinalCount": 0, "Switches": 0,
                        "Samples": [{"Operation": "instance-trace", "Ticks": tick, "AllocatedBytes": 0} for tick in (1, 2)]}
                       for variant in [(j+series-1)%4 for j in range(4)]]
            traces += [{"Scenario": name, "Edge": edge, "Variant": variant, "FinalCount": 0, "Switches": 0,
                        "RetainedBytes": 100, "Heap": {"Empty": 1000, "Single": 1400, "Both": 1800,
                        "Released": 1000, "FirstAllocated": 400, "SecondAllocated": 400, "PayloadBytes": 0},
                        "Samples": [{"Operation": "volume-trace", "Ticks": tick, "AllocatedBytes": 0} for tick in (1, 2)]}
                       for name in ("volume-compact", "volume-scatter") for edge in (16, 32, 64) for variant in [(j+series-1)%4 for j in range(4)]]
            if corrupt == "trace":
                traces[-1]["Switches"] = 1
            for case in cases + traces:
                for sample in case["Samples"]:
                    sample["Batch"] = batch_size(sample["Operation"], case["Scenario"])
                    sample["Ticks"] *= sample["Batch"] * 3000
            data = {"Method": 2, "ClockStepTicks": 41, "Series": series, "ProcessId": 1 if corrupt == "pid" else series, "Started": f"2026-01-01T00:00:{series:02d}+00:00",
                    "Finished": f"2026-01-01T00:00:{series:02d}+00:00", "FixtureSha256": module["EXPECTED"], "TimestampFrequency": 1_000_000_000,
                    "Runtime": "synthetic", "Os": "synthetic", "ProcessorCount": 1,
                    "Calibration": {"Allocated": 64 * 4120, "Held": 64 * 4120}, "Cases": cases, "Traces": traces}
            return SimpleNamespace(stdout=json.dumps(data).encode(), stderr=b"  123 maximum resident set size\n", returncode=0)

        globs["subprocess"].run = fake_process
        sys.argv = ["run-d3-diagnostic.py", "2"]
        try:
            def simulate(root, label, run, summarize, size, archive, design, two_blocks):
                assert not two_blocks
                for i in range(1, size+1):
                    run(False, i)
                assert len(summarize()) == 172
            main(simulate)
            assert corrupt is None, "invalid case was accepted"
        except SystemExit as error:
            expected = ("overlapping or repeated process" if corrupt == "pid"
                        else "invalid sample" if corrupt == "ticks"
                        else "invalid trace" if corrupt == "trace" else "invalid case")
            if corrupt is None or expected not in str(error):
                raise
            return
        output = next((root / "artifacts/d3-diagnostic").iterdir())
        summary = json.loads((output / "summary.json").read_text())
        assert len(summary) == 688
        assert all(row["n"] == 24 and row["p50_ns"] == 3000 and row["p95_ns"] is None for row in summary)
        assert all(row["retained_bytes_estimate"] == (None if row["operation"] in ("density-trace", "instance-trace") else 100) for row in summary)
        quality = runpy.run_path(str(ROOT / "tools/d3-quality.py"))["warnings"]
        assert quality({"process_medians_ns": [100, 100, 100, 100, 111], "n": 25,
                        "retained_bytes_estimate": None, "operation": "read48"})["warnings"] == [
                            "process-median-span-over-10-percent", "p95-under-50-samples", "retained-memory-unknown"]
        assert quality({"process_medians_ns": [100, 100, 100, 100, 110], "n": 50,
                        "retained_bytes_estimate": 100, "operation": "read48"})["warnings"] == []
        verifier_module = runpy.run_path(str(ROOT / "tests/verify-d3-archive.py"))
        verifier = verifier_module["verify"]
        heap = {"Empty": 1000, "Single": 1400, "Both": 1800, "Released": 1000,
                "FirstAllocated": 400, "SecondAllocated": 400, "PayloadBytes": 0}
        assert verifier_module["retained_from_heap"](heap) == 100
        assert verifier_module["retained_from_heap"]({**heap, "Both": 1900}) is None
        assert verifier(output) == 688
        summary[0]["p95_ns"] = 1
        (output / "summary.json").write_text(json.dumps(summary))
        try:
            verifier(output)
        except ValueError as error:
            assert "summary mismatch" in str(error)
        else:
            raise AssertionError("corrupted summary was accepted")
        summary[0]["p95_ns"] = None
        summary[0]["retained_bytes_estimate"] = 101
        (output / "summary.json").write_text(json.dumps(summary))
        try:
            verifier(output)
        except ValueError as error:
            assert "summary mismatch" in str(error)
        else:
            raise AssertionError("corrupted retained estimate was accepted")
        raw = output / "1.json"
        raw.write_bytes(raw.read_bytes() + b" ")
        try:
            verifier(output)
        except ValueError as error:
            assert "raw checksum mismatch" in str(error)
        else:
            raise AssertionError("corrupted raw data was accepted")


run_test(None)
run_test("sample")
run_test("hash")
run_test("pid")
run_test("ticks")
run_test("trace")
print("D3 diagnostic synthetic validation OK")
