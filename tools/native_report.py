"""Validate trusted P11 smoke exports and align them with the managed P10 reference."""
import argparse
import hashlib
import json
import math
from pathlib import Path
import re
import statistics
import sys

from unity_host import ROOT, VERSION

MANIFEST = "c220f97ce909135f2f60903e280afa9e35ab66cdf8b4d3206352efca9b31bac3"
LAYOUTS = {"NativeFullChunk": "Linear", "NativeBinaryChunk": "Words"}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def validate(report, mode):
    native = mode in ("on", "off")
    burst = mode == "on"
    manifest = (ROOT / "reference/B01/manifest.json").read_bytes()
    require(hashlib.sha256(manifest).hexdigest() == MANIFEST, "B01 manifest mismatch")
    data = json.loads(manifest)
    profile = "unity-native-smoke-v1" if native else "unity-player-smoke-v1"
    require(report["Profile"] == profile and report["PerformanceEligible"] is False
            and report["Development"] is False and report["Burst"] is burst
            and report["Backend"] in ("Mono", "IL2CPP") and report["Configuration"] == "Release"
            and report["Unity"] == VERSION and report["Architecture"] == "arm64", "Player mode mismatch")
    require(report["Dataset"] == "B01" and report["ManifestSha256"] == MANIFEST
            and report["Revision"] == data["Revision"] and report["CellsChecked"] == 9216
            and report["QueriesChecked"] == 4096, "B01 coverage mismatch")
    require(re.fullmatch("[0-9a-f]{32}", report["RunId"]), "Invalid run ID")
    for field in ("SourceSha256", "RunnerSha256"):
        require(re.fullmatch("[0-9a-f]{64}", report[field]), field)
    if native:
        require(report["NativeMode"] == mode, "Wrong native mode")
        require(re.fullmatch("[0-9a-f]{64}", report["BuildLogSha256"]), "Missing build log hash")
        library = report["BurstLibrarySha256"]
        require(re.fullmatch("[0-9a-f]{64}", library or "") if burst else library is None,
                "Unexpected or missing Burst AOT library")
    phases = ("PreparationTicks", "CopyTicks") if native else ("TransferTicks",)
    for field in ("TimerHz", "ValidationTicks", "StartupNs", "BuildNs", *phases):
        require(report[field] > 0, field)
    require(report["WarmupCalls"] == 3, "Wrong warm-up count")
    variants = LAYOUTS.keys() if native else LAYOUTS.values()
    expected = {(c["Edge"], c["Pattern"], c["Operation"], v): c for c in data["Cases"] for v in variants}
    rows = {}
    for row in report["Cases"]:
        case = row["Case"]
        key = case["Edge"], case["Pattern"], case["Operation"], row["Variant"]
        require(key in expected and key not in rows, f"Unexpected or duplicate case {key}")
        target = expected[key]
        require(all(case[f] == target[f] for f in ("Expected", "Unit", "Type", "Seed"))
                and case["Actual"] == target["Expected"], f"Wrong result {key}")
        calls, ticks = row["CallsPerSample"], row["SampleTicks"]
        require(calls == 16 and len(ticks) == 5 and all(t > 0 for t in ticks)
                and row["WarmupTicks"] >= 0 and row["ReturnSums"] == [calls * case["Expected"]] * 5,
                f"Invalid samples {key}")
        values = [t * 1e9 / report["TimerHz"] / calls for t in ticks]
        require(math.isclose(statistics.median(values), row["MedianNs"])
                and math.isclose(statistics.stdev(values), row["SampleSdNs"]), f"Invalid statistics {key}")
        if native:
            require(row["Path"] == ("WithBurst" if burst else "WithoutBurst")
                    and row["VerifiedCalls"] == 1 + report["WarmupCalls"] + len(ticks) * calls,
                    f"Missing or unexpected execution path {key}")
            allocated = row["ThreadAllocatedBytes"]
            require((allocated >= 0 if report["ThreadControlBytes"] >= 65536 else allocated == -1)
                    and isinstance(row["HeapDeltaBytes"], int), f"Invalid allocation evidence {key}")
        rows[key] = row
    require(rows.keys() == expected.keys(), "Incomplete matrix")
    return rows


