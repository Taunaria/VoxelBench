"""Independently audit the archived smoke results using Python 3.11+."""
from hashlib import sha256
import json
from math import isclose
from pathlib import Path
from statistics import median, stdev
import struct
import sys


def trace(workload, mask):
    seed = 1095
    digest = sha256()
    for i in range(1024):
        seed = (1664525 * seed + 1013904223) % 2**32
        write = workload == "Write" or (workload == "Mixed" and i % 4 == 0)
        value = (seed >> 8) % (2 if mask else 4) if write else 0
        digest.update(struct.pack("<IBI", seed >> 23, write, 0xffffffff if value == 3 else value))
    return digest.hexdigest()


def verify(archive):
    raw = (archive / "a4.jsonl").read_bytes()
    table = json.loads((archive / "summary.json").read_bytes())
    header, *rows, end = map(json.loads, raw.splitlines())
    assert sha256(raw).hexdigest() == table["RawSha256"]
    assert header["Context"]["Profile"] == "a4-smoke-v1"
    assert header["Context"]["RunId"] == table["Context"]["RunId"] == end["RunId"]
    assert len(rows) == len(table["Cases"]) == 96
    groups = set()
    for row, case in zip(rows, table["Cases"], strict=True):
        p = row["Probe"]
        assert row["RunId"] == end["RunId"] and p["VerifiedCells"] == 512
        mask = case["Input"]["Type"] == "bool"
        assert {case["From"], case["To"]} == ({"FullBool", "Binary"} if mask else {"FullUInt32", "Flex"})
        assert case["From"] == p["Source"] and case["Input"]["Sha256"] == p["InputSha256"]
        assert case["TraceSha256"] == p["TraceSha256"] == trace(p["Workload"], mask)
        groups.add((row["Input"], p["Workload"], p["Source"]))
        assert case["OneWay"]["FirstGain"] is None and case["Roundtrip"]["BreakEven"] is None
        assert case["PeakRssBytes"] == row["PeakRssBytes"] and case["PeakRssBytes"] > 0
        assert case["WithinRssBudget"] == (None if header["RssBudgetBytes"] is None else
                                           row["PeakRssBytes"] <= header["RssBudgetBytes"])
        for leg in ("Forward", "Back"):
            heap = p[leg]
            held = case[leg]
            if held is None:
                assert "Unplausible Heap-Differenz" in case["Warnings"]
                continue
            peak = held["SourceBytes"] + max(s[leg]["Bytes"] for s in p["Samples"])
            assert held["BothBytes"] <= peak == held["PeakBoundBytes"]
            for key in ("Source", "Both", "Target"):
                assert held[key + "Bytes"] == (heap[key] - heap["Empty"]) / heap["Count"]
        phases = {"Ohne Wechsel": ["Control"], "Belegungsprüfung": ["Analysis"], "Hinweg": ["Forward"],
                  "Im Ziel": ["Access"], "Rückweg": ["Back"], "Mit Wechsel": ["Analysis", "Forward", "Access"],
                  "Hin und zurück": ["Analysis", "Forward", "Access", "Back"]}
        assert len(case["Metrics"]) == 14
        for metric in case["Metrics"]:
            unit = metric["Unit"]
            field = "Bytes" if unit == "B/Folge" else "Ticks"
            scale = 1 if field == "Bytes" else 1e9 / p["Frequency"]
            if unit == "ns/Zugriff":
                scale /= 1024
            values = [sum(sample[key][field] for key in phases[metric["Name"]]) * scale
                      for sample in p["Samples"]]
            assert len(values) == metric["N"] == 6
            assert isclose(median(values), metric["Median"], abs_tol=1e-8)
            assert isclose(stdev(values), metric["SD"], abs_tol=1e-8)
    assert len(groups) == 96
    print("A4 smoke OK: 96 processes, 576 matched samples, 1344 distributions")


if __name__ == "__main__":
    if not __debug__:
        raise RuntimeError("Run without -O")
    verify(Path(sys.argv[1]))
