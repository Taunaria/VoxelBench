#!/usr/bin/env bash
set -euo pipefail
if [[ $# != 1 ]]; then
    echo "Usage: bash tools/check-b01.sh <VoxelNexus repo>" >&2
    exit 2
fi
root=$(cd "$(dirname "$0")/.." && pwd)
revision=a65c24eccb1128dd277074d41ad013b059f2ae96
work=$(mktemp -d)
echo "Workspace: $work"
cli="$root/artifacts/bin/VoxelBench/release/VoxelBench.dll"
dotnet "$cli" b01 verify "$root"
dotnet "$cli" b01 generate "$work/a"
dotnet "$cli" b01 generate "$work/b"
diff -qr "$work/a" "$work/b"
for dir in reference/B01 datasets/B01; do
    diff -qr "$work/a/$dir" "$root/$dir"
done
mkdir "$work/nexus" "$work/B01Check"
git -C "$1" archive "$revision" Directory.Build.props Directory.Packages.props NuGet.Config \
    VoxelNexus.slnx benchmarks src | tar -xf - -C "$work/nexus"
cp "$root/tools/B01Check/"{Program.cs,B01Check.csproj} "$work/B01Check/"
cd "$work/B01Check"
dotnet build B01Check.csproj -c Release -m:1
dotnet bin/Release/net10.0/B01Check.dll "$work/a" "$revision"
