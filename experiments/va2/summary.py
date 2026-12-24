"""Re-read all series, checking pair identity and reporting gaps instead of imputing zeros."""
from collections import defaultdict
from hashlib import sha256
import json
import math
from pathlib import Path
from statistics import median
import sys


def require(test, label):
    if not test:
        raise ValueError(label)


def matrix(mode):
    names = ["Block48", "Spread48", "B1-1-5"]
    if mode == "matrix":
        names = [f"{pattern}-{p}" for p in (0, 1, 5, 10, 25, 50, 75, 90, 95, 99, 100)
                 for pattern in ("Compact", "Scattered", "Random")] + names[:2]
        names += [f"B1-{n}-{phase}" for n in (1, 8) for phase in range(1, 7)]
    for name in names:
        for edge in (16, 32, 64):
            for layout in (("Field", "Masks", "Groups") if name.startswith("B1-")
                           else ("Packed", "Four", "Sparse", "Active")):
                yield name, edge, layout


def retained(h):
    # A previous serialization buffer may be collected during the first step.
    # Compare N -> 2N with N -> released, both independent of that starting offset.
    a = (h["Second"] - h["First"]) / h["N"]
    b = (h["First"] - h["Released"]) / h["N"]
    if min(a, b) > 0 and abs(a - b) <= .05 * a:
        return a
    return None


def distribution(values):
    data = sorted(values)
    n = len(data)
    return dict(N=n, Median=median(data), P95=data[math.ceil(.95 * n) - 1],
                P99=data[math.ceil(.99 * n) - 1], Max=data[-1])


def summarize(path):
    context = json.loads((path / "context.json").read_bytes())
    mode = context["Mode"]
    adaptive = context.get("Adaptive") == 1
    method = context.get("Method", 1)
    require(method in (1, 2), "method")
    if method == 2:
        sys.path.insert(0, str(Path(__file__).resolve().parents[2]/"tools"))
        from measurement_plan import DIGEST, validate_batch
        require(context["PlanSha256"] == DIGEST and adaptive, "plan")
    require(mode in ("smoke", "matrix") and len(context["Runs"]) in ((12, 24) if adaptive else (5,)), "profile")
    processes = set()
    last = None
    selected = context.get("Selected")
    order = [k for k in matrix(mode) if selected is None or k[0] == selected]
    require(order and (not selected or mode == "matrix"), "unknown world")
    keys = set(order)
    rows = defaultdict(list)
    identity = {}
    frequency = runtime = None
    for series, run in enumerate(context["Runs"], 1):
        raw = (path / f"{series}.jsonl").read_bytes()
        require(run["Series"] == series and sha256(raw).hexdigest() == run["Sha256"] and run["PeakRss"] > 0,
                "source")
        start, *items, end = map(json.loads, raw.splitlines())
        require(start.get("Selected") == selected and start["Profile"] == f"va2-{mode}-v{method}" and start["Series"] == series and end["Complete"]
                and (start["ScaleCm"], start["Seed"], start["ActionSeed"]) == (50, 1092, 1139), "series")
        frequency = frequency or start["Frequency"]
        runtime = runtime or start["Runtime"]
        require(frequency == start["Frequency"] > 0 and start["Runtime"] == runtime, "environment")
        if adaptive:
            from datetime import datetime
            begin, finish = datetime.fromisoformat(start["Started"]), datetime.fromisoformat(end["Ended"])
            require(start["Process"] > 0 and start["Process"] not in processes and begin < finish
                    and (not last or begin >= last), "process identity")
            processes.add(start["Process"])
            last = finish
            positions = defaultdict(list)
            for item in items:
                positions[item["Name"], item["Edge"]].append(item["Format"])
            for (name, _), actual in positions.items():
                expected = ["Field", "Masks", "Groups"] if name.startswith("B1-") else ["Packed", "Four", "Sparse", "Active"]
                require(actual == [expected[(j+series-1)%len(expected)] for j in range(len(expected))], "format order")
        seen = set()
        for row in items:
            key = name, edge, fmt = row["Name"], row["Edge"], row["Format"]
            require(key in keys and key not in seen, key)
            seen.add(key)
            house = name.startswith("B1-")
            size = int(name.split("-")[1]) * 2112 if house else 196608
            require(row["Count"] == size and 0 <= row["Occupied"] <= size, key)
            if not house:
                occupied = 48 if name.endswith("48") else (size * int(name.split("-")[1]) + 50) // 100
                require(row["Occupied"] == occupied, key)
                expected = dict(Packed=40 + size, Four=40 + size * 4, Sparse=44 + 5 * occupied,
                                Active=44 + row["Blocks"] * (4 + edge * edge))
                require(row["SaveBytes"] == expected[fmt], key)
                if fmt == "Active" and name.endswith("48"):
                    require(row["Blocks"] == (1 if name == "Block48" else 48), key)
            shared = (row["Input"], row["TraceHash"], row["Occupied"])
            require(identity.setdefault(name, shared) == shared, key)
            ops = ["Idle", "Load"] + (["Beam", "Opening", "Repair"] if house else ["Water"])
            require([s["Operation"] for s in row["Samples"]] == ops, key)
            for s in row["Samples"]:
                count = (3 if mode == "smoke" else 20) if s["Operation"] == "Load" else (32 if mode == "smoke" else 1000)
                if method == 2:
                    validate_batch(s, name, frequency, start["ClockStepTicks"])
                    if s["Operation"] != "Load":
                        count = 6 if mode == "smoke" else 32
                require(len(s["Ticks"]) == len(s["Allocations"]) == count and
                        min(s["Ticks"]) >= 0 and min(s["Allocations"]) >= 0, key)
            rows[key].append(row)
        require(seen == keys, "missing pairs")

    results = []
    for key in order:
        series = rows[key]
        first = series[0]
        require(all(r["SaveBytes"] == first["SaveBytes"] and r["Blocks"] == first["Blocks"] for r in series), key)
        heaps = [retained(r["Memory"]) for r in series]
        stable = all(heaps) and max(heaps) - min(heaps) <= .05 * median(heaps)
        operations = {}
        for samples in zip(*(r["Samples"] for r in series), strict=True):
            operations[samples[0]["Operation"]] = dict(
                Ns=distribution(t / s.get("Batch", 1) * 1e9 / frequency for s in samples for t in s["Ticks"]),
                AllocatedBytes=distribution(a / s.get("Batch", 1) for s in samples for a in s["Allocations"]))
            if adaptive:
                metric = operations[samples[0]["Operation"]]
                metric["ProcessMediansNs"] = [median(t / s.get("Batch", 1) * 1e9 / frequency for t in s["Ticks"]) for s in samples]
                for k in ("Ns", "AllocatedBytes"):
                    metric[k].update(P95=None, P99=None)
        keep = median(heaps) if stable else None
        results.append(dict(Name=key[0], Edge=key[1], Format=key[2], Occupied=first["Occupied"],
                            Count=first["Count"], Blocks=first["Blocks"], SaveBytes=first["SaveBytes"],
                            RetainedBytes=keep, BuildBytes=median(r["BuildBytes"] for r in series),
                            LoadBudgetBytes=None if not stable else
                            keep + first["SaveBytes"] + operations["Load"]["AllocatedBytes"]["Max"],
                            Operations=operations))
    return dict(Runtime=runtime, Context=context, Cases=results)


