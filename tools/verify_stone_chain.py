"""Compare adjacent Stone Gates modes using the control, candidate and reversed candidate logs."""
import argparse
import csv
import json
from pathlib import Path
import sys


def load(path, mode):
    runs = {}
    for line in path.read_text().splitlines():
        if not line.startswith("OPENRTS_NAVIGATION_LOCAL "):
            continue
        run = json.loads(line.split(" ", 1)[1])
        name = run["case"]
        if name in runs or run["ticks"] != 6000 or run["relief"]["stone"]["mode"] != mode:
            raise ValueError(f"{path} contains a duplicate or unexpected run for {name}")
        del run["stepMilliseconds"]
        run.pop("allocatedStepBytesOnThread", None)
        runs[name] = run
    if len(runs) != 72:
        raise ValueError(f"Expected 72 runs in {path}, got {len(runs)}")
    return runs


def pairs(run):
    return " ".join(f"{p['first']}-{p['second']}" for p in run["relief"]["stone"]["pairs"])


def verified_runs(control, chain, reverse):
    if control.keys() != chain.keys() or chain.keys() != reverse.keys():
        raise ValueError("Different Stone Gates fixtures")
    for name, run in chain.items():
        old, other = control[name], reverse[name]
        if (run["workers"], run["reverseJobs"], other["workers"], other["reverseJobs"]) != (4, False, 1, True):
            raise ValueError(f"Expected four workers and one reversed worker in {name}")
        if run != dict(other, workers=4, reverseJobs=False):
            raise ValueError(f"Non-deterministic result in {name}")
        group = run["groups"][0]
        before = old["groups"][0]
        detail = run["relief"]
        if detail["stone"]["checkpoint"] != old["relief"]["stone"]["checkpoint"]:
            raise ValueError(f"Different initial traffic in {name}")
        if run["navigation"]["noRoute"] or run["navigation"]["adjusted"] or group["arrived"] < before["arrived"]:
            raise ValueError(f"Regression in {name}")
        yield name, old, run


def compare(control, chain, reverse, local=False, repeat=False):
    rescued = 0
    for name, old, run in verified_runs(control, chain, reverse):
        group = run["groups"][0]
        before = old["groups"][0]
        detail = run["relief"]
        plan = detail.get("chain", {})
        previous = old["relief"].get("chain", {})
        start = 4001
        if repeat:
            if plan != previous:
                raise ValueError(f"First planning pass changed in {name}")
            retry = detail.get("retry", {})
            first_finish = None
            if previous.get("planned"):
                first_finish = 4000 + previous["planningTicks"] - 1 + previous["ticks"]
            if retry:
                start = retry["start"]
                if (not first_finish or previous["planned"] != previous["completed"]
                        or start <= first_finish + 128 or before["arrivalT100"] is not None):
                    raise ValueError(f"Unexpected retry in {name}")
            plan = retry.get("plan", {})
            if plan.get("planned") and (retry["budgetExhausted"] or retry["tooLate"]):
                raise ValueError(f"Invalid retry commitment in {name}")
            if not plan.get("planned"):
                # An unsuccessful probe must leave even intermediate movement intact.
                expected = dict(old["relief"], stone=dict(old["relief"]["stone"], mode="RepeatChain"))
                if retry:
                    expected["retry"] = retry
                if run != dict(old, relief=expected):
                    raise ValueError(f"Passive retry changed simulation in {name}")
        elif local and previous.get("planned") and previous["sequence"] != plan.get("sequence"):
            raise ValueError(f"Lost a previously successful schedule in {name}")
        if plan.get("planned"):
            if plan["completed"] != plan["planned"] or plan["retreats"] != plan["returns"]:
                raise ValueError(f"Incomplete reservation in {name}")
            if local or repeat:
                participants = sorted({leg["actor"] for leg in plan["sequence"]})
                if (participants != plan["participants"] or not 0 < len(participants) < group["members"]
                        or plan["stale"] or plan["planningTicks"] < 1):
                    raise ValueError(f"Invalid reservation scope in {name}")
            if group["arrived"] == group["members"]:
                finish = start + plan.get("planningTicks", 1) - 1 + plan["ticks"] - 1
                if group["arrivalT100"] != finish or pairs(run) or run["navigation"]["movingCount"]:
                    raise ValueError(f"Unexpected completion in {name}")
            elif not local or group["arrived"] <= before["arrived"]:
                raise ValueError(f"No progress after reservation in {name}")
            rescued += 1
        elif run["stateHash"] != old["stateHash"] or detail["planarHash"] != old["relief"]["planarHash"]:
            raise ValueError(f"Unreserved motion changed in {name}")
        row = (name, group["members"], before["arrived"], group["arrived"], group["arrivalT100"],
               pairs(old), pairs(run), plan.get("retreats", 0), plan.get("returns", 0), plan.get("ticks", 0))
        if local or repeat:
            row += (before["arrivalT100"], len(plan.get("participants", [])), plan.get("planningTicks", 0),
                    plan.get("nodes", 0), plan.get("stale", False))
        if repeat:
            row += (first_finish, retry.get("start"), plan.get("edges", 0),
                    retry.get("budgetExhausted", False), retry.get("tooLate", False))
        yield row
    if not rescued:
        raise ValueError("No reservation exercised")


