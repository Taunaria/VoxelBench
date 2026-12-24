"""Reconstruct VA2 fixtures and action hashes independently of the .NET probe."""
from array import array
from hashlib import sha256
from pathlib import Path
import json
import statistics
import struct
import sys

AREA = 512 * 384
VOLUME = 16 * 12 * 11


def next_seed(seed):
    return (1664525 * seed + 1013904223) % 2**32


def order():
    result = list(range(AREA))
    seed = 1092
    for i in reversed(range(1, AREA)):
        seed = next_seed(seed)
        j = seed * (i + 1) // 2**32
        result[i], result[j] = result[j], result[i]
    return result


def building(houses, phase):
    parts = [0] * VOLUME
    for y in range(11):
        for z in range(12):
            for x in range(16):
                i = x + 16 * z + 192 * y
                if not y:
                    parts[i] = 2
                elif y <= 6 and x in (0, 15) and z in (0, 11) or y == 6 and z == 0:
                    parts[i] = 3
                elif y == (7, 8, 8, 9, 9, 10, 10, 9, 9, 8, 8, 7)[z]:
                    parts[i] = 4
                elif y <= 5 and (x in (0, 15) or z in (0, 11)):
                    parts[i] = 5
                elif y == 1 and x in (4, 5) and z in (4, 5):
                    parts[i] = 6
    cells = array("H", (257 * p if p <= phase else 0 for p in parts)) * houses
    edits = []
    for i in range(1153, 1167):
        cells[i] = 0
        edits.append((i, 771))
    for base in (192, 384, 576, 768):
        for i in (base + 7, base + 8):
            cells[i] = 1285
            edits.append((i, 0))
    cells[194] = 32768 + 1285
    return cells, edits + [(194, 1285)]


def fixture(name, shuffled):
    if name.startswith("B1-"):
        _, houses, phase = name.split("-")
        cells, writes = building(int(houses), int(phase))
    else:
        cells = array("H", [0]) * AREA
        if name.endswith("48"):
            stride = 64 if name == "Spread48" else 1
            points = [stride * (x + 512 * z) for z in range(6) for x in range(8)]
        else:
            pattern, pct = name.split("-")
            n = (int(pct) * AREA + 50) // 100
            points = shuffled[:n] if pattern == "Random" else range(n)
            if pattern == "Scattered":
                points = [(119837 * j) % AREA for j in points]
        for j, i in enumerate(points):
            cells[i] = j % 255 + 1
        writes = []
    indices = []
    seed = 1139
    for _ in range(1024):
        seed = next_seed(seed)
        indices.append(len(cells) * seed // 2**32)
    if not writes:
        writes = [(i, cells[i] | 3) for i in dict.fromkeys(indices[:16])]
    trace = b"".join(struct.pack("<IBI", i, 0, 0) for i in indices)
    trace += b"".join(struct.pack("<IBI", i, 1, v) for i, v in writes)
    if sys.byteorder == "big":
        cells.byteswap()
    return sha256(cells).hexdigest(), sha256(trace).hexdigest(), len(cells) - cells.count(0)


def verify(path):
    summary = json.loads((path / "summary.json").read_bytes())
    context = json.loads((path / "context.json").read_bytes())
    assert context == summary["Context"]
    expected = 528 if context["Mode"] == "matrix" else 33
    selected = context.get("Selected")
    if selected:
        expected = 9 if selected.startswith("B1-") else 12
    assert len(summary["Cases"]) == expected
    shuffled = order()
    inputs = {r["Name"]: fixture(r["Name"], shuffled) for r in summary["Cases"]}
    if selected:
        assert set(inputs) == {selected}
    else:
        assert len(inputs) == (47 if expected == 528 else 3)
    key = lambda row: (row["Name"], row["Edge"], row["Format"])
    groups = {key(r): [] for r in summary["Cases"]}
    assert len(groups) == expected
    method = context.get("Method", 1)
    assert method in (1, 2)
    if method == 2:
        plan = (Path(__file__).resolve().parents[1]/"tools/measurement-plan-v2.json").read_bytes()
        assert context["PlanSha256"] == sha256(plan).hexdigest()
        batches = json.loads(plan)["batch"]
    adaptive = context.get("Adaptive") == 1
    count = len(context["Runs"])
    assert count in ((12, 24) if adaptive else (5,))
    for j in range(count):
        raw = (path / f"{j+1}.jsonl").read_bytes()
        assert sha256(raw).hexdigest() == context["Runs"][j]["Sha256"]
        start, *rows, end = map(json.loads, raw.splitlines())
        assert start["Profile"] == f'va2-{context["Mode"]}-v{method}'
        if method == 2:
            assert start["ClockStepTicks"] > 0
            for row in rows:
                name = row["Name"]
                for sample in row["Samples"]:
                    op = sample["Operation"]
                    expected_batch = batches[op]
                    if op == "Load":
                        kind = ("B1" if name.startswith("B1-") else "empty" if name.endswith("-0")
                                else "48" if name in ("Block48", "Spread48") else "other")
                        expected_batch = expected_batch[kind]
                    assert sample["Batch"] == expected_batch
                    assert min(sample["Ticks"]) >= 50*start["ClockStepTicks"]
                    assert min(sample["Ticks"])*1_000_000 >= 2*start["Frequency"]
                    assert len(sample["Ticks"]) == len(sample["Allocations"]) == (
                        (3 if context["Mode"] == "smoke" else 20) if op == "Load"
                        else (6 if context["Mode"] == "smoke" else 32))
        assert start["Series"] == j + 1 and start["Started"] < end["Ended"] and end["Complete"]
        assert {key(r) for r in rows} == groups.keys() and len(rows) == expected
        for row in rows:
            assert inputs[row["Name"]] == (row["Input"], row["TraceHash"], row["Occupied"])
            groups[key(row)].append(row)
    samples = 0
    for case in summary["Cases"]:
        series = groups[key(case)]
        assert all(r["SaveBytes"] == case["SaveBytes"] for r in series)
        if case["RetainedBytes"] is not None:
            heap = [r["Memory"] for r in series]
            assert case["RetainedBytes"] == statistics.median((h["Second"]-h["First"])/h["N"] for h in heap)
        for group in zip(*(r["Samples"] for r in series), strict=True):
            ticks = sorted(t / s.get("Batch", 1) * 1e9 / start["Frequency"] for s in group for t in s["Ticks"])
            metrics = case["Operations"][group[0]["Operation"]]
            samples += len(ticks)
            assert metrics["Ns"] == dict(Median=statistics.median(ticks), Max=ticks[-1], N=len(ticks),
                                         P95=None if adaptive else ticks[(95 * len(ticks) - 1) // 100],
                                         P99=None if adaptive else ticks[(99 * len(ticks) - 1) // 100])
            if adaptive:
                assert metrics["ProcessMediansNs"] == [statistics.median(t/s.get("Batch", 1)*1e9/start["Frequency"] for t in s["Ticks"]) for s in group]
            assert metrics["AllocatedBytes"]["Max"] == max(max(s["Allocations"])/s.get("Batch", 1) for s in group)
    print(len(inputs), "worlds,", expected * count, "rows,", samples, "timings verified")


if __name__ == "__main__":
    if not __debug__:
        raise RuntimeError("Run without -O")
    verify(Path(sys.argv[1]))
