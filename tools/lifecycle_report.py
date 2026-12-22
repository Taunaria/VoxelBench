"""Run and check P13 sequences from a trusted local macOS Unity build."""
import argparse
import datetime
import hashlib
import json
import math
from pathlib import Path
import re
import statistics
import subprocess
import sys
import time

from native_report import MANIFEST, require
from unity_host import ROOT, VERSION

STRATEGIES = ("Managed", "Fresh", "Persistent", "Ranges")


def run_series(folder, binary, env, context, wait):
    runs = []
    for strategy in STRATEGIES:
        target = folder / strategy
        load = wait()
        target.mkdir()
        start = time.time_ns()
        with (target / "time.log").open("w") as log:
            subprocess.run(["/usr/bin/time", "-l", binary, "-batchmode", "-nographics",
                            "-logFile", target / "player.log"], check=True, timeout=90,
                           stdout=sys.stderr, stderr=log,
                           env=dict(env, LC_ALL="C", VB_STRATEGY=strategy, VB_OUTPUT=str(target)))
        ready = target / "ready"
        raw = json.loads((target / "player.json").read_bytes())
        require(ready.read_text() == raw["RunId"] == folder.name and raw["Strategy"] == strategy
                and raw["Backend"] == env["VB_BACKEND"], "Unexpected player")
        peak = re.search(r"(\d+)\s+maximum resident set size", (target / "time.log").read_text())
        require(peak is not None, "Missing process peak")
        require(not re.search(r"leak detected|memory leak|has not been disposed|undisposed",
                              (target / "player.log").read_text(errors="replace"), re.I), "Check player leaks")
        runs.append(dict(raw, PeakRssBytes=int(peak[1]), LoadBeforeRun=load,
                         StartupNs=ready.stat().st_mtime_ns - start))
    report = dict(context, Runs=runs, RunId=folder.name, Backend=env["VB_BACKEND"],
                  FinishedUtc=datetime.datetime.now(datetime.timezone.utc).isoformat())
    validate(report)
    export = folder / "lifecycle.json"
    export.write_text(json.dumps(report, separators=(",", ":"), allow_nan=False) + "\n")
    print(export, flush=True)


def expected(case):
    edge = case["Edge"]
    volume = edge ** 3
    cells = bytearray((ROOT / f'datasets/B01/{edge}-{case["Pattern"]}.full.bin').read_bytes())
    for k in range(4):
        changes = (0, 0, 2, volume)[k]
        first = 63 if k == 2 else 0
        for j in range(first, first + changes):
            cells[j] ^= 1
        occupied = sum(cells)
        value = {"CountSetBits": occupied, "CountClearBits": volume - occupied,
                 "IsSet": sum(cells[j % volume] for j in range(1024))}[case["Operation"]]
        yield max(0, k - 1), changes, occupied, value


def check_sequence(seq, row, strategy, control, expected_steps):
    n, size = row["Chunks"], row["PayloadBytes"]
    managed = strategy == "Managed"
    capacity = size + 16 * n + (12288 if row["Case"]["Operation"] == "IsSet" else 0)
    require(len(seq["Steps"]) == 4 and type(seq["HeapDelta"]) is int and
            type(seq["ThreadBytes"]) is int and
            (seq["ThreadBytes"] >= 0 if control >= 65536 else seq["ThreadBytes"] == -1),
            "Incomplete sequence or invalid allocation counter")
    elapsed = 0
    for k, step in enumerate(seq["Steps"]):
        version, changed, occupied, value = expected_steps[k]
        copied = size
        if managed or (k == 1 and strategy != "Fresh"):
            copied = 0
        elif k == 2 and strategy == "Ranges":
            copied = n * (16 if row["Layout"] == "Words" else 2)
        held = capacity if k < 3 and strategy in ("Persistent", "Ranges") else 0
        require([step[f] for f in ("Version", "Changed", "Occupied", "Sum", "CopiedBytes",
                                   "ReservedBytes", "HeldBytes")] ==
                [version, changed, occupied, n * value, copied, 0 if managed else capacity, held],
                f"Wrong data, version or memory at step {k}")
        update, transfer, schedule, complete, compute, total = (
            step[f + "Ticks"] for f in ("Update", "Transfer", "Schedule", "Complete", "Compute", "Total"))
        require(all(type(x) is int for x in (update, transfer, schedule, complete, compute, total))
                and min(update, transfer, compute) >= 0 and update + transfer + compute <= total
                and (not managed or transfer == 0) and
                (schedule == complete == -1 if row["Route"] == "Direct" else
                 min(schedule, complete) >= 0 and schedule + complete <= compute), "Impossible timing")
        elapsed += total
    require(type(seq["TotalTicks"]) is int and seq["TotalTicks"] >= elapsed, "Invalid lifetime")


