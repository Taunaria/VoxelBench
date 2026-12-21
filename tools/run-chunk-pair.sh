#!/usr/bin/env bash
set -euo pipefail

if [[ $# != 1 && $# != 4 ]]; then
    echo "Usage: bash tools/run-chunk-pair.sh <VoxelNexus repo> [8|16 Sparse|Checkerboard CountSetBits|CountClearBits|IsSet]" >&2
    exit 2
fi
revision=a65c24eccb1128dd277074d41ad013b059f2ae96
work=$(mktemp -d)
echo "Workspace: $work"
mkdir "$work/nexus"
git -C "$1" archive "$revision" Directory.Build.props Directory.Packages.props NuGet.Config \
    VoxelNexus.slnx benchmarks src | tar -xf - -C "$work/nexus"
cp -R "$(dirname "$0")/ChunkPair" "$work/"
cd "$work/nexus"
dotnet run -c Release --project ../ChunkPair -- "$revision" "${2-8}" "${3-Sparse}" "${4-CountSetBits}"
