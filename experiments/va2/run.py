"""Serial VA2 measurements on macOS, with a new directory per run."""
from datetime import datetime, timezone
from hashlib import sha256
import json
import os
from pathlib import Path
import platform
import re
import subprocess
import sys
import uuid

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'tools'))
from measurement_plan import DIGEST, validate_batch
CLI = ROOT / "artifacts/bin/VoxelBench/release/VoxelBench.dll"


def output(*args):
    return subprocess.check_output(args, cwd=ROOT, text=True).strip()


def main(mode, selected=None):
    if mode not in ("matrix", "smoke"):
        raise ValueError(mode)
    if selected and mode != "matrix":
        raise ValueError("World selection requires matrix")
    path = ROOT / "artifacts/va2" / uuid.uuid4().hex
    path.mkdir(parents=True)
    print(path, flush=True)
    context = dict(Mode=mode, Selected=selected, Head=output("git", "rev-parse", "HEAD"),
                   Changes=output("git", "status", "--short"), Cli=sha256(CLI.read_bytes()).hexdigest(),
                   SDK=output("dotnet", "--version"), System=platform.platform(),
                   CPU=output("sysctl", "-n", "machdep.cpu.brand_string"),
                   Ram=int(output("sysctl", "-n", "hw.memsize")), TieredCompilation=0, Runs=[])
    context.update(Adaptive=1, Method=2, PlanSha256=DIGEST)
    calibration_runs = []
    def run(calibration, series):
        directory = path/"calibration" if calibration else path
        directory.mkdir(exist_ok=True)
        if sha256(CLI.read_bytes()).hexdigest() != context["Cli"]:
            raise ValueError("CLI changed")
        profile = "smoke" if calibration else mode
        world = None if calibration else selected
        raw = directory / f"{series}.jsonl"
        before = os.getloadavg()
        with raw.open("xb") as stream:
            result = subprocess.run(["/usr/bin/time", "-l", "dotnet", CLI, "va2", profile, str(series),
                                     *([world] if world else [])],
                                    stdout=stream, stderr=subprocess.PIPE, text=True, cwd=ROOT,
                                    env=dict(os.environ, DOTNET_TieredCompilation="0"))
        match = re.search(r"(\d+)\s+maximum resident set size", result.stderr)
        (directory/f"{series}.stderr.txt").write_text(result.stderr)
        if result.returncode:
            raise SystemExit(result.returncode)
        if not match or not int(match[1]):
            raise RuntimeError(result.stderr)
        runs = calibration_runs if calibration else context["Runs"]
        runs.append(dict(Series=series, Before=before, After=os.getloadavg(),
                                    PeakRss=int(match[1]), Sha256=sha256(raw.read_bytes()).hexdigest()))
        print(series, datetime.now(timezone.utc), runs[-1], flush=True)
        (directory/"context.json").write_text(json.dumps(dict(context, Runs=runs, Mode=profile, Selected=world)))
        header, *items, footer = map(json.loads, raw.read_bytes().splitlines())
        if (header["Series"] != series or not footer["Complete"] or
                header["Profile"] != f"va2-{profile}-v2" or (calibration and len(items) != 33)):
            raise ValueError("incomplete probe")
        for item in items:
            for sample in item["Samples"]:
                validate_batch(sample, item["Name"], header["Frequency"], header["ClockStepTicks"])
        return (datetime.fromisoformat(footer["Ended"])-datetime.fromisoformat(header["Started"])).total_seconds()

    def summarize():
        for script in (Path(__file__).with_name("summary.py"), ROOT/"tests/verify-va2.py"):
            subprocess.run([sys.executable, "-B", script, path], check=True)
        groups = {}
        for case in json.loads((path/"summary.json").read_bytes())["Cases"]:
            for name, stats in case["Operations"].items():
                key = case["Name"], case["Edge"], name
                groups.setdefault(key, {})[case["Format"]] = stats["ProcessMediansNs"]
        return groups

    controlled(ROOT, "va2", run, summarize, 12, path, design="va2" if mode == "matrix" and not selected else None)


if __name__ == "__main__":
    sys.path.insert(0, str(ROOT / 'tools'))
    from measurement_guard import controlled
    main(*sys.argv[1:])
