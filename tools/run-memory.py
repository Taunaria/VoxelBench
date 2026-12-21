"""Run the P5 matrix serially in an isolated copy of the fixed VoxelNexus source."""
import argparse
from datetime import datetime, timezone
from hashlib import sha256
from itertools import product
import json
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess
import tempfile
from uuid import uuid4

REVISION = "a65c24eccb1128dd277074d41ad013b059f2ae96"
ROOT = Path(__file__).resolve().parents[1]
COUNTS = {8: 256, 16: 64, 32: 8, 64: 2}
PATTERNS = ("Air", "Homogeneous", "ThinWalls", "Opening", "Destroyed", "Organic", "Checkerboard", "Random")


def utc():
    return datetime.now(timezone.utc).isoformat()


def output(*args):
    return subprocess.check_output(args, text=True).strip()


def build(repository, work):
    nexus = work / "nexus"
    nexus.mkdir()
    with tempfile.TemporaryFile() as archive:
        subprocess.run(["git", "-C", repository, "archive", REVISION, "Directory.Build.props",
                        "Directory.Packages.props", "NuGet.Config", "VoxelNexus.slnx", "benchmarks", "src"],
                       stdout=archive, check=True)
        archive.seek(0)
        subprocess.run(["tar", "-xf", "-", "-C", nexus], stdin=archive, check=True)
    runner = work / "ChunkMemory"
    runner.mkdir()
    sources = [Path(__file__).resolve()]
    for name in ("ChunkMemory.csproj", "Program.cs"):
        sources.append(Path(shutil.copy(ROOT / "tools" / "ChunkMemory" / name, runner)))
    digest = sha256(b"".join(path.read_bytes() for path in sources)).hexdigest()
    subprocess.run(["dotnet", "build", runner, "-c", "Release", "-m:1"], cwd=work, check=True)
    return runner / "bin/Release/net10.0/ChunkMemory.dll", digest


def measure(dll, edge, pattern, variant, series):
    started = utc()
    args = ["/usr/bin/time", "-l", "dotnet", dll, str(edge), pattern, variant, str(COUNTS[edge])]
    result = subprocess.run(args, cwd=dll.parent, text=True, capture_output=True, timeout=300,
                            env={**os.environ, "LC_ALL": "C", "DOTNET_TieredCompilation": "0"})
    if result.returncode:
        raise RuntimeError(f"{edge}/{pattern}/{variant}: {result.stderr}")
    peak = re.search(r"(\d+)\s+maximum resident set size", result.stderr)
    row = json.loads(result.stdout)
    if (row["Edge"], row["Pattern"], row["Variant"]) != (edge, pattern, variant):
        raise ValueError("Unexpected measurement")
    return dict(row, Series=series, StartedUtc=started, EndedUtc=utc(),
                PeakRssBytes=int(peak[1]) if peak else None)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("repository", type=Path)
    args = parser.parse_args()
    if platform.system() != "Darwin":
        parser.error("P5 uses macOS /usr/bin/time -l and sysctl")
    work = Path(tempfile.mkdtemp(prefix="vbh-memory-")).resolve()
    print(f"Workspace: {work}", flush=True)
    dll, digest = build(args.repository.resolve(), work)
    header = dict(Profile="memory-v1", RunId=str(uuid4()), StartedUtc=utc(), Revision=REVISION,
                  BenchHead=output("git", "-C", ROOT, "rev-parse", "HEAD"), RunnerSha256=digest,
                  OS=platform.platform(), CPU=output("sysctl", "-n", "machdep.cpu.brand_string"),
                  Architecture=platform.machine(), RamBytes=int(output("sysctl", "-n", "hw.memsize")),
                  Configuration="Release", TieredCompilation=False)
    cases = [(n, p, ("Binary", "FullBool")) for n, p in product((8, 16), ("Sparse", "Checkerboard"))]
    cases += [(n, p, ("FullUInt32", "Flex")) for n, p in product(COUNTS, PATTERNS)]
    raw = work / "memory.jsonl"
    with raw.open("x", encoding="utf-8") as file:
        print(json.dumps(header), file=file)
        for series in range(1, 6):
            for edge, pattern, variants in cases:
                for variant in variants if series % 2 else reversed(variants):
                    row = measure(dll, edge, pattern, variant, series)
                    print(json.dumps(dict(row, RunId=header["RunId"])), file=file, flush=True)
            print(f"Complete series {series}/5", flush=True)
        print(json.dumps(dict(RunId=header["RunId"], EndedUtc=utc())), file=file)
    print(raw)


if __name__ == "__main__":
    main()
