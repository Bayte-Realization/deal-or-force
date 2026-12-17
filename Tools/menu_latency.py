"""Summarize Deal or Force MENU_OPEN logs, optionally joined with Android frame timestamps.

Use one file per fresh process. --upgrade ID FILE keeps the first run after
installation separate. The optional JSONL has one object per tap, for example
{"name":"a_trade1","missed":false,"ts":[0,16000000,33000000,49000000]}.
The first two timestamps precede the tap. All timestamps are in nanoseconds.
"""

import argparse
import csv
import json
import math
from pathlib import Path
import re
from statistics import median
import sys


MENUS = {"Trade": "trade", "Diplomacy": "dip", "Doctrines": "doctrine"}


def frame_gaps(path, requested):
    gaps = {}
    with path.open(encoding="utf-8-sig") as source:
        for line in source:
            row = json.loads(line)
            name = row["name"]
            if name not in requested:
                continue
            if name in gaps or row.get("missed") is not False:
                raise ValueError(f"{name}: duplicate tap or incomplete frame history")
            ts = row["ts"]
            if (len(ts) < 3 or any(type(t) is not int or t < 0 for t in ts)
                    or any(b <= a for a, b in zip(ts, ts[1:]))):
                raise ValueError(f"{name}: expected two samples before the tap and subsequent frames")
            # Exclude the last interval that was entirely before the action.
            gaps[name] = max(b - a for a, b in zip(ts[1:], ts[2:])) / 1e6
    missing = requested - gaps.keys()
    if missing:
        raise ValueError(f"missing taps: {sorted(missing)}")
    return gaps


def measurements(path):
    rows = {}
    with path.open(encoding="utf-8-sig") as source:
        for line in source:
            if "MENU_OPEN " not in line:
                continue
            fields = dict(re.findall(r"(\w+)=(\S+)", line.split("MENU_OPEN ", 1)[1]))
            menu = fields["screen"]
            if menu not in MENUS:
                continue
            visit = int(fields["pass"]) + 1
            key = menu, visit
            sync, draw = float(fields["sync_ms"]), float(fields["frame_ms"])
            allocated = int(fields["bytes"])
            if key in rows or visit not in (1, 2):
                raise ValueError(f"{path}: expected one process per log, repeated or unknown {key}")
            if not (0 <= sync <= draw and math.isfinite(draw) and allocated >= 0):
                raise ValueError(f"{path}: invalid timing or allocation for {key}")
            rows[key] = sync, draw, allocated
    missing = {(k, v) for k in MENUS for v in (1, 2)} - rows.keys()
    if missing:
        raise ValueError(f"{path}: incomplete tour, missing {sorted(missing)}")
    return rows


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for kind in ("run", "upgrade"):
        parser.add_argument("--" + kind, action="append", nargs=2, default=[], metavar=("ID", "LOG"))
    parser.add_argument("--frames", type=Path, help="Android per-tap JSONL. Omit for engine timings only.")
    args = parser.parse_args()
    groups = [("upgrade", args.upgrade), ("installed", args.run)]
    ids = [name for _, group in groups for name, _ in group]
    if not ids or len(ids) != len(set(ids)):
        parser.error("supply at least one uniquely named --run or --upgrade")
    try:
        runs = {name: measurements(Path(path)) for _, group in groups for name, path in group}
        taps = {f"{name}_{alias}{v}" for name in ids for alias in MENUS.values() for v in (1, 2)}
        gaps = frame_gaps(args.frames, taps) if args.frames else {}
    except (OSError, KeyError, TypeError, ValueError) as error:
        parser.error(str(error))

    writer = csv.writer(sys.stdout, lineterminator="\n")
    writer.writerow(("group", "screen", "visit", "n", "median_sync_ms", "median_post_draw_ms",
                     "median_bytes", "median_gap_ms", "worst_gap_ms", "gaps_over_100_ms"))
    for kind, group in groups:
        if not group:
            continue
        for menu, alias in MENUS.items():
            for visit in (1, 2):
                values = [runs[name][menu, visit] for name, _ in group]
                times = [round(median(series), 4) for series in zip(*values)]
                stats = ["", "", ""]
                if gaps:
                    series = [gaps[f"{name}_{alias}{visit}"] for name, _ in group]
                    stats = [round(median(series), 4), round(max(series), 4),
                             sum(t > 100 for t in series)]
                writer.writerow([kind, menu, visit, len(values), *times, *stats])


if __name__ == "__main__":
    main()
