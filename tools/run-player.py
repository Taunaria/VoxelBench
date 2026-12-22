"""Build and smoke-test one macOS arm64 player in a disposable copy of P9."""
import argparse
import datetime
import fcntl
import hashlib
import json
import os
import platform
import shutil
import statistics
import subprocess
import sys
import time
import uuid

from unity_host import ROOT, PROJECT, OUTPUT, VERSION, checked_editor, preflight


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def command(*args):
    return subprocess.check_output(args, text=True, cwd=ROOT).strip()


def wait_for_player_slot():
    # Build workers can outlive the editor process and load averages decay slowly.
    deadline = time.monotonic() + 300
    while True:
        try:
            return preflight(False)
        except RuntimeError as exc:
            if time.monotonic() >= deadline:
                raise
            print(exc, file=sys.stderr)
            time.sleep(10)


def source_hash(project):
    sources = hashlib.sha256()
    for path in sorted(p for part in ("Assets", "Packages", "ProjectSettings") for p in (project / part).rglob("*")):
        if path.is_file():
            sources.update(path.relative_to(project).as_posix().encode() + b"\0")
            sources.update(bytes.fromhex(sha(path)))

    return sources.hexdigest()


def burst_flags(mode):
    return [] if mode == "on" else ["--burst-disable-compilation"]


def burst_hash(app, mode):
    libraries = list(app.rglob("*burst_generated*"))
    if mode != "on":
        if libraries:
            raise RuntimeError("Unexpected Burst library in control build")
        return None
    library = app / "Contents/PlugIns/lib_burst_generated.bundle"
    if libraries != [library] or command("lipo", "-archs", library) != "arm64":
        raise RuntimeError("Missing or ambiguous Burst AOT library")
    return sha(library)


def runner_hash(backend, app):
    binary = app / "Contents/MacOS/VoxelBench"
    if command("lipo", "-archs", binary) != "arm64":
        raise RuntimeError("Expected arm64 player")
    name = "GameAssembly.dylib" if backend == "IL2CPP" else "VoxelBench.Runtime.dll"
    libraries = list(app.rglob(name))
    if len(libraries) != 1:
        raise RuntimeError(f"Expected one {name} in the player")
    library = libraries[0]
    return sha(library)


def build_player(backend, folder, env):
    editor, build = checked_editor()
    project = folder / "project"
    for part in ("Assets", "Packages", "ProjectSettings"):
        shutil.copytree(PROJECT / part, project / part)
    log = folder / "build.log"
    context = dict(Profile="unity-player-smoke-v1", PerformanceEligible=False,
                   BenchHead=command("git", "rev-parse", "HEAD"), SourceSha256=source_hash(project),
                   UnityBuild=build, Configuration="Release", Architecture="arm64",
                   Hardware=command("sysctl", "-n", "machdep.cpu.brand_string"),
                   OS=platform.platform(), StartedUtc=datetime.datetime.now(datetime.timezone.utc).isoformat())
    mode = env["VB_NATIVE"]
    if env["VB_LIFECYCLE"]:
        context.update(Profile="unity-lifecycle-v1", NativeMode=mode, LifecycleProfile=env["VB_LIFECYCLE"])
    elif env["VB_JOBS"]:
        context.update(Profile="unity-jobs-v1", NativeMode=mode, JobsProfile=env["VB_JOBS"])
    elif mode:
        context.update(Profile="unity-native-smoke-v1", NativeMode=mode)
    context["LoadBeforeBuild"] = preflight(False)
    start = time.monotonic_ns()
    subprocess.run([editor, "-batchmode", "-nographics", "-quit", *burst_flags(mode),
                    "-projectPath", project, "-buildTarget", "StandaloneOSX", "-logFile", log,
                    "-executeMethod", "VoxelBench.Editor.PlayerBuild.Run"],
                   env=env, stdout=sys.stderr, check=True, timeout=1200)
    context["BuildNs"] = time.monotonic_ns() - start
    if "Unable to parse file ProjectSettings/" in log.read_text(errors="replace"):
        raise RuntimeError("Invalid project settings")
    context["RunnerSha256"] = runner_hash(backend, folder / "VoxelBench.app")
    aot = burst_hash(folder / "VoxelBench.app", mode)
    if mode:
        context.update(BurstLibrarySha256=aot, BuildLogSha256=sha(log))
    return context