def validate(report):
    manifest = (ROOT / "reference/B01/manifest.json").read_bytes()
    require(hashlib.sha256(manifest).hexdigest() == MANIFEST, "B01 manifest mismatch")
    data = json.loads(manifest)
    for f in data["Files"]:
        require(hashlib.sha256((ROOT / f["Path"]).read_bytes()).hexdigest() == f["Sha256"], "B01 data mismatch")
    profile = report["LifecycleProfile"]
    require(report["Profile"] == "unity-lifecycle-v1" and profile in ("smoke", "development")
            and report["PerformanceEligible"] is False and report["NativeMode"] == "on"
            and report["Backend"] in ("Mono", "IL2CPP") and report["Configuration"] == "Release"
            and report["Architecture"] == "arm64", "Wrong profile")
    require(re.fullmatch("[0-9a-f]{32}", report["RunId"]) and
            re.fullmatch("[0-9a-f]{40}", report["BenchHead"]), "Run or revision mismatch")
    for field in ("SourceSha256", "RunnerSha256", "BuildLogSha256", "BurstLibrarySha256"):
        require(re.fullmatch("[0-9a-f]{64}", report[field] or ""), field)
    require([run["Strategy"] for run in report["Runs"]] == list(STRATEGIES), "Incomplete strategy series")
    smoke = profile == "smoke"
    for run in report["Runs"]:
        strategy = run["Strategy"]
        require(run["RunId"] == report["RunId"] and run["LifecycleProfile"] == profile
                and run["Backend"] == report["Backend"] and run["Unity"] == VERSION
                and run["Development"] is False and run["Burst"] is True
                and run["Dataset"] == "B01" and run["ManifestSha256"] == MANIFEST
                and run["Revision"] == data["Revision"] and run["CellsChecked"] == 9216
                and run["QueriesChecked"] == 4096, "Mismatched player")
        for value in (report["LoadBeforeBuild"], run["LoadBeforeRun"]):
            require(math.isfinite(value) and value >= 0, "Invalid load")
        for value in (report["BuildNs"], run["StartupNs"], run["PeakRssBytes"], run["TimerHz"]):
            require(type(value) is int and value > 0, "Missing positive measurement")
        require(run["Workers"] == report["Runs"][0]["Workers"] and run["Workers"] >= 0
                and type(run["ThreadControlBytes"]) is int, "Invalid worker or control data")
        routes = ("Direct",) if strategy == "Managed" else ("Direct", "Serial", "Parallel")
        targets = {}
        for case in data["Cases"]:
            key = case["Edge"], case["Pattern"], case["Operation"]
            if smoke and key != (8, "Sparse", "CountSetBits"):
                continue
            steps = list(expected(case))
            for layout in ("Linear", "Words"):
                for n in ((16,) if smoke else (1, 16, 256)):
                    for route in routes:
                        targets[(*key, layout, n, route)] = case, steps
        for row in run["Cases"]:
            case, n, route = row["Case"], row["Chunks"], row["Route"]
            key = case["Edge"], case["Pattern"], case["Operation"], row["Layout"], n, route
            require(key in targets, f"Unexpected or duplicate case {key}")
            target, steps = targets.pop(key)
            require(all(case[f] == target[f] for f in ("Expected", "Unit", "Type", "Seed"))
                    and case["Actual"] == target["Expected"] and len(row["Samples"]) == 3
                    and row["Batch"] == (min(3, n) if route == "Parallel" else 0)
                    and row["PayloadBytes"] == n * case["Edge"] ** 3 // (8 if row["Layout"] == "Words" else 1),
                    f"Wrong input {key}")
            for seq in (row["Precheck"], row["Warmup"], *row["Samples"]):
                check_sequence(seq, row, strategy, run["ThreadControlBytes"], steps)
        require(not targets, "Incomplete layout or route coverage")


