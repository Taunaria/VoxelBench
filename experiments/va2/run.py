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
    for series in range(1, 6):
        raw = path / f"{series}.jsonl"
        before = os.getloadavg()
        with raw.open("xb") as stream:
            result = subprocess.run(["/usr/bin/time", "-l", "dotnet", CLI, "va2", mode, str(series),
                                     *([selected] if selected else [])],
                                    stdout=stream, stderr=subprocess.PIPE, text=True, cwd=ROOT,
                                    env=dict(os.environ, DOTNET_TieredCompilation="0"))
        match = re.search(r"(\d+)\s+maximum resident set size", result.stderr)
        if result.returncode or not match or not int(match[1]):
            raise RuntimeError(result.stderr)
        context["Runs"].append(dict(Series=series, Before=before, After=os.getloadavg(),
                                    PeakRss=int(match[1]), Sha256=sha256(raw.read_bytes()).hexdigest()))
        print(series, datetime.now(timezone.utc), context["Runs"][-1], flush=True)
    (path / "context.json").write_text(json.dumps(context, indent=2) + "\n")
    subprocess.run([sys.executable, Path(__file__).with_name("summary.py"), path], check=True)


if __name__ == "__main__":
    main(*sys.argv[1:])