def compare(bundle):
    reference, off, on = (bundle[name] for name in ("P10", "Off", "On"))
    managed = validate(reference, "managed")
    control = validate(off, "off")
    compiled = validate(on, "on")
    require(len({r["RunId"] for r in (reference, off, on)}) == 3, "Duplicate run ID")
    for field in ("Backend", "UnityBuild", "Hardware", "OS"):
        require(reference[field] == off[field] == on[field], f"Different {field}")
    for field in ("SourceSha256", "BenchHead"):
        require(off[field] == on[field], f"Different native {field}")
    lines = [f'{on["Backend"]} arm64 | B01 | 12/12 × 2 Layouts × Burst aus/an | P10 separat',
             "Kurzlauf zur Kontrolle, keine Leistungswertung.",
             "Ausführung je Variante und Fall geprüft (84 Aufrufe)."]
    for name, run in (("P10", reference), ("Ohne Burst", off), ("Mit Burst", on)):
        scale = 1e3 / run["TimerHz"]
        if run is reference:
            phases = f'Transfer {run["TransferTicks"] * scale:.4f} ms'
        else:
            phases = (f'Vorbereitung {run["PreparationTicks"] * scale:.4f} ms, '
                      f'Kopie {run["CopyTicks"] * scale:.4f} ms')
        lines.append(f'{name} · {run["RunId"]} · {phases}')
        if run is not reference:
            rows = run["Cases"]
            if run["ThreadControlBytes"] < 65536:
                lines.append("  Thread-Allokationen nicht messbar.")
            else:
                lines.append(f'  Verwaltete Allokationen gesamt {sum(r["ThreadAllocatedBytes"] for r in rows)} B')
            changes = [r["HeapDeltaBytes"] for r in rows]
            lines.append(f'  Heap-Änderung je Messreihe {min(changes)} bis {max(changes)} B '
                         f'(Kontrolle {run["HeapControlBytes"]} B, kein Allokationszähler).')
        if any(min(r["SampleTicks"]) <= 1 or r["SampleSdNs"] > 0.1 * r["MedianNs"] for r in run["Cases"]):
            lines.append("  Warnung vor geringer Timerauflösung oder hoher Streuung.")
    lines.append("Kernzeit in ns je 1.024 Abfragen bzw. Chunk, Median ± Stichproben-SD")
    lines.append("Kante Muster       Operation       Layout            Ergebnis    P10 | ohne Burst | mit Burst")
    for key in sorted(control):
        edge, pattern, op, layout = key
        p10 = managed[edge, pattern, op, LAYOUTS[layout]]
        timings = " | ".join(f'{r["MedianNs"]:.2f} ± {r["SampleSdNs"]:.2f}'
                             for r in (p10, control[key], compiled[key]))
        lines.append(f'{edge:>5} {pattern:12} {op:15} {layout:17} {p10["Case"]["Actual"]:8}    {timings}')
    return "\n".join(lines)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bundle", type=Path, help="Validated P10 + P11 smoke JSON")
    parser.add_argument("--create", nargs=3, type=Path, metavar=("P10", "OFF", "ON"),
                        help="Create a new bundle from three trusted smoke.json exports")
    args = parser.parse_args()
    if args.create:
        bundle = {key: json.loads(path.read_bytes()) for key, path in zip(("P10", "Off", "On"), args.create)}
    else:
        bundle = json.loads(args.bundle.read_bytes())
    summary = compare(bundle)
    if args.create:
        with args.bundle.open("x", encoding="utf-8") as output:
            json.dump(bundle, output, indent=2, allow_nan=False)
            output.write("\n")
    print(summary)


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, TypeError, ArithmeticError) as exc:
        sys.exit(f"Keine Wertung: {exc}")