def summary(report):
    validate(report)
    lines = [f'{report["Backend"]} arm64 | B01 | {report["LifecycleProfile"]} | '
             'eine Vorprüfung, einmal aufwärmen, drei Stichproben. Keine Leistungswertung.',
             'Schritte: Start / unverändert / zwei Zellen / alle Zellen. Belegt und geändert je Chunk.',
             'Median in µs je Stapel bis Rückgabe. Folge inkl. Freigabe ± Stichproben-SD.',
             'Nutzdaten, native Kapazität, Eingabekopien, Thread-Allokation je Folge und Prozessspitze in Byte.']
    for run in report["Runs"]:
        hz = run["TimerHz"]
        lines.append(f'\n{run["Strategy"]} | Prozessspitze {run["PeakRssBytes"]} | '
                     f'Last {run["LoadBeforeRun"]:.2f} | Worker {run["Workers"]}')
        for row in run["Cases"]:
            case, n, samples = row["Case"], row["Chunks"], row["Samples"]
            steps = samples[0]["Steps"]
            def series(field):
                return "/".join(str(s[field]) for s in steps)
            def times(field):
                values = [statistics.median(s["Steps"][k][field] for s in samples) for k in range(4)]
                return "/".join("–" if t < 0 else f"{t * 1e6 / hz:.2f}" for t in values)
            durations = [s["TotalTicks"] for s in samples]
            mid = statistics.median(durations)
            rates = (f'{mid * 1e9 / hz / (4*n):.1f} ns/Chunk, {4*n*hz / mid:.0f} Chunks/s'
                     if min(durations) > 1 else 'unter Timerauflösung')
            allocated = statistics.median(s["ThreadBytes"] for s in samples)
            lines.append(f'{case["Edge"]}³ {case["Pattern"]} {case["Operation"]} {row["Layout"]} '
                         f'{row["Route"]} N={n} Batch={row["Batch"] or "–"} | '
                         f'belegt {series("Occupied")} geändert {series("Changed")} '
                         f'Ergebnis/Chunk {"/".join(str(s["Sum"] // n) for s in steps)}\n'
                         f'  Nutzdaten {row["PayloadBytes"]} reserviert {steps[0]["ReservedBytes"]} '
                         f'gehalten {series("HeldBytes")} kopiert {series("CopiedBytes")} '
                         f'Thread {allocated if allocated >= 0 else "k.A."}\n'
                         f'  Transfer {times("TransferTicks")} Schedule {times("ScheduleTicks")} '
                         f'Complete {times("CompleteTicks")} Gesamt {times("TotalTicks")} '
                         f'Folge {mid * 1e6 / hz:.2f} ± {statistics.stdev(durations) * 1e6 / hz:.2f} | {rates}')
    return "\n".join(lines)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("export", type=Path)
    try:
        print(summary(json.loads(parser.parse_args().export.read_bytes())))
    except (OSError, ValueError, KeyError, TypeError, ArithmeticError) as exc:
        sys.exit(f"Keine Wertung: {exc}")
