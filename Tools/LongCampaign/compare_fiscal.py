"""Cross-check completed SimBench --long-campaign-watch --watch-fiscal runs."""
import argparse
import csv
import math
import sys
from datetime import date
from pathlib import Path


def check(ok, message):
    if not ok:
        raise ValueError(message)


def markers(line):
    # A trailing checkpoint directory may contain spaces and equals signs.
    fields = {}
    for part in line.partition(" dir=")[0].split()[1:]:
        key, sep, value = part.partition("=")
        check(sep and value and key not in fields, f"invalid or repeated field {part!r}")
        fields[key] = value
    return fields


def fiscal(f, sample):
    counts = "landed population movement_landed movement_landless other_landless arrears arrears_population interest_arrears spending_arrears low_stability low_stability_population"
    values = {k: int(f[k]) for k in counts.split()}
    check(min(values.values()) >= 0, "negative count")
    for key in ("gdp", "treasury", "debt", "stability_weighted", "stability_unweighted"):
        values[key] = float(f[key])
        check(math.isfinite(values[key]), f"nonfinite {key}")
    n, pop = values["landed"], values["population"]
    check(n > 0 and pop > 0 and values["gdp"] > 0 and values["debt"] >= 0, "invalid denominator or debt")
    check(all(0 <= values[k] <= 1 for k in ("stability_weighted", "stability_unweighted")), "invalid stability")
    check(values["movement_landed"] <= n and n + values["other_landless"] +
          values["movement_landless"] == int(sample["countries"]), "owners do not reconcile with WATCH_SAMPLE")
    for k in ("arrears", "low_stability"):
        check(values[k] <= n and values[k + "_population"] <= pop, f"invalid {k} numerator")
    a, b = values["interest_arrears"], values["spending_arrears"]
    check(max(a, b) <= values["arrears"] <= a + b, "invalid union of interest and spending arrears")
    return values


def parse(path):
    begin = end = pending = None
    samples = {}
    initial_rng = initial_signature = None
    line_no = 0
    try:
        with path.open(encoding="utf-8-sig") as src:
            for line_no, line in enumerate(src, 1):
                line = line.strip()
                kind = line.partition(" ")[0]
                if not kind.startswith("WATCH_"):
                    continue
                check(kind != "WATCH_FAIL", "WATCH_FAIL present")
                check(end is None, "additional watch data after WATCH_PASS")
                if kind == "WATCH_BEGIN":
                    check(begin is None, "multiple WATCH_BEGIN records")
                    begin = markers(line)
                    key = (begin["scenario"], int(begin["seed"]))
                    origin, target = map(date.fromisoformat, (begin["start"], begin["target"]))
                    days = int(begin["days"])
                    check((target - origin).days == days > 0, "invalid declared duration")
                    identity = (origin, begin["map"], int(begin["provinces"]), int(begin["tick_h"]), begin["history"])
                    due = [origin] + [date(y, 1, 1) for y in range(origin.year + 1, target.year + 1)]
                    if due[-1] != target:
                        due.append(target)
                    continue
                check(begin is not None, "missing WATCH_BEGIN")
                if kind == "WATCH_LOAD":
                    f = markers(line)
                    check(f["equal"] == "True" and f["expected"] == f["actual"], "checkpoint mismatch")
                if kind == "WATCH_SAFE":
                    f = markers(line)
                    if f["day"] == "0":
                        initial_signature = f["signature"]
                if kind not in ("WATCH_FISCAL", "WATCH_SAMPLE", "WATCH_PASS"):
                    continue
                f = markers(line)
                check(f["scenario"] == key[0], "scenario mismatch")
                if kind == "WATCH_PASS":
                    check(pending is None and len(samples) == len(due), "incomplete annual series")
                    check(f["start"] == str(origin) and f["date"] == str(target) and
                          f["days"] == f"{days}/{days}", "incomplete or inconsistent WATCH_PASS")
                    end = target
                    continue
                check(len(samples) < len(due), "extra annual record")
                expected = due[len(samples)]
                elapsed = (expected - origin).days
                check(f["date"] == str(expected) and f["day"] == f"{elapsed}/{days}",
                      f"expected {expected}, day {elapsed}/{days} (missing, duplicate or out-of-order sample)")
                if kind == "WATCH_SAMPLE":
                    check(pending is None, "WATCH_SAMPLE without subsequent WATCH_FISCAL")
                    pending = f
                    if not elapsed:
                        initial_rng = f["rng"]
                else:
                    check(pending is not None, "missing WATCH_SAMPLE")
                    check(int(f["seed"]) == key[1], "seed mismatch")
                    samples[expected] = fiscal(f, pending)
                    pending = None
        check(begin is not None and end is not None, "missing WATCH_BEGIN or WATCH_PASS (truncated log)")
        return key, (identity, samples, initial_rng, initial_signature, path)
    except (ValueError, KeyError) as error:
        raise ValueError(f"{path}:{line_no}: {error}") from error


