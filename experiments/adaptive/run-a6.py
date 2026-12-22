"""A6 or A7 serial smoke only. Requires an idle Mac, Release CLI and verified A5 input."""
import argparse
import a7
from datetime import datetime, timezone
from hashlib import sha256
import json
import os
from pathlib import Path
import platform
import re
import shutil
import statistics
import subprocess
import tempfile
from uuid import uuid4

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
CLI = ROOT / "artifacts/bin/VoxelBench/release/VoxelBench.dll"
REVISION = "a65c24eccb1128dd277074d41ad013b059f2ae96"


def output(*args):
    return subprocess.check_output(args, cwd=ROOT, text=True).strip()


def utc():
    return datetime.now(timezone.utc).isoformat()


def build(repository, work, controls):
    nexus = work / "nexus"
    nexus.mkdir()
    with tempfile.TemporaryFile() as archive:
        subprocess.run(["git", "-C", repository, "archive", REVISION, "Directory.Build.props",
                        "Directory.Packages.props", "NuGet.Config", "VoxelNexus.slnx", "src"],
                       stdout=archive, check=True)
        archive.seek(0)
        subprocess.run(["tar", "-xf", "-", "-C", nexus], stdin=archive, check=True)
    probe = work / "Runtime"
    probe.mkdir()
    digest = sha256(Path(__file__).read_bytes())
    if controls:
        digest.update((HERE / "a7.py").read_bytes())
    for path in [HERE / "Runtime/DynamicProbe.csproj", HERE / "Runtime/Program.cs", CLI]:
        digest.update(Path(shutil.copy(path, probe)).read_bytes())
    subprocess.run(["dotnet", "build", probe, "-c", "Release", "-m:1"], cwd=work, check=True)
    return probe / "bin/Release/net10.0/DynamicProbe.dll", digest.hexdigest()


def summarize(p, rss, steps=7):
    trials = p["Trials"]
    rows = trials[0]["Rows"]
    stable = lambda trial: [{k: v for k, v in r.items() if k != "Ticks"} for r in trial["Rows"]]
    if len(trials) != 3 or len(rows) != steps or any(stable(t) != stable(trials[0]) for t in trials):
        raise ValueError("Inconsistent replay")
    changes = [r for r in rows if r["Changed"]]
    if (p["Mode"] == "Fest" or p["Mode"] == "A5" and "smoke" in p["A5Profile"]) and changes:
        raise ValueError("Unexpected switch")
    for r in rows:
        if r["Changed"] != (r["Source"] != r["Target"]):
            raise ValueError("Inconsistent transition")
    worst = max((r for t in trials for r in t["Rows"]), key=lambda r: r["Ticks"])
    micros = 1e6 / p["Frequency"]
    totals = [t["TotalTicks"] * micros for t in trials]
    return dict(Type=p["Type"], Edge=p["Edge"], Start=p["Start"], Mode=p["Mode"],
                Attempts=sum(r["Attempt"] for r in rows), Changes=len(changes),
                Returns=sum(r["Target"] == p["Start"] for r in changes),
                Reasons=list(dict.fromkeys(r["Reason"] for r in rows)),
                TotalUs=statistics.median(totals), SdUs=statistics.stdev(totals),
                Slowest=worst["Step"], MaxUs=worst["Ticks"] * micros,
                PeakBytes=max(r["PeakBytes"] for r in rows), PeakRssBytes=rss,
                OverBudget=sum(r["OverBudget"] for r in rows),
                AllocatedBytes=statistics.median(t["AllocatedBytes"] for t in trials),
                CheckUs=statistics.median(t["CheckTicks"] * micros for t in trials))


