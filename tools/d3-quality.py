#!/usr/bin/env python3
"""Mark diagnostic rows with conservative between-process variability warnings."""
import json
from pathlib import Path
import statistics
import sys


def warnings(row):
    medians = row["process_medians_ns"]
    if len(medians) not in (5, 8, 12, 16, 24) or any(v <= 0 for v in medians):
        raise ValueError("complete positive process medians required")
    span = (max(medians) - min(medians)) / statistics.median(medians)
    flags = []
    if span > .10:
        flags.append("process-median-span-over-10-percent")
    if len(medians) != 5:
        flags.append("insufficient-independent-p95")
    elif row["n"] < 50:
        flags.append("p95-under-50-samples")
    if row["retained_bytes_estimate"] is None and row["operation"] not in ("density-trace", "instance-trace"):
        flags.append("retained-memory-unknown")
    return {"relative_process_median_span": span, "warnings": flags}


def main():
    if len(sys.argv) != 2:
        raise SystemExit("usage: python3 tools/d3-quality.py <archive>")
    path = Path(sys.argv[1])
    rows = json.loads((path / "summary.json").read_bytes())
    output = []
    for row in rows:
        key = {k: row[k] for k in ("scenario", "edge", "variant", "operation")}
        if "phase" in row:
            key["phase"] = row["phase"]
        output.append({**key, **warnings(row)})
    target = path / "quality.json"
    if target.exists():
        raise SystemExit("quality.json already exists; preserve the previous evaluation")
    target.write_text(json.dumps(output, indent=2), encoding="utf-8")
    print(f"D3 quality warnings: {sum(bool(r['warnings']) for r in output)} / {len(output)} rows")


if __name__ == "__main__":
    main()
