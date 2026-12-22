"""Serial A3 memory, A4 conversion or A5 selection measurements on macOS. Run only on an idle machine after the CLI Release build."""
import argparse
import base64
from datetime import datetime, timezone
from hashlib import sha256
import json
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess
import tempfile
from uuid import uuid4

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
REVISION = "a65c24eccb1128dd277074d41ad013b059f2ae96"


def output(*args):
    return subprocess.check_output(args, text=True, cwd=ROOT).strip()


def utc():
    return datetime.now(timezone.utc).isoformat()


def build(repository, work, conversion):
    nexus = work / "nexus"
    nexus.mkdir()
    with tempfile.TemporaryFile() as archive:
        subprocess.run(["git", "-C", repository, "archive", REVISION, "Directory.Build.props",
                        "Directory.Packages.props", "NuGet.Config", "VoxelNexus.slnx", "src"],
                       stdout=archive, check=True)
        archive.seek(0)
        subprocess.run(["tar", "-xf", "-", "-C", nexus], stdin=archive, check=True)
    probe = work / "Memory"
    probe.mkdir()
    digest = sha256(Path(__file__).read_bytes())
    files = [HERE / "Memory/Probe.csproj"]
    if conversion:
        files.extend([HERE / "Conversion/Trace.cs", HERE / "Conversion/Program.cs"])
    else:
        files.append(HERE / "Memory/Program.cs")
    for path in files:
        digest.update(Path(shutil.copy(path, probe)).read_bytes())
    subprocess.run(["dotnet", "build", probe, "-c", "Release", "-m:1"], cwd=work, check=True)
    return probe / "bin/Release/net10.0/Probe.dll", digest.hexdigest()


def pairs(manifest, benchmark):
    for case in manifest["Cases"]:
        if not benchmark and (case["Edge"] != 8 or case["TargetPercent"] not in (0, 50, 100)):
            continue
        for layout in case["Variants"]:
            yield case["Edge"], layout["Mask"], ("FullBool", "Binary")
            yield case["Edge"], layout["Materials"], ("FullUInt32", "Flex")
    for layout in manifest["MaterialControl"]["Variants"]:
        yield 8, layout["Materials"], ("FullUInt32", "Flex")


def measure(dll, folder, edge, data, variant, workload=None, seed=None):
    start = utc()
    args = ["/usr/bin/time", "-l", "dotnet", dll, str(edge), variant, folder / data["Path"], data["Sha256"]]
    if workload:
        args.append(workload)
    if seed is not None:
        args.append(str(seed))
    result = subprocess.run(args, cwd=dll.parent, text=True, capture_output=True, timeout=120,
                            env={**os.environ, "LC_ALL": "C", "DOTNET_TieredCompilation": "0"})
    if result.returncode:
        raise RuntimeError(f"{data['Path']} / {variant}: {result.stderr}")
    peak = re.search(r"(\d+)\s+maximum resident set size", result.stderr)
    probe = json.loads(result.stdout)
    if workload and probe["Workload"] != workload:
        raise ValueError("Unexpected workload")
    if (probe["Edge"], probe["Source" if workload else "Variant"], probe["InputSha256"]) != (edge, variant, data["Sha256"]):
        raise ValueError("Unexpected measurement")
    return dict(Input=data["Path"], StartedUtc=start, EndedUtc=utc(), Probe=probe,
                PeakRssBytes=int(peak[1]) if peak else None)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("repository", type=Path)
    parser.add_argument("a1")
    parser.add_argument("a2")
    parser.add_argument("--benchmark", action="store_true", help="full matrix, exclusive window required")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--selection", action="store_true", help="A5 disjoint patterns and trace seeds")
    mode.add_argument("--conversion", action="store_true", help="A4 paired conversion and access costs")
    parser.add_argument("--budget", type=int, help="A4 maximum process RSS in bytes")
    args = parser.parse_args()
    if args.budget is not None and (not args.conversion or not 0 < args.budget < 2**63):
        parser.error("--budget requires --conversion and a positive Int64")
    if platform.system() != "Darwin":
        parser.error("Requires macOS /usr/bin/time -l and sysctl.")
    cli = ROOT / "artifacts/bin/VoxelBench/release/VoxelBench.dll"
    check = json.loads(output("dotnet", cli, "a2", "verify", ".", args.a1, args.a2))
    path = Path(check["Path"])
    manifest = path.read_bytes()
    if sha256(manifest).hexdigest() != check["ManifestSha256"]:
        raise ValueError("A2 manifest changed after verification")
    cases = list(pairs(json.loads(manifest), args.benchmark))
    seeds = {}
    if args.selection:
        # The CLI reconstructs and verifies this partition from the pinned A2 manifest.
        doc = json.loads(manifest)
        for case in [*doc["Cases"], doc["MaterialControl"]]:
            if case["TargetPercent"] in (0, 100):
                continue
            for layout in case["Variants"]:
                for key in ("Mask", "Materials"):
                    seeds[layout[key]["Path"]] = 1095 if layout["Pattern"] in ("Compact", "Random") else 1096
        cases = [row for row in cases if row[1]["Path"] in seeds]
    conversion = args.conversion or args.selection
    phase = "a5" if args.selection else "a4" if args.conversion else "a3"
    work = Path(tempfile.mkdtemp(prefix=f"vbh-{phase}-")).resolve()
    print(f"Workspace: {work}", flush=True)
    dll, digest = build(args.repository.resolve(), work, conversion)
    if conversion:
        subprocess.run(["dotnet", dll, "check"], cwd=work, check=True)
    run = str(uuid4())
    context = dict(Profile=phase + ("-benchmark-v1" if args.benchmark else "-smoke-v1"),
                   RunId=run, StartedUtc=utc(), Revision=REVISION, BenchHead=output("git", "rev-parse", "HEAD"),
                   RunnerSha256=digest, OS=platform.platform(), CPU=output("sysctl", "-n", "machdep.cpu.brand_string"),
                   Architecture=platform.machine(), RamBytes=int(output("sysctl", "-n", "hw.memsize")),
                   Configuration="Release", TieredCompilation=False)
    raw = work / f"{phase}.jsonl"
    with raw.open("x", encoding="utf-8") as file:
        header = dict(Context=context, Manifest=base64.b64encode(manifest).decode(), Load=output("uptime"))
        if conversion:
            header["RssBudgetBytes"] = args.budget
        print(json.dumps(header), file=file, flush=True)
        workloads = ("Read", "Write", "Mixed") if conversion else (None,) * 5
        for series, workload in enumerate(workloads, 1):
            for edge, data, variants in cases:
                for variant in variants if series % 2 else reversed(variants):
                    row = measure(dll, path.parent, edge, data, variant, workload, seeds.get(data["Path"]))
                    print(json.dumps(dict(row, Series=series, RunId=run)), file=file, flush=True)
            print(f"Series {series}/{len(workloads)}, {len(cases)} pairs", flush=True)
        print(json.dumps(dict(RunId=run, EndedUtc=utc())), file=file)
    print(raw)


if __name__ == "__main__":
    main()
