"""Summarise matched trials. A blank or unconfirmed outcome earns no credit."""
import csv
from collections import defaultdict
import math
from pathlib import Path
from statistics import median
import sys

from build import DATA, collect, require

MODES = ("manual", "persistent")


def compare(path):
    ids = {t["id"] for t in collect()}
    groups = defaultdict(dict)
    expected = (DATA.parent / "ROADMAP_RUNS.csv").read_text("utf-8-sig").splitlines()[0].split(",")
    with path.open(encoding="utf-8-sig", newline="") as f:
        reader = csv.DictReader(f)
        require(reader.fieldnames == expected, "Use the ROADMAP_RUNS.csv columns")
        for n, row in enumerate(reader, 2):
            require(None not in row and None not in row.values(), f"Malformed row {n}")
            if not row["pair"]:
                continue
            require(row["mode"] in MODES and row["card_id"] in ids, f"Unknown mode or card in row {n}")
            pair = groups[row["pair"]]
            require(row["mode"] not in pair, f"Duplicate trial in pair {row['pair']}")
            pair[row["mode"]] = row
    delays, attention = [], []
    for name, pair in groups.items():
        if len(pair) != 2 or not all(r["recheck"] in ("ok", "reopened") for r in pair.values()):
            print(name, "— требуется парный результат и перепроверка")
            continue
        rows = [pair[m] for m in MODES]
        require(all(r["evidence"] and r["condition"] and r["base_commit"] for r in rows), f"Missing evidence for {name}")
        if any(r["result"] != "принято" or r["recheck"] != "ok" for r in rows):
            print(name, "— сравнить причины отдельно", [(r["mode"], r["result"], r["recheck"]) for r in rows])
            continue
        for key, series in (("elapsed_min", delays), ("owner_min", attention)):
            if not all(r[key] for r in rows):
                continue
            a, b = [float(r[key]) for r in rows]
            require(all(math.isfinite(v) and v >= 0 for v in (a, b)), f"Bad minutes for {name}")
            if a > 0:
                series.append(100 * (a - b) / a)
            else:
                print(name, key, "— нулевая база, разница в минутах", a - b)
    for label, series in (("Весь проход", delays), ("Время владельца", attention)):
        if len(series) < 3:
            print(label, "— сопоставимых пар", len(series), "из необходимых для первого разбора 3")
        else:
            print(label, "— пар", len(series), "· медиана экономии", f"{median(series):+.1f}%")
    print("Проверьте переделки, ошибки и расход лимита отдельно. Быстрый проход не означает готовность выпуска.")


if __name__ == "__main__":
    compare(Path(sys.argv[1]) if len(sys.argv) > 1 else DATA.parent / "ROADMAP_RUNS.csv")