def run(backend, folder, resume, mode, jobs, lifecycle):
    if platform.machine() != "arm64" or sys.platform != "darwin":
        raise RuntimeError("Requires native macOS arm64")
    env = dict(os.environ, VB_BACKEND=backend, VB_NATIVE=mode, VB_JOBS=jobs, VB_LIFECYCLE=lifecycle, VB_RUN_ID=folder.name,
               VB_DATA_ROOT=str(ROOT), VB_OUTPUT=str(folder))
    app = folder / "VoxelBench.app"
    binary = app / "Contents/MacOS/VoxelBench"
    record = folder / "build.json"
    if resume:
        if any((folder / name).exists() for name in ("ready", "player.log", "player.json", "smoke.json")):
            raise RuntimeError("Player already started, use a fresh build")
        saved = json.loads(record.read_text())
        context = saved["Context"]
        if (context.get("LifecycleProfile", "") != lifecycle or
                context.get("NativeMode", "") != mode or context.get("JobsProfile", "") != jobs or
                context.get("BurstLibrarySha256") != burst_hash(app, mode) or
                (mode and context["BuildLogSha256"] != sha(folder / "build.log")) or
                saved["RunId"] != folder.name or saved["Backend"] != backend or
                saved["ExecutableSha256"] != sha(binary) or context["RunnerSha256"] != runner_hash(backend, app)
                or context["SourceSha256"] != source_hash(PROJECT)):
            raise RuntimeError("Saved build does not match the requested player or sources")
    else:
        context = build_player(backend, folder, env)
        record.write_text(json.dumps(dict(RunId=folder.name, Backend=backend,
                                          ExecutableSha256=sha(binary), Context=context), indent=2))
    if lifecycle:
        from lifecycle_report import run_series
        run_series(folder, binary, env, context, wait_for_player_slot)
        return
    context["LoadBeforeRun"] = wait_for_player_slot()
    start = time.time_ns()
    subprocess.run([binary, "-batchmode", "-nographics", *burst_flags(mode),
                    "-logFile", folder / "player.log"], env=env, stdout=sys.stderr, check=True, timeout=90)
    ready = folder / "ready"
    context["StartupNs"] = ready.stat().st_mtime_ns - start
    context["FinishedUtc"] = datetime.datetime.now(datetime.timezone.utc).isoformat()
    raw = json.loads((folder / "player.json").read_text())
    if (ready.read_text() != folder.name or raw["RunId"] != folder.name or raw["Backend"] != backend
            or raw["Unity"] != VERSION or raw["Burst"] != (mode == "on")
            or raw["Development"] or raw.get("JobsProfile", "") != jobs):
        raise RuntimeError("Player result mismatch")
    if jobs:
        from jobs_report import validate
        validate({**context, **raw})
    else:
        if len(raw["Cases"]) != 24:
            raise RuntimeError("Incomplete matrix")
        for row in raw["Cases"]:
            values = [ticks * 1e9 / raw["TimerHz"] / row["CallsPerSample"] for ticks in row["SampleTicks"]]
            row.update(MedianNs=statistics.median(values), SampleSdNs=statistics.stdev(values))
        if mode:
            from native_report import validate
            validate({**context, **raw}, mode)
    export = folder / "smoke.json"
    export.write_text(json.dumps({**context, **raw}, indent=2, allow_nan=False) + "\n")
    print(export, flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("backend", choices=["Mono", "IL2CPP"])
    profiles = parser.add_mutually_exclusive_group()
    profiles.add_argument("--lifecycle", choices=["smoke", "development"], default="",
                          help="P13 managed and native lifecycle comparison")
    profiles.add_argument("--jobs", choices=["smoke", "development"], default="",
                          help="P12 Burst jobs, limited smoke case or explicit development matrix")
    profiles.add_argument("--native", choices=["off", "on"], default="",
                        help="P11 native kernels with Burst off or on (default: managed P10)")
    parser.add_argument("--resume", type=uuid.UUID, help="RunId of an unstarted local build")
    args = parser.parse_args()
    folder = OUTPUT / (args.resume or uuid.uuid4()).hex
    if not args.resume:
        folder.mkdir(parents=True)
    print(f"Workspace: {folder}", flush=True)
    with (OUTPUT / "editor.lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        run(args.backend, folder, args.resume, "on" if args.jobs or args.lifecycle else args.native,
            args.jobs, args.lifecycle)


if __name__ == "__main__":
    try:
        main()
    except (OSError, RuntimeError, ValueError, KeyError, subprocess.SubprocessError) as exc:
        sys.exit(str(exc))
