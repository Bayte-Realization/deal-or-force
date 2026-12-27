# SPDX-License-Identifier: GPL-3.0-only
"""Summarise complete, seven-day fuel observations. Read diagnostics without touching the game."""
import argparse
import csv
from collections import Counter, defaultdict
from pathlib import Path
from statistics import mean
import sys

WEEKLY = ('coverage', 'demand', 'made', 'drawn', 'stocked', 'routed', 'imports', 'served', 'plants')
SOURCES = ('households', 'plants', 'method_extra', 'primary', 'secondary', 'full_uranium', 'full_energy')


def rows(root, name):
    with (root / (name + '.csv')).open(encoding='utf-8-sig', newline='') as src:
        yield from csv.DictReader(src)


def weekly(root, years):
    result = {}
    for entry in rows(root, 'weekly'):
        day = int(entry['day'])
        if day in result or int(entry['market_day']) != day:
            raise ValueError(f'{root}: repeated or stale market at {day}')
        result[day] = {k: float(entry[k]) if entry[k] else None for k in WEEKLY}
    if list(result) != list(range(7, 365 * years + 1, 7)):
        raise ValueError(f'{root}: expected {years} complete years')
    dates = set()
    for entry in rows(root, 'anniversaries'):
        day = int(entry['day'])
        if day == 0:
            continue
        slot = day - day % 7
        if slot != int(entry['market_day']) or day in dates:
            raise ValueError(f'{root}: invalid anniversary at {day}')
        dates.add(day)
        for key in WEEKLY:
            value = result[slot][key]
            if key == 'plants':
                continue  # sites commissioned after the latest clearing can change this
            if value != (float(entry[key]) if entry[key] else None):
                raise ValueError(f'{root}: {key} mismatch on day {day}')
    if dates != set(range(365, 365 * years + 1, 365)):
        raise ValueError(f'{root}: missing anniversary')
    return result


def production(root, weeks):
    if not (root / 'production.csv').exists():
        return {}
    totals = defaultdict(Counter)
    for entry in rows(root, 'production'):
        day = int(entry['day'])
        for key in SOURCES:
            totals[day][key] += float(entry[key])
    if totals.keys() != weeks.keys():
        raise ValueError(f'{root}: incomplete production ledger')
    return totals


def result(weeks, sources, days):
    served = [weeks[d]['coverage'] for d in days if weeks[d]['demand'] > 0]
    means = [mean(weeks[d][k] for d in days) for k in WEEKLY[1:]]
    values = [mean(served) if served else None, *means]
    if sources:
        values.extend(mean(sources[d][k] for d in days) for k in SOURCES)
    else:
        values.extend([None] * len(SOURCES))
    return [len(served), sum(x < .75 for x in served), sum(x < .95 for x in served),
            *('' if x is None else format(x, '.8g') for x in values)]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folder', type=Path, help='output of --fuel-trace')
    parser.add_argument('--seed', type=int, required=True, help='seed used to run SimBench')
    parser.add_argument('--label', default='control')
    parser.add_argument('--years', type=int, default=8)
    args = parser.parse_args()
    if args.years < 3:
        parser.error('need at least three years')
    weeks = weekly(args.folder, args.years)
    sources = production(args.folder, weeks)
    out = csv.writer(sys.stdout, lineterminator='\n')
    out.writerow(['seed', 'series', 'years', 'weeks', 'under_75', 'under_95', *WEEKLY,
                  *('production_' + name for name in SOURCES)])
    intervals = [(str(i), (i - 1) * 365, i * 365) for i in range(1, args.years + 1)]
    intervals.append((f'3-{args.years}', 730, args.years * 365))
    for label, start, stop in intervals:
        days = [d for d in weeks if start < d <= stop]
        out.writerow([args.seed, args.label, label, *result(weeks, sources, days)])


if __name__ == '__main__':
    main()
