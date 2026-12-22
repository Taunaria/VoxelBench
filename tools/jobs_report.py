"""Recompute the P12 comparison from a trusted Unity jobs export."""
import argparse
import hashlib
import json
import math
from pathlib import Path
import re
import statistics
import sys

from native_report import LAYOUTS, MANIFEST, require
from unity_host import ROOT, VERSION


def expected_rows(cases, smoke):
    for case in cases:
        key = case["Edge"], case["Pattern"], case["Operation"]
        if smoke and key != (8, "Sparse", "CountSetBits"):
            continue
        for layout in LAYOUTS:
            for n in ((16,) if smoke else (1, 16, 256)):
                yield (*key, layout, n, "Direct", 0), case
                yield (*key, layout, n, "Serial", 0), case
                for batch in ((3,) if smoke else (1, 3, 8)):
                    if batch <= n:
                        yield (*key, layout, n, "Parallel", batch), case


def validate(report):
    manifest = (ROOT / "reference/B01/manifest.json").read_bytes()
    require(hashlib.sha256(manifest).hexdigest() == MANIFEST, "B01 manifest mismatch")
    data = json.loads(manifest)
    require(report["Profile"] == "unity-jobs-v1" and report["JobsProfile"] in ("smoke", "development")
            and report["PerformanceEligible"] is False and report["Development"] is False
            and report["Burst"] is True and report["NativeMode"] == "on"
            and report["Backend"] in ("Mono", "IL2CPP") and report["Configuration"] == "Release"
            and report["Unity"] == VERSION and report["Architecture"] == "arm64", "Player mode mismatch")
    require(report["Dataset"] == "B01" and report["ManifestSha256"] == MANIFEST
            and report["Revision"] == data["Revision"] and report["CellsChecked"] == 9216
            and report["QueriesChecked"] == 4096, "B01 coverage mismatch")
    require(re.fullmatch("[0-9a-f]{32}", report["RunId"]) and
            re.fullmatch("[0-9a-f]{40}", report["BenchHead"]), "Run or revision mismatch")
    for field in ("SourceSha256", "RunnerSha256", "BuildLogSha256", "BurstLibrarySha256"):
        require(re.fullmatch("[0-9a-f]{64}", report[field] or ""), field)
    for field in ("LoadBeforeBuild", "LoadBeforeRun"):
        require(math.isfinite(report[field]) and report[field] >= 0, field)
    for field in ("TimerHz", "ValidationTicks", "PreparationTicks", "BuildNs", "StartupNs"):
        require(type(report[field]) is int and report[field] > 0, field)
    require(type(report["Workers"]) is int and report["Workers"] >= 0 and report["WarmupCalls"] == 1,
            "Missing worker or warm-up evidence")
    expected = dict(expected_rows(data["Cases"], report["JobsProfile"] == "smoke"))
    for row in report["Cases"]:
        case = row["Case"]
        n, route, batch = row["Chunks"], row["Route"], row["BatchSize"]
        key = case["Edge"], case["Pattern"], case["Operation"], row["Variant"], n, route, batch
        require(key in expected, f"Unexpected or duplicate case {key}")
        target = expected.pop(key)
        require(all(case[f] == target[f] for f in ("Expected", "Unit", "Type", "Seed"))
                and case["Actual"] == target["Expected"], f"Wrong case {key}")
        require(len(row["Samples"]) == 3, f"Missing samples {key}")
        for sample in (row["Precheck"], row["Warmup"], *row["Samples"]):
            schedule, complete, total = (sample[f] for f in ("ScheduleTicks", "CompleteTicks", "TotalTicks"))
            require(all(type(t) is int for t in (schedule, complete, total)) and total >= 0
                    and (schedule == complete == -1 if route == "Direct" else
                         schedule >= 0 and complete >= 0 and schedule + complete <= total),
                    f"Invalid timing {key}")
            require(sample["Verified"] == n and sample["Sum"] == n * target["Expected"],
                    f"Invalid chunk results {key}")
    require(not expected, "Incomplete jobs comparison")


def summary(report):
    validate(report)
    hz = report["TimerHz"]
    lines = [f'{report["Backend"]} arm64 | B01 | Burst | {report["JobsProfile"]} | '
             f'{report["Workers"]} verfügbare Worker | Last vor Build/Start '
             f'{report["LoadBeforeBuild"]:.2f}/{report["LoadBeforeRun"]:.2f}',
             'Eine Vorprüfung, ein Aufwärmlauf und drei Stichproben je Zeile. Keine Leistungswertung.',
             'Median in µs pro Durchgang, gesamt ± Stichproben-SD. Complete kann Rechenarbeit enthalten.',
             'Kante Muster       Operation       Layout            Weg       N Batch  Wert/Chunk  '
             'Schedule Complete       Gesamt ± SD       ns/Chunk    Chunks/s']
    for row in report["Cases"]:
        case, n, samples = row["Case"], row["Chunks"], row["Samples"]
        def phase(name):
            ticks = [s[name] for s in samples]
            return "–" if ticks[0] < 0 else f"{statistics.median(ticks) * 1e6 / hz:.2f}"
        times = [s["TotalTicks"] for s in samples]
        median = statistics.median(times)
        deviation = statistics.stdev(times) * 1e6 / hz
        rates = (f"{median * 1e9 / hz / n:10.2f} {n * hz / median:11.0f}"
                 if min(times) > 1 else "unter Timerauflösung")
        lines.append(f'{case["Edge"]:5} {case["Pattern"]:12} {case["Operation"]:15} {row["Variant"]:17} '
                     f'{row["Route"]:8} {n:3} {row["BatchSize"] or "–":5} {case["Actual"]:10} '
                     f'{phase("ScheduleTicks"):>9} {phase("CompleteTicks"):>8} '
                     f'{phase("TotalTicks"):>12} ± {deviation:8.2f} {rates}')
    return "\n".join(lines)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("export", type=Path)
    args = parser.parse_args()
    try:
        print(summary(json.loads(args.export.read_bytes())))
    except (OSError, ValueError, KeyError, TypeError, ArithmeticError) as exc:
        sys.exit(f"Keine Wertung: {exc}")
