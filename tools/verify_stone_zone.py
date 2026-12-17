"""Verify the live Stone Gates benchmark against the original sweep and emit per-case CSV."""
import argparse
import csv
import sys
from pathlib import Path

from verify_stone_chain import load


def zone(run):
    area = run["relief"]["stone"]["zone"]
    count = run["actors"]
    if (area["inside"] == count) != (area["allSince"] is not None):
        raise ValueError(f"Inconsistent arrival time for {run['case']}")
    if not 0 <= area["inside"] <= count or not area["slotRadius"] <= area["radiusCells"] <= 6:
        raise ValueError(f"Incorrect arrival zone for {run['case']}")
    return area


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("sweep", "game", "reverse"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    base = load(args.sweep, "Normal")
    current = load(args.game, "Automatic")
    reverse = load(args.reverse, "Automatic")
    if not base.keys() == current.keys() == reverse.keys():
        raise ValueError("Different Stone Gates fixtures")
    rows = []
    for name, run in current.items():
        other = reverse[name]
        if (run["workers"], run["reverseJobs"], other["workers"], other["reverseJobs"]) != (4, False, 1, True):
            raise ValueError(f"Expected four workers and one reversed worker in {name}")
        if run != dict(other, workers=4, reverseJobs=False):
            raise ValueError(f"Non-deterministic result in {name}")
        old = base[name]
        a, b = zone(old), zone(run)
        if a["radiusCells"] != b["radiusCells"] or a["slotRadius"] != b["slotRadius"] or old["actors"] != run["actors"]:
            raise ValueError(f"Different destination zone in {name}")
        if b["inside"] < a["inside"] or run["navigation"]["noRoute"] or run["navigation"]["adjusted"]:
            raise ValueError(f"Arrival regression in {name}")
        rows.append([name, run["actors"], b["radiusCells"], a["inside"], b["inside"],
                     a["allSince"], b["allSince"], round(b["farthest"], 3),
                     old["groups"][0]["arrived"], run["groups"][0]["arrived"],
                     old["navigation"]["searches"], run["navigation"]["searches"],
                     run["relief"]["stone"]["laterRequests"], run["navigation"]["yields"]])
    writer = csv.writer(sys.stdout, lineterminator="\n")
    writer.writerow(["case", "units", "radius_cells", "inside_before", "inside_game", "all_since_before",
                     "all_since_game", "farthest_cells_game", "exact_before", "exact_game",
                     "local_searches_before", "local_searches_game", "later_group_requests_game", "yields_game"])
    writer.writerows(rows)


if __name__ == "__main__":
    main()
