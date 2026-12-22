"""Independently check a complete A3 smoke archive and the P5 controls on the B01 Mac."""
from hashlib import sha256
import json
from math import isclose
from pathlib import Path
from statistics import median, stdev
import sys


def check(stat, values):
    assert stat["N"] == len(values)
    assert isclose(stat["Median"], median(values))
    assert isclose(stat["SD"], stdev(values), abs_tol=1e-12)
    assert isclose(stat["Range"], max(values) - min(values))


def verify(folder):
    raw = (folder / "a3.jsonl").read_bytes()
    table = json.loads((folder / "summary.json").read_bytes())
    assert sha256(raw).hexdigest() == table["RawSha256"]
    header, *rows, end = map(json.loads, raw.splitlines())
    assert header["Context"] == table["Context"]
    assert header["Context"]["Profile"] == "a3-smoke-v1"
    assert header["Context"]["RunId"] == end["RunId"]
    assert len(rows) == table["Processes"] == 160
    assert len(table["Cases"]) == 16
    last = header["Context"]["StartedUtc"]
    samples = {}
    for row in rows:
        p = row["Probe"]
        assert row["RunId"] == end["RunId"]
        assert last <= row["StartedUtc"] < row["EndedUtc"] <= end["EndedUtc"]
        last = row["EndedUtc"]
        assert p["Control"]["Allocated"] == p["Control"]["Held"] == 263680
        assert p["VerifiedCells"] == 512 and p["N"] == 256
        samples[row["Input"], p["Variant"], row["Series"]] = row

    for case in table["Cases"]:
        sides = []
        for variant in (case["Full"], case["Alternative"]):
            values = []
            for series in range(1, 6):
                trial = samples.pop((case["Input"]["Path"], variant, series))
                p = trial["Probe"]
                assert p["InputSha256"] == case["Input"]["Sha256"]
                h = p["Heap"]
                values.append((h["Both"] - h["Empty"]) / (2 * p["N"]))
            sides.append(values)
        m = next(x for x in case["Metrics"] if x["Name"] == "RetainedEstimate")
        a, b = sides
        check(m["Full"], a)
        check(m["Alternative"], b)
        ratios = [y / x for x, y in zip(a, b)]
        assert m["Ratios"] == ratios
        check(m["Ratio"], ratios)

        # P5 (#1067) 8³ medians, used only for the matching controls on the B01 Mac.
        if case["Alternative"] == "Binary":
            assert (median(a), median(b)) == (704, 264)
        elif case["TargetPercent"] in (0, 100):
            assert (median(a), median(b)) == (2144, 80)
        elif case["Pattern"] == "Checkerboard" and case["TargetPercent"] == 50:
            assert (median(a), median(b)) == (2144, 18880)
    assert not samples
    print("Verified 160 serial samples, 16 paired retained distributions and P5 controls.")


if __name__ == "__main__":
    if not __debug__:
        raise RuntimeError("Run without -O")
    verify(Path(sys.argv[1]))
