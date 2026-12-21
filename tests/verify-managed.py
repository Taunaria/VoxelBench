"""Check an exported P8 smoke run independently of the managed runner."""
import hashlib
import json
import math
import statistics
import sys
from pathlib import Path


def require(condition, message):
    if not condition:
        raise ValueError(message)


def check_measurement(value, calls):
    require(value["CallsPerSample"] == calls, "wrong sample size")
    for metric in ("Nanoseconds", "AllocatedBytes"):
        data = value[metric]
        values = data["Values"]
        require(len(values) == 5 and all(math.isfinite(x) and x >= 0 for x in values), metric)
        require(statistics.median(values) == data["Median"], "median")
        require(math.isclose(statistics.stdev(values), data["SampleSd"], abs_tol=1e-9), "sample SD")


def verify(run, manifest):
    source = json.loads(manifest)
    require(run["Profile"] == "managed-smoke-v1" and run["PerformanceEligible"] is False, "profile")
    require(run["Dataset"] == source["Dataset"] == "B01" and run["Revision"] == source["Revision"]
            and run["ManifestSha256"] == hashlib.sha256(manifest).hexdigest(), "source")
    require(run["Samples"] == 5 and run["WarmupCalls"] == 3 and run["Configuration"] == "Release", "job")
    require(run["TieredCompilation"] is False, "tiered compilation")
    require(run["CellsChecked"] == 9216 and run["QueriesChecked"] == 4096, "coverage")
    for key in ("LinearSource", "WordsSource", "QuerySource", "BenchHead", "RunnerSha256", "RunId", "Hardware", "Runtime", "LoadBeforeRun",
                "OS", "Architecture", "StartedUtc", "FinishedUtc"):
        require(run[key], key)
    states = {(c["Edge"], c["Pattern"]) for c in source["Cases"]}
    for prep in run["Preparation"]:
        states.remove((prep["Edge"], prep["Pattern"]))
        for phase in ("Setup", "FullToLinear", "BinaryToWords", "CoordinatesToQueries"):
            check_measurement(prep[phase], 1)
    require(not states, "missing preparation")
    pending = {(c["Edge"], c["Pattern"], c["Operation"], variant): c
               for c in source["Cases"] for variant in ("Full", "Binary", "Linear", "Words")}
    require(len(pending) == 48, "incomplete manifest")
    for row in run["Cases"]:
        case = pending.pop((row["Edge"], row["Pattern"], row["Operation"], row["Variant"]))
        for k in ("Type", "Seed", "Unit", "Expected"):
            require(row[k] == case[k], k)
        require(row["Actual"] == case["Expected"] and row["Algorithm"] and row["Layout"], "result")
        check_measurement(row["Core"], 16)
    require(not pending, "missing cases")


if __name__ == "__main__":
    try:
        verify(json.loads(Path(sys.argv[1]).read_bytes()),
               (Path(sys.argv[2]) / "reference/B01/manifest.json").read_bytes())
    except (ValueError, KeyError, TypeError, OSError) as exc:
        sys.exit(f"Invalid managed smoke: {exc}")
    print("B01 managed smoke OK: 12 cases x 4 variants, 4 setup/copy groups. No ranking.")
