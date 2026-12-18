"""Review detached inland holdings, conflicting town owners and fixed historical landmarks."""
import argparse
import csv
from collections import Counter, defaultdict
from pathlib import Path

from geography_audit import FORMATS, FREE, Raster, crosswalk, data, ownership, places, table


def detached(grid, active):
    """Keep actual exclaves as review leads. Never infer a new owner from neighbours."""
    groups = defaultdict(list)
    remaining = {p for p in grid.land if p in active and active[p][0] != FREE}
    while remaining:
        seed = remaining.pop()
        owner = active[seed][0]
        group, pending = {seed}, [seed]
        while pending:
            for other in grid.graph[pending.pop()]:
                if other in remaining and active[other][0] == owner:
                    remaining.remove(other)
                    pending.append(other)
                    group.add(other)
        groups[owner].append((sum(grid.count[p] for p in group), min(group), group))
    for tag in sorted(groups):
        # Compare with the largest contiguous possession, even for countries with offshore capitals.
        for area, first, group in sorted(groups[tag], key=lambda v: (-v[0], v[1]))[1:]:
            if not group.isdisjoint(grid.coast):
                continue
            rim = {q for p in group for q in grid.graph[p] if q in active and q not in group}
            if not rim:
                continue
            neighbours = Counter(active[q][0] for q in rim)
            center = max(group, key=lambda p: (grid.count[p], -p))
            yield dict(tag=tag, count=len(group), pixels=area, lon=grid.point[center][0],
                       lat=grid.point[center][1], surrounded_by=" ".join(sorted(neighbours)),
                       ids=" ".join(map(str, sorted(group))), source=active[first][2])


def settlement_gaps(grid, active, areas):
    """Check land samples only. Bounding boxes never assign political ownership."""
    for p in sorted(grid.land):
        tag, controller, source = active.get(p, ("", "", ""))
        if tag and tag != FREE and controller and controller != FREE:
            continue
        x, y = grid.point[p]
        for area, west, east, south, north in areas:
            if west <= x <= east and south <= y <= north:
                yield dict(area=area, province=p, lon=x, lat=y, owner=tag,
                           controller=controller, source=source)
                break


def audit(game, out, points, areas_path=None):
    game = game.resolve()
    if (game / "game").is_dir():
        game /= "game"
    out = out.resolve()
    if game == out or game in out.parents:
        raise ValueError("Choose a report folder outside game/")
    out.mkdir(parents=True, exist_ok=True)
    with points.open(encoding="utf-8-sig", newline="") as stream:
        tests = list(csv.DictReader(stream))
    if not tests or any(r["year"] not in ("1619", "1854") or not r["owner"] for r in tests):
        raise ValueError("Expected historical locations with a year and owner")
    towns = defaultdict(dict)
    checks, findings, gaps = [], [], []
    areas = []
    if areas_path:
        with areas_path.open(encoding="utf-8-sig", newline="") as stream:
            for row in csv.DictReader(stream):
                bounds = tuple(float(row[k]) for k in ("west", "east", "south", "north"))
                w, e, s, n = bounds
                if not row["area"] or not (-180 <= w < e <= 180 and -90 <= s < n <= 90):
                    raise ValueError(f"Invalid settled area: {row}")
                areas.append((row["area"], *bounds))
        if not areas:
            raise ValueError("No settled areas to verify")
    for fmt in FORMATS:
        grid = Raster(game, fmt)
        if fmt == FORMATS[0]:
            stamp = grid.stamp
        walk = crosswalk(game, stamp, grid)
        for year in ("1619", "1854"):
            manifest = data(game / f"scenarios/{year}/scenario.json")
            active, _ = ownership(game, manifest, grid, walk)
            if areas:
                gaps.extend(dict(year=year, map=fmt, **row) for row in settlement_gaps(grid, active, areas))
            findings.extend(dict(year=year, map=fmt, **row) for row in detached(grid, active))
            for name, city in places(game, manifest).items():
                p = grid.at(city["longitude"], city["latitude"])
                if p in active and p in grid.land:
                    towns[year, name][fmt] = (active[p][0], p)
            for test in tests:
                if test["year"] != year:
                    continue
                p = grid.at(float(test["lon"]), float(test["lat"]))
                tag, controller, source = active.get(p, ("", "", ""))
                ok = tag == test["owner"] and controller == (test.get("controller") or test["owner"])
                checks.append(dict(**test, map=fmt, province=p, actual=tag, control=controller,
                                   status="OK" if ok else "FAIL", source=source))
        del grid
    drift = []
    for (year, name), values in sorted(towns.items()):
        # No snap to a neighbouring port. A missing land sample is not a political disagreement.
        if len(values) == len(FORMATS) and len({v[0] for v in values.values()}) > 1:
            drift.append(dict(year=year, city=name, **{k: f"{v[0]} {v[1]}" for k, v in values.items()}))
    table(out / "detached.csv", findings, "year map tag count pixels lon lat surrounded_by ids source".split())
    table(out / "towns.csv", drift, ["year", "city", *FORMATS])
    table(out / "landmarks.csv", checks, checks[0].keys())
    failed = sum(r["status"] == "FAIL" for r in checks)
    print(f"Review only: {len(findings)} detached inland groups, {len(drift)} town/year disagreements.")
    print(f"Landmarks: {len(checks)} checked, {failed} failed.")
    if areas:
        table(out / "settlement_gaps.csv", gaps,
              "year map area province lon lat owner controller source".split())
        print(f"Settled areas: {len(areas)} zones on both dates and all maps, {len(gaps)} gaps.")
    return int(bool(failed or gaps))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--points", type=Path, default=Path(__file__).with_name("landmarks.csv"))
    parser.add_argument("--areas", type=Path, default=Path(__file__).with_name("settled_areas.csv"),
                        help="Check all land samples in these reviewed areas for missing owners or controllers")
    args = parser.parse_args()
    raise SystemExit(audit(args.root, args.out, args.points, args.areas))
