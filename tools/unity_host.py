"""Shared macOS checks for isolated VoxelBench Unity runs."""
import os
from pathlib import Path
import plistlib
import subprocess

ROOT = Path(__file__).resolve().parents[1]
PROJECT = ROOT / "unity/VoxelBench"
OUTPUT = ROOT / "artifacts/unity"
VERSION = "6000.3.21f1"
EDITOR = Path("/Volumes/Development/apps/UnityHub/Editors") / VERSION / "Unity.app/Contents/MacOS/Unity"


def preflight(benchmark):
    tools = {"Unity", "UnityLinker", "UnityShaderCompiler", "bee_backend", "il2cpp", "xcodebuild",
             "clang", "swift-frontend", "dotnet", "ninja", "gradle"}
    processes = subprocess.check_output(["ps", "-axo", "pid=,pcpu=,comm="], text=True).splitlines()
    busy = set()
    for line in processes:
        pid, cpu, path = line.split(None, 2)
        name = Path(path).name
        if "/Volumes/Unity/source/" in path and ".app/Contents/MacOS/" in path:
            busy.add("Unity player")
        if name not in tools:
            continue
        # Roslyn can stay idle long after a build has finished. Never print process arguments.
        if name == "dotnet" and cpu == "0.0" and not benchmark:
            args = subprocess.run(["ps", "-p", pid, "-o", "args="], capture_output=True, text=True)
            if args.returncode == 0 and "/VBCSCompiler.dll " in args.stdout:
                continue
        busy.add(name)
    load = os.getloadavg()[0]
    cores = os.cpu_count()
    if not processes or busy or not cores or load >= cores * (0.25 if benchmark else 0.8):
        raise RuntimeError(f"Deferred: load {load:.2f} on {cores} CPUs, build tools {sorted(busy)}")
    return load


def checked_editor():
    editor = Path(os.environ.get("UNITY_EDITOR", EDITOR)).resolve()
    if not editor.is_file() or len(editor.parents) < 2:
        raise RuntimeError(f"Set UNITY_EDITOR to the {VERSION} executable")
    with (editor.parents[1] / "Info.plist").open("rb") as info:
        bundle = plistlib.load(info)
    if (bundle.get("CFBundleVersion"), bundle.get("UnityBuildNumber")) != (VERSION, "c02631ffc030"):
        raise RuntimeError(f"Set UNITY_EDITOR to the {VERSION} executable")
    return editor, bundle["UnityBuildNumber"]
