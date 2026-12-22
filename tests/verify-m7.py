"""Replay the portable M7 scenarios independently, without a VoxelBench binary."""
import base64
import hashlib
import json
import statistics
import struct
import sys
from pathlib import Path


def digest(b):
    return hashlib.sha256(b).hexdigest()


def replay(s):
    assert s["Profile"] == "m7-v1" and s["Order"] == "x,z,y"
    assert (s["Width"], s["Depth"], s["Height"], s["TerrainStep"]) == (512, 384, 16, 4)
    assert s["BuildingOrigin"] == [56, 4, 58] and s["BuildingSize"] == [16, 11, 12]
    coarse = base64.b64decode(s["TerrainBytes"], validate=True)
    assert len(coarse) == 49152
    terrain = bytearray()
    for y in range(4):
        plane = bytearray()
        for z in range(96):
            start = y * 12288 + z * 128
            row = coarse[start:start + 128]
            plane.extend(b"".join(bytes([v]) * 4 for v in row) * 4)
        terrain.extend(plane * 4)
    farm = bytearray(512 * 384)
    scale = {"Block48": 1, "Spread48": 64}[s["Name"]]
    assert [r["Pattern"] for r in s["Reads"]] == ["Sequential", "Random", "Boundary"]
    for r in s["Reads"]:
        assert len(r["Addresses"]) == 1024 and all(0 <= p < len(terrain) for p in r["Addresses"])
    for i, p in enumerate(s["Ground"]):
        assert p == {"Index": scale * (i % 8 + 512 * (i // 8)), "Value": i + 1}
        farm[p["Index"]] = p["Value"]
    assert len(s["Ground"]) == 48
    house = list(s["Building"])
    cuts = bytearray(2112)
    steps = ["Start", "Water", "Beam", "Opening", "Repair", "Load", "Remove"]
    assert steps == s["Steps"] == [p["Step"] for p in s["Expected"]]
    edits = {e["Name"]: e["Writes"] for e in s["Actions"]}
    assert [len(edits[n]) for n in ("Water", "Beam", "Opening", "Repair", "Remove")] == [16, 14, 8, 1, 8]
    for name, state in zip(steps, s["Expected"]):
        for w in edits.get(name, []):
            i = w["Index"]
            if name == "Water":
                farm[i] |= 3
                assert w["Value"] == farm[i]
            else:
                house[i] = w["Value"]
                cuts[i] = int(name == "Opening")
        view = terrain.copy()
        sources = bytearray(2112)
        for i, part in enumerate(house):
            pos = 56 + i % 16 + 512 * (58 + i // 16 % 12 + 384 * (4 + i // 192))
            if cuts[i]:
                sources[i], view[pos] = 3, 0
            elif part:
                sources[i], view[pos] = 2, 16 + (part & 255)
            else:
                sources[i] = int(terrain[pos] != 0)
        assert state == dict(Step=name, Terrain=digest(terrain), Farm=digest(farm),
                             Building=digest(struct.pack("<2112H", *house)), Cut=digest(cuts),
                             Visible=digest(view + sources), Squares=32, SeamErrors=0)
    return farm


def check_stats(field, values):
    expected = [statistics.median(values)]
    if len(values) > 1:
        expected.append(statistics.stdev(values))
    actual = [float(v) for v in field.split(" ± ")]
    assert all(abs(a - b) <= 0.000501 for a, b in zip(actual, expected, strict=True))


def check_table(data, report):
    groups = {}
    for series in data["Runs"]:
        for case in series["Cases"]:
            key = case["Name"], case["Edge"], case["Step"]
            groups.setdefault(key, []).append(case)
    sections = report.strip().split("\n\n")[1:]
    operations = ["Start/Sequential", "Start/Random", "Start/Boundary", "Water", "Beam",
                  "Opening", "Repair", "Load", "Load/Sequential", "Load/Random", "Load/Boundary", "Remove"]
    for ((name, edge, step), cases), section in zip(groups.items(), sections, strict=True):
        title, memory, *lines = section.splitlines()
        variant = "Grid2m" if step == 4 else "Fine 0,5 m"
        assert title.startswith(f"{name} | Kante {edge} | {variant} |")
        assert f'| Datei {cases[0]["Replays"][0]["LoadBytes"]} B |' in memory
        if "k.A." not in memory:
            heaps = [c["Heap"] for c in cases]
            check_stats(memory.split(" B |")[0][4:], [(h["Both"] - h["Empty"]) / (2 * data["Roots"]) for h in heaps])
        for i, (op, line) in enumerate(zip(operations, lines, strict=True)):
            label, times, allocations = line.split(" | ")
            assert label == op
            count = 1024 if "/" in op else 1
            unit = "Zugriff" if count > 1 else "Aktion"
            samples = [r["Samples"][i] for c in cases for r in c["Replays"]]
            assert all(m["Operation"] == op and m["Count"] == count for m in samples)
            check_stats(times.removesuffix(f" ns/{unit}"), [m["Ticks"] * 1e9 / data["Frequency"] / count for m in samples])
            check_stats(allocations.removesuffix(f" B/{unit} allokiert"), [m["Allocated"] / count for m in samples])


def verify(root):
    raw = (root / "raw.json").read_bytes()
    report = (root / "report.txt").read_text()
    data = json.loads(raw)
    inputs = (root / "scenarios.json").read_bytes()
    assert digest(raw) in report and digest(inputs) == data["ScenariosSha256"] in report
    scenarios = {s["Name"]: s for s in json.loads(inputs)}
    farms = {k: replay(v) for k, v in scenarios.items()}
    assert list(farms) == ["Block48", "Spread48"]
    assert data["Profile"] == "m7-v1" and data["Mode"] in ("matrix", "smoke")
    matrix = data["Mode"] == "matrix"
    assert len(data["Runs"]) == (5 if matrix else 1)
    count = 0
    for series in data["Runs"]:
        edges = [16, 32, 64] if matrix else [64]
        expected = {(k, e, f) for k in farms for e in edges for f in (1, 4)}
        for case in series["Cases"]:
            name, edge, step = case["Name"], case["Edge"], case["Step"]
            expected.remove((name, edge, step))
            blocks = len({(i % 512 // edge, i // 512 // edge) for i, v in enumerate(farms[name]) if v})
            payload = 3145728 // step**3 + 2112 * 3 + blocks * edge**2
            assert case["Heap"]["PayloadBytes"] == payload
            assert len(case["Replays"]) == (3 if matrix else 1)
            for r in case["Replays"]:
                assert r["States"] == scenarios[name]["Expected"]
                assert r["FinalBlocks"] == blocks and r["LoadBytes"] == payload + 146 + 4 * blocks
                assert len(r["Samples"]) == 12 and all(m["Ticks"] > 0 for m in r["Samples"])
                count += 1
        assert not expected
    check_table(data, report)
    print(f"M7 verified: {count} replays, {count * 7} checkpoints, {count * 12} timing samples")


if __name__ == "__main__":
    if not __debug__:
        sys.exit("Run without -O")
    verify(Path(sys.argv[1]))
