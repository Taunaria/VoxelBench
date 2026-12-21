#!/usr/bin/env bash
set -euo pipefail
if [[ $# != 1 ]]; then
    echo "Usage: bash tools/run-managed.sh <VoxelNexus repo>" >&2
    exit 2
fi
root=$(cd "$(dirname "$0")/.." && pwd)
revision=a65c24eccb1128dd277074d41ad013b059f2ae96
work=$(mktemp -d)
echo "Workspace: $work"
mkdir "$work"/{nexus,managed,reference,datasets}
cp -R "$root/reference/B01" "$work/reference/"
cp -R "$root/datasets/B01" "$work/datasets/"
dotnet "$root/artifacts/bin/VoxelBench/release/VoxelBench.dll" b01 verify "$work"
git -C "$1" archive "$revision" Directory.Build.props Directory.Packages.props NuGet.Config \
    VoxelNexus.slnx benchmarks src | tar -xf - -C "$work/nexus"
cp "$root/experiments/managed/"{*.cs,ManagedSmoke.csproj} "$work/managed/"
cp "$root/unity/VoxelBench/Assets/Runtime/Kernels.cs" "$work/managed/"
cd "$work/managed"
dotnet build ManagedSmoke.csproj -c Release -m:1
head=$(git -C "$root" rev-parse HEAD)
hardware=$(sysctl -n machdep.cpu.brand_string)
load=$(uptime)
DOTNET_TieredCompilation=0 dotnet bin/Release/net10.0/ManagedSmoke.dll "$work" "$revision" "$head" "$hardware" "$load" "$work/smoke.json"
python3 "$root/tests/verify-managed.py" "$work/smoke.json" "$root"
mkdir -p "$root/artifacts/managed"
out=$(mktemp -d "$root/artifacts/managed/run.XXXXXXXX")
cp "$work/smoke.json" "$out/"
echo "$out/smoke.json"