def report(summary):
    lines = ["VA2 · TGB 50 cm · synthetisch · " + summary["Context"]["Mode"],
             "48 Bodenänderungen bei Kante 64 im Raster je aktivem Chunk (Active)",
             "Block48 liegt zusammen. Spread48 verteilt die Änderungen über die ganze Fläche."]
    if summary["Context"].get("Method") == 2:
        lines.append("v2 · Bearbeitungen je vollständigem Zyklus inklusive Rücksetzung. Primärwertung im Kontrollarchiv.")
    for row in summary["Cases"]:
        if row["Name"] in ("Block48", "Spread48") and row["Edge"] == 64 and row["Format"] == "Active":
            lines.append(f"{row['Name']} | aktive Chunks {row['Blocks']} | Datei {row['SaveBytes']} B")
    if summary["Context"].get("Selected"):
        lines = [lines[0], "Separate Wiederholung für " + summary["Context"]["Selected"]]
    lines += ["", "Empfehlung bei knappem Speicher",
             "Je Fall kleinster stabiler RAM bzw. kürzeste Datei in Bytes. Gleichstände mit /.",
             "RAM offen bei fehlenden Werten. Ladebudget ist eine Schätzung. Keine automatische Wahl.",
             "Fremde Bauteil-IDs und Gruppen ohne Einzelausnahmen wären verlustbehaftet und sind ausgeschlossen.",
             "Szenario | Belegt | Kante | RAM | Datei"]
    grouped = defaultdict(list)
    for row in summary["Cases"]:
        grouped[row["Name"], row["Edge"]].append(row)
    for (name, edge), group in grouped.items():
        def best(metric):
            if any(row[metric] is None for row in group):
                return "offen"
            value = min(row[metric] for row in group)
            return "/".join(row["Format"] for row in group if row[metric] == value) + f" {value:g}"
        lines.append(f"{name} | {group[0]['Occupied']}/{group[0]['Count']} | {edge} | "
                     f"{best('RetainedBytes')} | {best('SaveBytes')}")
    lines += ["", "Einzelwerte je Variante", "Zeit in Nanosekunden je Vorgang, Speicher in Bytes.",
              "Laden hat weniger Stichproben. Hohe Perzentile bleiben bei zu wenigen unabhängigen Starts offen.",
              "Fall | Kante | Format | RAM | Datei | Vorgang | N | Median | p95 | p99 | Maximum | max. Allokation"]
    for row in summary["Cases"]:
        for name, stats in row["Operations"].items():
            times = stats["Ns"]
            fields = [row["Name"], row["Edge"], row["Format"], row["RetainedBytes"] or "offen",
                      row["SaveBytes"], name, times["N"], times["Median"], times["P95"],
                      times["P99"], times["Max"], stats["AllocatedBytes"]["Max"]]
            lines.append(" | ".join(map(str, fields)))
    return "\n".join(lines) + "\n"


if __name__ == "__main__":
    root = Path(sys.argv[1])
    summary = summarize(root)
    (root / "summary.json").write_text(json.dumps(summary, indent=2) + "\n")
    (root / "report.txt").write_text(report(summary))
    print(len(summary["Cases"]), "cases verified")
