"""Recompute the bounded P13 example and reject invalid copies of its player export."""
import copy
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
from lifecycle_report import summary, validate


def verify(report):
    validate(report)
    assert report["LifecycleProfile"] == "smoke"
    assert [len(r["Cases"]) for r in report["Runs"]] == [2, 6, 6, 6]
    for run in report["Runs"]:
        for row in run["Cases"]:
            for seq in row["Samples"]:
                steps = seq["Steps"]
                assert [s["Sum"] for s in steps] == [432, 432, 464, 7728]
                assert [s["Changed"] for s in steps] == [0, 0, 2, 512]
                assert steps[-1]["HeldBytes"] == 0
                if run["Strategy"] == "Ranges":
                    sizes = [8192, 0, 32, 8192] if row["Layout"] == "Linear" else [1024, 0, 256, 1024]
                    assert [s["CopiedBytes"] for s in steps] == sizes
    runs = report["Runs"]
    rows = runs[3]["Cases"]
    index = next(i for i, row in enumerate(rows) if row["Route"] == "Parallel")
    route = ("Runs", 3, "Cases", index)
    seq = (*route, "Samples", 1)
    edit = (*seq, "Steps", 2)
    mutations = [
        ("PerformanceEligible", True), ("BurstLibrarySha256", None), ("LifecycleProfile", "development"),
        ("Runs", runs[:-1]), ("Runs", 0, "Backend", "Editor"), ("Runs", 1, "RunId", "bad"),
        ("Runs", 2, "PeakRssBytes", 0), ("Runs", 2, "Burst", False), ("Runs", 3, "TimerHz", 0),
        ("Runs", 3, "Cases", rows[:-1] + rows[:1]), (*route, "Batch", 2),
        (*route, "PayloadBytes", 0), (*route, "Case", "Actual", 29),
        (*route, "Precheck", "Steps", 0, "Sum", 0), (*route, "Warmup", "Steps", 3, "HeldBytes", 1),
        (*seq, "ThreadBytes", -2), (*seq, "TotalTicks", -1), (*seq, "Steps", []),
        (*edit, "CopiedBytes", 1), (*edit, "Changed", 0), (*edit, "Occupied", 27),
        (*edit, "Sum", 432), (*edit, "Version", 0), (*edit, "ReservedBytes", 1),
        (*edit, "ScheduleTicks", -1), (*edit, "CompleteTicks", 10**15),
        (*edit, "TransferTicks", 10**15), (*edit, "UpdateTicks", -1),
    ]
    for *path, key, value in mutations:
        changed = copy.deepcopy(report)
        obj = changed
        for field in path:
            obj = obj[field]
        obj[key] = value
        try:
            validate(changed)
        except ValueError:
            continue
        raise AssertionError(f"Missed corruption at {path} {key}")

    # Synthetic sequence including cleanup. Four steps × 16 chunks per sequence.
    synthetic = copy.deepcopy(report)
    run = synthetic["Runs"][0]
    run["TimerHz"] = 1_000_000
    for sample, total in zip(run["Cases"][0]["Samples"], (63, 64, 65)):
        sample["TotalTicks"] = total
        for step in sample["Steps"]:
            step.update(UpdateTicks=1, ComputeTicks=8, TotalTicks=10)
    assert "Folge 64.00 ± 1.00 | 1000.0 ns/Chunk, 1000000 Chunks/s" in summary(synthetic)
    print(f"20 rows, 4 steps, {len(mutations)} rejected mutations and sequence statistics verified")


if __name__ == "__main__":
    verify(json.loads(Path(sys.argv[1]).read_bytes()))