def report(context, results):
    yield f"A6 · Smoke · {context['RunId']} · keine Leistungswertung oder Wechselschwelle"
    yield f"A5 {context['A5Profile']} · Budget gehalten {context['Held']} B, Spitze {context['Peak']} B"
    yield "Fest bleibt unverändert. A5 entscheidet vor dem Lesen. Kontrolle fordert sieben Wechsel an."
    yield "Pro Folge 7 Schritte. Gesamtzeit inkl. Aufbau und Freigabe, Median ± Stichproben-SD über 3 Folgen."
    yield "Höchste Schrittzeit über alle Folgen. Chunk-Spitze geschätzt, RSS für den ganzen Prozess."
    yield "Zusätzlicher Sollabgleich getrennt. Budgetverletzungen zählen Schritte nach dem Austauschversuch."
    for r in results:
        yield (f"\n{r['Edge']}³ {r['Type']} ab {r['Start']} · {r['Mode']} · "
               f"{r['Changes']}/{r['Attempts']} Wechsel, davon {r['Returns']} zurück · {', '.join(r['Reasons'])}")
        yield (f"  Gesamt {r['TotalUs']:.1f} ± {r['SdUs']:.1f} µs · Maximum {r['MaxUs']:.1f} µs "
               f"({r['Slowest']}) · Sollabgleich {r['CheckUs']:.1f} µs")
        yield (f"  Spitze {r['PeakBytes']} B · RSS {r['PeakRssBytes'] or 'k.A.'} B · "
               f"Allokationen {r['AllocatedBytes']} B · Budgetverletzungen {r['OverBudget']}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("repository", type=Path)
    parser.add_argument("a5", type=Path)
    parser.add_argument("--a7", action="store_true", help="Run the fixed A7 hysteresis controls")
    parser.add_argument("--held", type=int, default=524288)
    parser.add_argument("--peak", type=int, default=1048576)
    args = parser.parse_args()
    if platform.system() != "Darwin" or not all(0 < n < 2**63 for n in (args.held, args.peak)):
        parser.error("Requires macOS and positive Int64 budgets")
    if args.a7 and (args.held, args.peak) != (524288, 1048576):
        parser.error("A7 requires the default budgets for the unrestricted model comparison")
    name = "a7" if args.a7 else "a6"
    b01 = json.loads(output("dotnet", CLI, "b01", "verify", "."))
    work = Path(tempfile.mkdtemp(prefix=f"vbh-{name}-")).resolve()
    print(work, flush=True)
    calibration = work / "a5.jsonl"
    shutil.copyfile(args.a5, calibration)
    digest = sha256(calibration.read_bytes()).hexdigest()
    dll, runner = build(args.repository.resolve(), work, args.a7)
    context = dict(Profile=f"{name}-smoke-v1", RunId=str(uuid4()), StartedUtc=utc(), Revision=REVISION,
                   BenchHead=output("git", "rev-parse", "HEAD"), RunnerSha256=runner,
                   B01=b01, Load=output("uptime"), CPU=output("sysctl", "-n", "machdep.cpu.brand_string"),
                   OS=platform.platform(), Calibration=digest, Held=args.held, Peak=args.peak,
                   Warmups=1, Samples=3, Configuration="Release", TieredCompilation=False)
    results, traces = [], {}
    raw = work / f"{name}.jsonl"
    with raw.open("x", encoding="utf-8") as file:
        print(json.dumps(context), file=file)
        for edge in (8, 16):
            for start in ("FullBool", "Binary", "FullUInt32", "Flex"):
                for item in (a7.SCENARIOS if args.a7 else ("Fest", "A5", "Kontrolle")):
                    mode = "A7" if args.a7 else item
                    extra = [item] if args.a7 else []
                    began = utc()
                    proc = subprocess.run(["/usr/bin/time", "-l", "dotnet", dll, str(edge), start, mode,
                                           str(args.held), str(args.peak), calibration, *extra],
                                          cwd=work, text=True, capture_output=True, timeout=60,
                                          env={**os.environ, "LC_ALL": "C", "DOTNET_TieredCompilation": "0"})
                    if proc.returncode:
                        raise RuntimeError(f"{edge} {start} {item}: {proc.stderr}")
                    rss = re.search(r"(\d+)\s+maximum resident set size", proc.stderr)
                    peak = int(rss[1]) if rss else None
                    p = json.loads(proc.stdout)
                    if (p["Edge"], p["Start"], p["Scenario" if args.a7 else "Mode"], p["Calibration"]) != (edge, start, item, digest):
                        raise ValueError("Unexpected probe")
                    if traces.setdefault((edge, p["Type"], item if args.a7 else None), p["TraceSha256"]) != p["TraceSha256"]:
                        raise ValueError("Different traces")
                    context["A5Profile"] = p["A5Profile"]
                    if args.a7:
                        results.extend(a7.summarize(p, peak, summarize))
                    else:
                        results.append(summarize(p, peak))
                    print(json.dumps(dict(StartedUtc=began, EndedUtc=utc(), PeakRssBytes=peak, Probe=p)),
                          file=file, flush=True)
        context["EndedUtc"] = utc()
        print(json.dumps(dict(RunId=context["RunId"], EndedUtc=context["EndedUtc"])), file=file)
    context["RawSha256"] = sha256(raw.read_bytes()).hexdigest()
    (work / "summary.json").write_text(json.dumps(dict(Context=context, Cases=results), indent=2))
    render = a7.report if args.a7 else report
    (work / "report.txt").write_text("\n".join(render(context, results)) + "\n", encoding="utf-8")
    print(work / "report.txt")


if __name__ == "__main__":
    main()
