"""K01 checks for the standard 2024 market (7 days), 365-day milestones, years 1 to 8.
Usage: python Tools/SimBench/verify_fuel_trace.py SEED CONTROL_LOG TRACE_LOG TRACE_DIRECTORY
Writes one compact CSV to stdout. A failed invariant stops the comparison.
"""
import csv
import math
from collections import Counter, defaultdict
from pathlib import Path
import re
import sys


def check(ok, context):
    if not ok:
        raise ValueError(context)


def close(a, b, context):
    # The game accumulates single-precision route volumes. Parse the round-trip
    # strings as doubles and allow for the last digits when summing in Python.
    check(math.isclose(a, b, rel_tol=2e-6, abs_tol=2e-6), (context, a, b))


def log(path):
    data = Path(path).read_bytes()
    return data.decode("utf-16" if data.startswith(b"\xff\xfe") else "utf-8-sig")


def read(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        yield from csv.DictReader(stream)


def checkpoints(text, seed):
    marks = re.findall(r"^FUEL_CHECK seed=(\d+) day=(\d+) fp=([0-9A-F]{16}) rng=(\d+)\s*$", text, re.M)
    check([(int(s), int(d)) for s, d, _, _ in marks] == [(seed, d) for d in range(0, 2921, 365)],
          f"Incomplete or duplicate checkpoints for {seed}")
    return {int(d): (fp, rng) for _, d, fp, rng in marks}


def verify(seed, control_log, trace_log, root):
    trace = log(trace_log)
    marks = checkpoints(trace, seed)
    baseline = checkpoints(log(control_log), seed)
    for day in marks:
        check(marks[day] == baseline[day], ("observer changed campaign", day, marks[day], baseline[day]))

    def table(name):
        return read(root / (name + ".csv"))

    weekly = list(table("weekly"))
    days = list(range(7, 2921, 7))
    check([int(r["day"]) for r in weekly] == days, "Missing or repeated week")
    for r in weekly:
        check(r["market_day"] == r["day"], r)
        for key, value in r.items():
            if not value and key == "coverage" and float(r["demand"]) == 0:
                continue
            check(math.isfinite(float(value)), (key, value))
        if float(r["demand"]) > 0:
            close(float(r["coverage"]), float(r["served"]) / float(r["demand"]), r)
        else:
            check(not r["coverage"], "A week without demand must have blank coverage")

    # Rebuild all world sums from country quotes and all bilateral volumes
    # from individual transactions. Imports can also arrive without a named seller.
    sent, received = Counter(), Counter()
    total = defaultdict(Counter)
    routes = 0
    for r in table("routes"):
        day = int(r["day"])
        units = float(r["units"])
        check(units > 0 and float(r["seller_value"]) > 0, r)
        sent[day, r["seller"]] += units
        received[day, r["buyer"]] += units
        total[day]["routed"] += units
        total[day]["seller_value"] += float(r["seller_value"])
        routes += 1
    keys = ("made", "drawn", "stocked", "stock", "demand", "imports", "exports")
    seen = set()
    for r in table("nations"):
        day = int(r["day"])
        key = (day, r["id"])
        check(key not in seen, key)
        seen.add(key)
        for col in keys:
            total[day][col] += float(r[col])
        total[day]["served"] += float(r["satisfaction"]) * float(r["demand"])
        close(sent.pop(key, 0), float(r["exports"]), key)
        purchased = received.pop(key, 0)
        if purchased > float(r["imports"]):
            close(purchased, float(r["imports"]), key)
    check(not sent and not received and sorted(total) == days, "Missing market participant")
    for r in weekly:
        day = int(r["day"])
        for col in (*keys, "served", "routed", "seller_value"):
            close(total[day][col], float(r[col]), (day, col))

    completed, plants, commissioned = Counter(), Counter(), Counter()
    sequence = 0
    for r in table("completed"):
        day = int(r["day"])
        check(1 <= day <= 2920 and int(r["sequence"]) > sequence, r)
        sequence = int(r["sequence"])
        completed[day] += 1
        plants[day] += int(r["power_plant"])
        if int(r["power_plant"]):
            commissioned[day, r["actor"]] += 1
    stamp = f"FUEL_TRACE weeks={len(days)} routes={routes} completed={sum(completed.values())} plants={sum(plants.values())}"
    check(stamp in trace.splitlines(), "Incomplete run or changed construction/route counts")

    # Compare the two independent records on the standard 2024 runs. Order IDs
    # can be reused after an exit, including on the very same day. A project may
    # change owner, so match the chronicle to the owner's ID when work finished.
    open_sites, ready, paid = {}, Counter(), Counter()
    for r in sorted(table("projects"), key=lambda row: (int(row["day"]), row["action"] != "exit")):
        day, site = int(r["day"]), r["project"]
        check(0 <= day <= 2920 and 0 <= float(r["progress"]) <= 1, r)
        if r["action"] != "exit":
            check(r["action"] in ("initial", "enter") and site not in open_sites, r)
            open_sites[site] = r
            continue
        old = open_sites.pop(site, None)
        check(old and old["building"] == r["building"] and float(old["paid"]) <= float(r["paid"]), r)
        if r["building"] == "PowerPlant" and float(r["progress"]) >= 0.999:
            ready[day, r["actor"]] += 1
            paid[day] += float(r["paid"])
    check(ready == commissioned, ("unmatched plant records", ready - commissioned, commissioned - ready))

    dates = list(table("anniversaries"))
    check([int(r["day"]) for r in dates] == list(marks), "Missing anniversary")
    writer = csv.writer(sys.stdout, lineterminator="\n")
    writer.writerow("seed,year,market_day,weeks,positive_demand,mean_made,mean_demand,mean_drawn,mean_routed,mean_served,mean_coverage,weeks_below_985_per_mille,anniversary_coverage,plants_completed,plant_orders_paid,fp,rng".split(","))
    for year, annual in enumerate(dates[1:], 1):
        end = 365 * year
        group = [r for r in weekly if end - 365 < int(r["day"]) <= end]
        last = group[-1]
        check(annual["market_day"] == last["day"], end)
        for col in (*keys, "routed", "seller_value", "served", "available_to_users"):
            close(float(annual[col]), float(last[col]), (end, col))
        for col, ledger in (("plants_completed", plants), ("completed", completed)):
            check(int(annual[col]) == sum(n for d, n in ledger.items() if d <= end), (end, col))
        wanted = [r for r in group if float(r["demand"]) > 0]

        def mean(rows, col):
            return f"{sum(float(r[col]) for r in rows) / len(rows):.6f}" if rows else ""

        writer.writerow([seed, year, last["day"], len(group), len(wanted),
                         *(mean(group, col) for col in ("made", "demand", "drawn", "routed", "served")),
                         mean(wanted, "coverage"), sum(float(r["coverage"]) < 0.985 for r in wanted),
                         annual["coverage"], sum(n for d, n in plants.items() if end - 365 < d <= end),
                         f"{sum(v for d, v in paid.items() if end - 365 < d <= end):.6f}", *marks[end]])


if __name__ == "__main__":
    _, seed, control_log, trace_log, root = sys.argv
    verify(int(seed), control_log, trace_log, Path(root))
