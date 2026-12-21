#!/usr/bin/env bash
set -euo pipefail

if [[ $# != 1 && ! ( $# == 4 && ${2-} =~ ^(8|16)$ ) && ! ( $# == 2 && ${2-} =~ ^--(matrix|pilot|long)$ ) ]]; then
    echo "Usage: bash tools/run-chunk-pair.sh <VoxelNexus repo> [--matrix | --pilot | --long | 8|16 Sparse|Checkerboard CountSetBits|CountClearBits|IsSet]" >&2
    exit 2
fi
revision=a65c24eccb1128dd277074d41ad013b059f2ae96
work=$(mktemp -d)
echo "Workspace: $work"
mkdir "$work/nexus"
git -C "$1" archive "$revision" Directory.Build.props Directory.Packages.props NuGet.Config \
    VoxelNexus.slnx benchmarks src | tar -xf - -C "$work/nexus"
repo=$(cd "$(dirname "$0")/.." && pwd)
cp -R "$repo/tools/ChunkPair" "$work/"
cd "$work/nexus"
shift
if [[ $# == 0 ]]; then set -- 8 Sparse CountSetBits; fi
if [[ $# == 1 && ( $1 == --pilot || $1 == --long ) ]]; then
    cd "$work/ChunkPair"
    head=$(git -C "$repo" rev-parse HEAD)
    digest=$(cat ../ChunkPair/*.cs ../ChunkPair/*.csproj | shasum -a 256 | cut -d' ' -f1)
    dotnet run -c Release --project ../ChunkPair -- "$revision" --pilot "$head" "$digest" | tee "$work/pilot.log"
    pilot=$(tail -1 "$work/pilot.log")
    (cd "$repo" && dotnet run -c Release --no-build --project src -- long-pilot "$pilot")
    if [[ $1 == --pilot ]]; then exit 0; fi
    dotnet run -c Release --no-build --project ../ChunkPair -- "$revision" --long "$head" "$digest"
    exit 0
fi
dotnet run -c Release --project ../ChunkPair -- "$revision" "$@"
