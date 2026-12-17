"""Check repeatability of supply-layouts runs and write paired results to CSV."""
import argparse
import csv
import json
import sys
from pathlib import Path
from statistics import median


def load(path):
    runs = {}
    prefix = "OPENRTS_NAVIGATION_LOCAL "
    for line in path.read_text().splitlines():
        if not line.startswith(prefix):
            continue
        row = json.loads(line[len(prefix):])
        name = row["case"]
        if name in runs or row["layout"]["name"] != name or row["ticks"] != 7200 or row["tickRate"] != 25:
            raise ValueError(f"{path}: unexpected fixture or duration in {name}")
        if len(row["yards"]) != 6 or row["navigation"]["noRoute"]:
            raise ValueError(f"{path}: missing convoy or route in {name}")
        for group, yard in zip(row["groups"], row["yards"], strict=True):
            window = min(group["observedUntil"], 2400) - group["issuedAt"] + 1
            if (yard["name"] != group["name"] or yard["window"] != window or yard["members"] != 16
                    or not 0 <= yard["arrived"] <= 16 or (yard["last"] is None) != (yard["arrived"] < 16)
                    or not (16 - yard["arrived"]) * window <= yard["cappedTicks"] <= 16 * window):
                raise ValueError(f"{path}: inconsistent arrivals in {name}")
        runs[name] = row
    if len(runs) != 144:
        raise ValueError(f"{path}: expected 144 cases, got {len(runs)}")
    return runs


def collect(paths, mode):
    samples = [load(p) for p in paths]
    rows = samples[0]
    timings = {name: [] for name in rows}
    for path, sample in zip(paths, samples):
        if sample.keys() != rows.keys():
            raise ValueError(f"{path}: different cases")
        for name, run in sample.items():
            parallel = (run.pop("workers"), run.pop("reverseJobs"))
            times = run.pop("stepMilliseconds")
            allocated = run.pop("allocatedStepBytesOnThread")
            if parallel == (4, False):
                timings[name].append((times["total"], times["p95"] * 1000, allocated))
            elif parallel != (1, True):
                raise ValueError(f"{path}: unexpected worker settings")
            if run["layout"]["mode"] != mode or run != rows[name]:
                raise ValueError(f"{path}: mode mismatch or non-deterministic result in {name}")
    for name, row in rows.items():
        if not timings[name]:
            raise ValueError("Provide at least one four-worker run per mode")
        row["performance"] = [round(median(series), 3) for series in zip(*timings[name])]
    return rows


def metrics(row):
    yards = row["yards"]
    last = [max(a["last"], b["last"]) / 25 if a["last"] and b["last"] else None
            for a, b in zip(yards[::2], yards[1::2])]
    supply = row["supply"]
    return [supply["credits"], round(supply["creditsPerSecond"], 5), sum(y["arrived"] for y in yards),
            round(sum(y["cappedTicks"] for y in yards) / 96 / 25, 4), *last,
            supply["depotBypassSteps"], supply["earlyTurnSteps"], *row["performance"]]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--control", nargs="+", required=True, type=Path)
    parser.add_argument("--candidate", nargs="+", required=True, type=Path)
    parser.add_argument("--mode", choices=["both", "depot", "entrance"], default="both")
    args = parser.parse_args()
    control = collect(args.control, "supply-layouts-control")
    candidate = collect(args.candidate, "supply-layouts" + ("" if args.mode == "both" else "-" + args.mode))
    if control.keys() != candidate.keys():
        raise ValueError("Different control and candidate cases")
    fields = ["credits", "credits_per_second", "arrivals", "capped_mean_s", "wave1_s", "wave2_s", "wave3_s",
              "depot_steps", "entrance_steps", "total_ms", "p95_us", "allocated_thread_bytes"]
    writer = csv.writer(sys.stdout, lineterminator="\n")
    writer.writerow(["case", *[f"{mode}_{field}" for mode in ("control", args.mode) for field in fields]])
    for name, run in candidate.items():
        old = control[name]
        if run["layout"] != dict(old["layout"], mode=run["layout"]["mode"]):
            raise ValueError(f"Different layout in {name}")
        writer.writerow([name, *metrics(old), *metrics(run)])


if __name__ == "__main__":
    main()
