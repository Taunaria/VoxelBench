"""Check P12 timing arithmetic and reject damaged copies of a real smoke export."""
import copy
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
from jobs_report import summary, validate


def verify(report):
    validate(report)
    assert report["JobsProfile"] == "smoke"
    rows = report["Cases"]
    assert len(rows) == 6 and all(row["Case"]["Actual"] == 27 for row in rows)
    direct = next(i for i, row in enumerate(rows) if row["Route"] == "Direct")
    parallel = next(i for i, row in enumerate(rows) if row["Route"] == "Parallel")
    checks = [
        ("Burst", False), ("BurstLibrarySha256", None), ("PerformanceEligible", True),
        ("JobsProfile", "development"), ("ManifestSha256", "0" * 64), ("Development", True),
        ("LoadBeforeRun", -1), ("Workers", -1), ("WarmupCalls", 0), ("TimerHz", 0),
        ("Cases", rows[:-1]), ("Cases", rows[:-1] + rows[:1]),
        ("Cases", direct, "Case", "Actual", 26), ("Cases", direct, "Variant", "Words"),
        ("Cases", direct, "Samples", 1, "ScheduleTicks", 0),
        ("Cases", parallel, "Chunks", 15), ("Cases", parallel, "BatchSize", 0),
        ("Cases", parallel, "Precheck", "Verified", 15),
        ("Cases", parallel, "Warmup", "Sum", 431),
        ("Cases", parallel, "Samples", rows[parallel]["Samples"][:-1]),
        ("Cases", parallel, "Samples", 0, "CompleteTicks", -1),
        ("Cases", parallel, "Samples", 1, "ScheduleTicks", 10**15),
        ("Cases", parallel, "Samples", 2, "Verified", 15),
        ("Cases", parallel, "Samples", 2, "Sum", 431),
    ]
    for *path, key, value in checks:
        changed = copy.deepcopy(report)
        obj = changed
        for part in path:
            obj = obj[part]
        obj[key] = value
        try:
            validate(changed)
        except ValueError:
            continue
        raise AssertionError(f"Accepted invalid value at {path} {key}")

    # Synthetic timestamps (µs) 0, 5, 6, 40. Use the total interval, including the gap.
    synthetic = copy.deepcopy(report)
    synthetic["TimerHz"] = 1_000_000
    samples = synthetic["Cases"][parallel]["Samples"]
    for sample, total in zip(samples, (39, 40, 41)):
        sample.update(ScheduleTicks=5, CompleteTicks=34, TotalTicks=total)
    line = summary(synthetic).splitlines()[4 + parallel]
    assert line.split()[-7:] == ["5.00", "34.00", "40.00", "±", "1.00", "2500.00", "400000"], line
    samples[0].update(ScheduleTicks=0, CompleteTicks=0, TotalTicks=0)
    assert "unter Timerauflösung" in summary(synthetic).splitlines()[4 + parallel]
    # Independently enumerate the optional development matrix without running a benchmark.
    matrix = dict(report, JobsProfile="development", Cases=[])
    manifest = json.loads((Path(__file__).resolve().parents[1] / "reference/B01/manifest.json").read_bytes())
    for case in manifest["Cases"]:
        for n in (1, 16, 256):
            for layout in ("NativeFullChunk", "NativeBinaryChunk"):
                for route, batch in (("Direct", 0), ("Serial", 0), ("Parallel", 1),
                                     ("Parallel", 3), ("Parallel", 8)):
                    if batch > n:
                        continue
                    sample = dict(Verified=n, Sum=n * case["Expected"], TotalTicks=40,
                                  ScheduleTicks=-1 if route == "Direct" else 5,
                                  CompleteTicks=-1 if route == "Direct" else 34)
                    matrix["Cases"].append(dict(Case=dict(case, Actual=case["Expected"]), Variant=layout,
                                                Route=route, BatchSize=batch, Chunks=n, Precheck=sample,
                                                Warmup=sample, Samples=[sample] * 3))
    assert len(matrix["Cases"]) == 312
    validate(matrix)
    print(f'6 routes/layouts, {len(checks)} rejected mutations, timing, resolution and 312 synthetic rows passed')


if __name__ == "__main__":
    verify(json.loads(Path(sys.argv[1]).read_bytes()))
