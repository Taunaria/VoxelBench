"""Run one isolated Unity editor correctness check on macOS, never a timing run."""
import argparse
import datetime
import fcntl
import json
import os
import plistlib
from pathlib import Path
import subprocess
import sys
import uuid

ROOT = Path(__file__).resolve().parents[1]
PROJECT = ROOT / "unity/VoxelBench"
OUTPUT = ROOT / "artifacts/unity"
VERSION = "6000.3.21f1"
EDITOR = Path("/Volumes/Development/apps/UnityHub/Editors") / VERSION / "Unity.app/Contents/MacOS/Unity"


def preflight(benchmark):
    tools = {"Unity", "UnityShaderCompiler", "bee_backend", "il2cpp", "xcodebuild",
             "clang", "swift-frontend", "dotnet", "ninja", "gradle"}
    processes = subprocess.check_output(["ps", "-axo", "comm="], text=True).splitlines()
    busy = tools.intersection(Path(line.strip()).name for line in processes)
    load = os.getloadavg()[0]
    cores = os.cpu_count()
    if not processes or busy or not cores or load >= cores * (0.25 if benchmark else 0.8):
        raise RuntimeError(f"Deferred: load {load:.2f} on {cores} CPUs, build tools {sorted(busy)}")
    return load


def run(args, folder, report):
    editor = Path(os.environ.get("UNITY_EDITOR", EDITOR)).resolve()
    if not editor.is_file() or len(editor.parents) < 2:
        raise RuntimeError(f"Set UNITY_EDITOR to the {VERSION} executable")
    with (editor.parents[1] / "Info.plist").open("rb") as info:
        bundle = plistlib.load(info)
    if (bundle.get("CFBundleVersion"), bundle.get("UnityBuildNumber")) != (VERSION, "c02631ffc030"):
        raise RuntimeError(f"Set UNITY_EDITOR to the {VERSION} executable")
    with (OUTPUT / "editor.lock").open("a") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError as exc:
            raise RuntimeError("Deferred: VoxelBench editor already in use") from exc
        report["Load1m"] = preflight(args.profile == "Benchmark")
        result = folder / "editor.json"
        log = folder / "editor.log"
        env = dict(os.environ, VB_RUN_ID=report["RunId"], VB_PROFILE=args.profile,
                   VB_DATA_ROOT=str(args.data_root.resolve()), VB_RESULT=str(result))
        command = [editor, "-batchmode", "-nographics", "-projectPath", PROJECT,
                   "-logFile", log, "-executeMethod", "VoxelBench.Editor.SelfTest.Run"]
        process = subprocess.run(command, env=env, stdout=sys.stderr, timeout=300)
        report["EditorExitCode"] = process.returncode
        # Unity can report success even if a serialized settings file failed to load.
        if "Unable to parse file ProjectSettings/" in log.read_text(encoding="utf-8", errors="replace"):
            raise RuntimeError("Invalid Unity project settings, check editor.log")
        if not result.is_file():
            raise RuntimeError("Missing editor result, check editor.log for license, import or compile errors")
        data = json.loads(result.read_text(encoding="utf-8"))
        if (data["RunId"] != report["RunId"] or data["Profile"] != args.profile or
                data["ExitCode"] != process.returncode):
            raise RuntimeError("Editor result does not match this run")
        report.update(data)
        report["UnityBuild"] = bundle["UnityBuildNumber"]
        if process.returncode or data["Error"]:
            raise RuntimeError(data["Error"] or "Unity failed")
        if data["Data"]["Dataset"] != "B01" or len(data["Data"]["Cases"]) != 12:
            raise RuntimeError("Incomplete B01 result")


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--profile", choices=["Smoke", "Development", "Benchmark"], default="Smoke")
    parser.add_argument("--exclusive", action="store_true", help="Confirm an exclusive benchmark window")
    parser.add_argument("--data-root", type=Path, default=ROOT, help="Root containing reference and datasets")
    args = parser.parse_args()
    if (args.profile == "Benchmark") != args.exclusive:
        parser.error("Benchmark requires --exclusive, other profiles forbid it")

    run_id = uuid.uuid4().hex
    folder = OUTPUT / run_id
    folder.mkdir(parents=True)
    report = {"Schema": "unity-selftest-v1", "RunId": run_id, "Profile": args.profile,
              "Utc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
              "PerformanceEligible": False}
    try:
        report["BenchHead"] = subprocess.check_output(
            ["git", "-C", ROOT, "rev-parse", "HEAD"], text=True).strip()
        run(args, folder, report)
    except (OSError, RuntimeError, ValueError, KeyError, TypeError, subprocess.SubprocessError) as exc:
        report.update(ExitCode=1, Error=str(exc))
        print(exc, file=sys.stderr)
    path = folder / "result.json"
    path.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(path)
    return report["ExitCode"]


if __name__ == "__main__":
    sys.exit(main())
