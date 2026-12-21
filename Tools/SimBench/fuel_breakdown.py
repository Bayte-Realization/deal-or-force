"""After verify_fuel_trace.py, describe a K01 directory without rerunning the game."""
import csv
from collections import Counter, defaultdict
from pathlib import Path
from statistics import mean
import sys


def describe(root):
    def rows(name):
        with (root / (name + ".csv")).open(encoding="utf-8-sig", newline="") as stream:
            yield from csv.DictReader(stream)

    weeks = {int(r["day"]): {k: float(v) if v else None for k, v in r.items()} for r in rows("weekly")}
    days = list(range(735, 2921, 7))
    if list(weeks) != list(range(7, 2921, 7)):
        raise ValueError("Expected all 417 market weeks")
    orders = {(7 * ((int(r["day"]) + 6) // 7), r["actor"]) for r in rows("completed") if r["power_plant"] == "1"}
    country = defaultdict(dict)
    tags = {}
    for row in rows("nations"):
        day, nation = int(row["day"]), row["id"]
        if day >= 728:
            tags[nation] = row["tag"]
            country[day][nation] = (float(row["demand"]), float(row["made"]), float(row["satisfaction"]))

    def weekly(field):
        return mean(weeks[d][field] for d in days)

    # Country-weeks are classified anew, not permanent geopolitical blocs.
    gaps, growth, annual = Counter(), Counter(), defaultdict(Counter)
    output = defaultdict(Counter)
    counts = Counter()
    for day in days:
        year = (day - 1) // 365 + 1
        counts[year] += 1
        for nation, (demand, made, satisfaction) in country[day].items():
            missing = demand * (1 - satisfaction)
            gaps["none" if made == 0 else "partial" if made < demand else "enough"] += missing
            annual[year][nation] += missing
            output[year][nation] += made
            previous = country[day - 7].get(nation)
            if previous is None:
                growth["appeared"] += demand
            else:
                growth["with_plant" if (day, nation) in orders else "without_plant"] += demand - previous[0]
        for nation in country[day - 7].keys() - country[day].keys():
            growth["disappeared"] -= country[day - 7][nation][0]

    gap = weekly("demand") - weekly("served")
    if abs(sum(gaps.values()) / len(days) - gap) > 0.00001:
        raise ValueError("Country gap differs from the published world totals")
    if abs(sum(growth.values()) - (weeks[days[-1]]["demand"] - weeks[728]["demand"])) > 0.00001:
        raise ValueError("Change in demand does not reconcile")

    print("weekly", {k: round(weekly(k), 6) for k in ("made", "drawn", "demand", "imports", "exports", "served", "available_to_users", "stock")})
    print("mean_coverage", mean(weeks[d]["coverage"] for d in days if weeks[d]["demand"] > 0))
    print("unmet_by_group", {k: round(gaps[k] / len(days), 6) for k in ("none", "partial", "enough")})
    print("change_in_weekly_orders_from_728_to_2919", dict(growth))
    print("total_fuel_deposits_min_max", min(w["fuel_deposits"] for w in weeks.values()), max(w["fuel_deposits"] for w in weeks.values()))
    unmatched = weekly("made") + weekly("drawn") + weekly("imports") - weekly("exports") - weekly("available_to_users")
    print("unmatched", unmatched, "imports_without_routes", weekly("imports") - weekly("routed"),
          "served_minus_available", weekly("served") - weekly("available_to_users"))

    # Absolute contributions use the same national IDs in both years. Newly
    # appearing and disappearing countries have zero values outside their lives.
    changes = Counter({n: annual[8][n] / counts[8] - annual[3][n] / counts[3] for n in tags})
    top = changes.most_common(5)
    print("unmet_growth_8_vs_3", sum(changes.values()), "positive", sum((+changes).values()),
          "largest", [(i, tags[i], round(x, 6)) for i, x in top])
    leaders = [n for n, _ in output[3].most_common(5)]
    print("top_five_by_year_3_output", [(n, tags[n]) for n in leaders],
          "same_group_years_3_and_8", [sum(output[y][n] for n in leaders) / counts[y] for y in (3, 8)])
    for key, value in (("first_unmet", lambda r: r["coverage"] is not None and r["coverage"] < 0.985),
                       ("first_made_below_demand", lambda r: r["made"] < r["demand"])):
        print(key, next((d for d, r in weeks.items() if value(r)), None))
    low = [d for d in days if weeks[d]["coverage"] is not None and weeks[d]["coverage"] < 0.75]
    end = days[-1]
    while end in low:
        end -= 7
    print("weeks_below_75_percent", len(low), "consecutive_final_weeks", (days[-1] - end) // 7,
          "starting", end + 7 if end < days[-1] else None)


if __name__ == "__main__":
    describe(Path(sys.argv[1]))