def group(paths):
    result = {}
    for path in paths:
        key, run = parse(path)
        check(key not in result, f"duplicate scenario and seed {key} in one arm")
        result[key] = run
    return result


def metrics(opening, row):
    pop, n, gdp = row["population"], row["landed"], row["gdp"]
    return dict(landed=n, population=pop, gdp_bn=gdp, gdp_per_person=gdp * 1e9 / pop,
                gdp_growth_pct=100 * (gdp / opening["gdp"] - 1),
                population_growth_pct=100 * (pop / opening["population"] - 1),
                per_person_growth_pct=100 * ((gdp / pop) / (opening["gdp"] / opening["population"]) - 1),
                stability_pop_pct=100 * row["stability_weighted"],
                stability_mean_pct=100 * row["stability_unweighted"],
                arrears_n=row["arrears"], arrears_pct=100 * row["arrears"] / n,
                arrears_pop_pct=100 * row["arrears_population"] / pop,
                low_n=row["low_stability"], low_pct=100 * row["low_stability"] / n,
                low_pop_pct=100 * row["low_stability_population"] / pop,
                debt_gdp_pct=100 * row["debt"] / gdp)


def paired(a, b, years):
    check(a.keys() == b.keys(), f"unpaired scenario/seed: A-only {sorted(a.keys()-b.keys())}, B-only {sorted(b.keys()-a.keys())}")
    for key in sorted(a):
        ia, left, rng_a, sig_a, file_a = a[key]
        ib, right, rng_b, sig_b, file_b = b[key]
        check(file_a.resolve() != file_b.resolve(), f"{key}: same file in A and B")
        check(ia == ib, f"{key}: starting date, map, province count, tick or history differ")
        origin = ia[0]
        if years is None:
            check(left.keys() == right.keys(), f"{key}: unequal horizons, select exact common --years")
            dates = sorted(left)
        else:
            dates = [origin.replace(year=origin.year + y) for y in sorted(set(years))]
        for d in dates:
            check(d in left and d in right, f"{key}: no matched measurement for {d}")
            record = dict(scenario=key[0], seed=key[1], start=str(origin), date=str(d), days=(d-origin).days,
                          map=ia[1], same_start_rng=int(rng_a == rng_b),
                          same_start_signature=int(sig_a == sig_b) if sig_a and sig_b else "")
            x, y = metrics(left[origin], left[d]), metrics(right[origin], right[d])
            for name in x:
                record["a_" + name] = x[name]
                record["b_" + name] = y[name]
                record["delta_" + name.replace("_pct", "_pp")] = y[name] - x[name]
            yield {k: f"{v:.6f}" if isinstance(v, float) else v for k, v in record.items()}


def emit(out, rows):
    writer = csv.DictWriter(out, fieldnames=list(rows[0]), lineterminator="\n")
    writer.writeheader()
    writer.writerows(rows)


def main(argv=None):
    cli = argparse.ArgumentParser(description=__doc__)
    for flag in ("--a", "--b", "--check"):
        cli.add_argument(flag, type=Path, action="extend", nargs="+", metavar="LOG")
    cli.add_argument("--years", type=int, nargs="+", help="exact calendar anniversaries, including 0")
    cli.add_argument("--csv", type=Path, help="new file, defaults to stdout")
    args = cli.parse_args(argv)
    try:
        if args.check:
            check(not (args.a or args.b or args.years or args.csv), "--check takes only log paths")
            for key, (identity, rows, _, _, path) in sorted(group(args.check).items()):
                print(f"OK scenario={key[0]} seed={key[1]} {identity[0]}..{max(rows)} rows={len(rows)} {path}")
            return 0
        check(args.a and args.b, "specify both --a and --b, or use --check")
        check(args.years is None or min(args.years) >= 0, "negative horizon")
        rows = list(paired(group(args.a), group(args.b), args.years))
        if args.csv:
            with args.csv.open("x", encoding="utf-8-sig", newline="") as out:
                emit(out, rows)
        else:
            emit(sys.stdout, rows)
        return 0
    except (ValueError, OSError, OverflowError) as error:
        print(f"ERROR: {error}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
