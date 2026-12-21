#!/usr/bin/env bash
set -euo pipefail

if [[ $# != 1 && $# != 4 && ! ( $# == 2 && ${2-} == --matrix ) ]]; then
    echo "Usage: bash tools/run-chunk-pair.sh <VoxelNexus repo> [--matrix | 8|16 Sparse|Checkerboard CountSetBits|CountClearBits|IsSet]" >&2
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
shift
if [[ $# == 0 ]]; then set -- 8 Sparse CountSetBits; fi
dotnet run -c Release --project ../ChunkPair -- "$revision" "$@"