def check_schedule(name, plan):
    legs = plan["sequence"]
    if (len(legs) != plan["planned"] or len(legs) != plan["completed"]
            or sorted({leg["actor"] for leg in legs}) != plan["participants"]
            or sum(leg["ticks"] for leg in legs) != plan["serialTicks"]):
        raise ValueError(f"Incomplete row schedule in {name}")
    busy = [0] * plan["ticks"]
    away = set()
    ends = {}
    for leg in legs:
        actor, start = leg["actor"], leg["start"]
        end = start + leg["ticks"]
        if (start < 0 or end <= start or end > len(busy) or leg["path"][-1] != leg["end"]
                or actor in ends and (ends[actor][0] > start or ends[actor][1] != leg["from"])):
            raise ValueError(f"Invalid leg for {actor} in {name}")
        ends[actor] = end, leg["end"]
        if leg["kind"] == "Retreat":
            if actor in away:
                raise ValueError(f"Repeated retreat by {actor} in {name}")
            away.add(actor)
        if leg["kind"] == "Return":
            if actor not in away:
                raise ValueError(f"Unmatched return by {actor} in {name}")
            away.remove(actor)
        for t in range(start, end):
            busy[t] += 1
    if away or not all(busy) or plan["retreats"] != plan["returns"]:
        raise ValueError(f"Unfinished row manoeuvre in {name}")
    return max(busy)


def compare_row(control, candidate, reverse):
    rescued = 0
    for name, old, run in verified_runs(control, candidate, reverse):
        group, before = run["groups"][0], old["groups"][0]
        detail, prior = run["relief"], old["relief"]
        retry, previous = detail.get("retry", {}), prior.get("retry", {})
        plan = retry.get("plan", {})
        peak = 0
        if plan.get("serialTicks"):
            if (not previous or previous["plan"]["planned"] or previous["start"] != retry["start"]
                    or detail["chain"] != prior["chain"] or plan["stale"] or retry["tooLate"]
                    or retry["budgetExhausted"] or plan["planningTicks"] < 1):
                raise ValueError(f"Row approach replaced an existing plan in {name}")
            peak = check_schedule(name, plan)
            finish = retry["start"] + plan["planningTicks"] + plan["ticks"] - 2
            if (group["arrivalT100"] != finish or group["arrived"] != group["members"]
                    or before["arrived"] == group["arrived"] or pairs(run) or run["navigation"]["movingCount"]):
                raise ValueError(f"Unexpected row arrival in {name}")
            rescued += 1
        else:
            expected = dict(prior, stone=dict(prior["stone"], mode="RowChain"))
            if run != dict(old, relief=expected):
                raise ValueError(f"Unrelated motion changed in {name}")
        yield (name, group["members"], before["arrived"], group["arrived"], before["arrivalT100"],
               group["arrivalT100"], pairs(old), pairs(run), retry.get("start"), plan.get("planningTicks", 0),
               len(plan.get("participants", [])), plan.get("retreats", 0), plan.get("returns", 0),
               plan.get("serialTicks", plan.get("ticks", 0)), plan.get("ticks", 0), peak or int(bool(plan.get("ticks"))))
    if not rescued:
        raise ValueError("No row approach exercised")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_mutually_exclusive_group()
    modes.add_argument("--row", action="store_true", help="compare repeat, row and reversed row logs")
    modes.add_argument("--repeat", action="store_true", help="compare local, repeat and reversed repeat logs")
    modes.add_argument("--local", action="store_true", help="compare chain, local and reversed local logs")
    for key in ("control", "candidate", "reverse"):
        parser.add_argument(key, type=Path)
    args = parser.parse_args()
    if args.row:
        rows = list(compare_row(load(args.control, "RepeatChain"), load(args.candidate, "RowChain"),
                                load(args.reverse, "RowChain")))
        writer = csv.writer(sys.stdout, lineterminator="\n")
        writer.writerow(("case", "size", "repeat_arrived", "row_arrived", "repeat_t100", "row_t100",
                         "repeat_pairs", "row_pairs", "retry_start", "planning_ticks", "participants",
                         "retreats", "returns", "serial_ticks", "reserved_ticks", "peak_simultaneous"))
        writer.writerows(rows)
        sys.exit(0)
    if args.repeat:
        base, mode, a, b = "LocalChain", "RepeatChain", "local", "repeat"
    elif args.local:
        base, mode, a, b = "Chain", "LocalChain", "chain", "local"
    else:
        base, mode, a, b = "Fine", "Chain", "recovery", "chain"
    rows = list(compare(load(args.control, base), load(args.candidate, mode), load(args.reverse, mode),
                        local=args.local, repeat=args.repeat))
    writer = csv.writer(sys.stdout, lineterminator="\n")
    header = ("case", "size", f"{a}_arrived", f"{b}_arrived", f"{b}_t100",
              f"{a}_pairs", f"{b}_pairs", "retreats", "returns", "reserved_ticks")
    if args.local or args.repeat:
        header += (f"{a}_t100", "participants", "planning_ticks", "expanded_nodes", "stale")
    if args.repeat:
        header += ("first_finish", "retry_start", "retry_edges", "budget_exhausted", "too_late")
    writer.writerow(header)
    writer.writerows(rows)
