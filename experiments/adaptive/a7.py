"""A7 controls. Score only after a verified replay. Model units are never CPU times."""
import statistics

SCENARIOS = ("Pendel", "Grenze", "Stabil", "Vielfalt", "Sprung")
MODES = ("Fest", "A5", "Sofort", "S", "D", "N", "SD", "SN", "DN", "SDN")


def score(probe, mode, rows):
    # Cheapest path ending in each format, fixed start and free end.
    # An adaptive path pays analysis at every step. A purely static path needs none.
    full = probe["Start"].startswith("Full")
    costs = {full: 0}
    actual = fixed = delayed = 0
    analysis, copy = probe["Analysis"], probe["Copy"]
    for row in rows:
        access = {True: 100 + row["Spread"], False: 100}
        fixed += access[full]
        costs = {target: access[target] + analysis +
                 min(value + copy * (target != source) for source, value in costs.items())
                 for target in access}
        source = row["Source"].startswith("Full")
        target = row["Target"].startswith("Full")
        actual += access[target] + copy * row["Changed"] + analysis * (mode != "Fest")
        if access[source] - access[not source] > analysis + 2*copy and not row["Changed"]:
            delayed += 1
    best = min(fixed, *costs.values())
    return dict(ModelCost=actual, BestModelCost=best, MissedUnits=actual-best, DeferredSteps=delayed)


def summarize(probe, rss, summarize_trial):
    if (probe["A5Profile"] != "a5-smoke-v1" or probe["Seed"] != 1098 or
            tuple(v["Mode"] for v in probe["Variants"]) != MODES):
        raise ValueError("Invalid A7 control set or calibration")
    cases = []
    for variant in probe["Variants"]:
        mode, trials = variant["Mode"], variant["Trials"]
        case = summarize_trial({**probe, **variant}, rss, steps=9)
        rows = trials[0]["Rows"]
        cpu = [t["CpuNs"]/1000 for t in trials]
        if min(cpu) <= 0 or any(r["OverBudget"] or r["Attempt"] != r["Changed"] for r in rows):
            raise ValueError("Incomplete A7 comparison: CPU or budget")
        changes = [i+1 for i, r in enumerate(rows) if r["Changed"]]
        cases.append(dict(**case, **score(probe, mode, rows), Scenario=probe["Scenario"],
                          CpuUs=statistics.median(cpu), CpuSdUs=statistics.stdev(cpu),
                          SwitchSteps=changes, HeldBytes=max(r["HeldBytes"] for r in rows)))
    immediate = next(c for c in cases if c["Mode"] == "Sofort")
    best_cpu = min(c["CpuUs"] for c in cases)
    for case in cases:
        case["ExtraVsObservedMinUs"] = case["CpuUs"] - best_cpu
        case["ExtraVsFixedUs"] = case["CpuUs"] - cases[0]["CpuUs"]
        case["ExtraVsImmediateUs"] = case["CpuUs"] - immediate["CpuUs"]
    return cases


def report(context, results):
    yield f"A7 · Smoke · {context['RunId']} · keine Leistungswertung oder Wechselschwelle"
    yield "Fest und A5 behalten das Format. Sofort und die sieben Schutzvarianten nutzen fiktive Kosten."
    yield "S = getrennte Grenzen, D = Mindestdauer, N = Nettovorteil. Schritte zählen ab 1."
    yield "Offen = Schritte mit positivem Modellvorteil ohne Wechsel. Verlust = Mehrkosten zum besten Modellpfad."
    yield "Modelleinheiten sind keine Zeiten. CPU und Dauer je Folge in µs, Median ± Stichproben-SD über 3 Folgen."
    yield "CPU-Abstand = Abstand zum kleinsten beobachteten CPU-Median im Block, keine gesicherte Einsparung."
    yield "Max = längster Schritt. Spitze = geschätzte Chunk-Bytes. RSS gilt gemeinsam für alle Varianten im Block."
    for r in results:
        if r["Mode"] == "Fest":
            yield (f"\n{r['Edge']}³ {r['Type']} ab {r['Start']} · {r['Scenario']} · "
                   f"RSS {r['PeakRssBytes'] or 'k.A.'} B")
        steps = ",".join(map(str, r["SwitchSteps"])) or "–"
        yield (f"{r['Mode']:6}  {r['Changes']} Wechsel ({steps}) · offen {r['DeferredSteps']} · "
               f"Verlust {r['MissedUnits']} Einheiten · CPU {r['CpuUs']:.1f} ± {r['CpuSdUs']:.1f} · "
               f"CPU-Abstand {r['ExtraVsObservedMinUs']:.1f} · Dauer {r['TotalUs']:.1f} ± {r['SdUs']:.1f} · Max {r['MaxUs']:.1f} · Spitze {r['PeakBytes']} B")
