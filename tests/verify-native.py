"""Regression checks for a real, local P11 smoke bundle. No player or build required."""
import copy
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
from native_report import compare


def verify(bundle):
    summary = compare(bundle)
    checks = [
        ("On", "Burst", False),
        ("On", "BurstLibrarySha256", None),
        ("Off", "BurstLibrarySha256", bundle["On"]["BurstLibrarySha256"]),
        ("On", "SourceSha256", "0" * 64),
        ("On", "RunId", bundle["Off"]["RunId"]),
        ("On", "Cases", bundle["On"]["Cases"][:-1]),
        ("Off", "Cases", bundle["Off"]["Cases"][:-1] + bundle["Off"]["Cases"][:1]),
        ("P10", "Backend", "Mono" if bundle["On"]["Backend"] == "IL2CPP" else "IL2CPP"),
        ("P10", "ManifestSha256", "0" * 64),
        ("P10", "Development", True),
        ("Off", "CopyTicks", -1),
        ("On", "PreparationTicks", 0),
        ("On", "Cases", 0, "Path", "WithoutBurst"),
        ("On", "Cases", 0, "VerifiedCalls", 83),
        ("Off", "Cases", 0, "Path", "WithBurst"),
        ("On", "Cases", 0, "ReturnSums", 2, -1),
        ("Off", "Cases", 0, "Case", "Actual", -1),
        ("P10", "Cases", 0, "Case", "Unit", "invalid"),
        ("On", "Cases", 0, "SampleTicks", 1, 0),
        ("Off", "Cases", 0, "MedianNs", 0),
        ("On", "Cases", 0, "SampleSdNs", -1),
    ]
    for *path, key, value in checks:
        changed = copy.deepcopy(bundle)
        parent = changed
        for part in path:
            parent = parent[part]
        parent[key] = value
        try:
            compare(changed)
        except ValueError:
            continue
        raise AssertionError(f"Accepted invalid value at {path} {key}")
    if compare(bundle) != summary:
        raise AssertionError("Inconsistent report")
    print(f'{bundle["On"]["Backend"]}: 48 native results, 24 references, {len(checks)} rejected mutations')


if __name__ == "__main__":
    verify(json.loads(Path(sys.argv[1]).read_bytes()))
