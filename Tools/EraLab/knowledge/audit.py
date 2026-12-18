"""Audit the archived E08 knowledge circles against the base map, without loading a campaign.

The two original profiles are fixtures only. No country owns or loses land here.
This does not simulate borders, split states, military visibility or the passage of time.
"""
import argparse
import json
import re
from collections import Counter
from pathlib import Path


def require(condition, message):
    if not condition:
        raise ValueError(message)


def read(path):
    def unique(items):
        obj = {}
        for key, value in items:
            require(key not in obj, f"{path}: duplicate key {key}")
            obj[key] = value
        return obj
    return json.loads(path.read_text(encoding="utf-8-sig"), object_pairs_hook=unique)


def state_keys(table):
    # ScenarioCatalog.SeedScenarioRegions uses the ISO slug, appending the
    # map index on a collision. All rows in the base atlas have full ISO keys.
    seen = set()
    for index, _, _, iso, *_ in table["states"]:
        require(len(iso.strip()) >= 4, f"Region {index} needs a scenario-specific fallback ID")
        key = re.sub(r"[\W_]+", "_", iso.lower()).strip("_")
        if key in seen:
            key += "_" + str(index)
        require(key and key not in seen, f"Invalid region ID {key}")
        seen.add(key)
        yield key


def level_ok(level):
    return type(level) is int and 0 <= level <= 3


def audit(folder, year, keys):
    data = read(folder / year / "00_circles.json")
    default, days = data["default_level"], data["spread_days"]
    require(level_ok(default), f"{year}: expected default_level in 0..3")
    require(type(days) is int and days >= 7, f"{year}: expected spread_days >= 7")
    areas = data["regions"]
    prefixes = {}
    for area, values in areas.items():
        require(area and type(values) is list and values, f"{year}: invalid prefix list {area}")
        for prefix in values:
            require(type(prefix) is str and prefix.strip(), f"{year}: empty prefix")
            prefix = prefix.strip().lower()
            require(prefix not in prefixes, f"{year}: ambiguous prefix {prefix}")
            prefixes[prefix] = area

    for source in ("circles", "tag_overrides"):
        for home, entries in data[source].items():
            if source == "circles":
                require(home in areas, f"{year}: unknown home {home}")
            for destination, level in entries.items():
                require(destination in areas and level_ok(level), f"{year}: {home}->{destination}={level}")

    ordered = sorted(prefixes, key=lambda p: (-len(p), p))
    winners = {k: next((p for p in ordered if k.startswith(p)), None) for k in keys}
    missing = [k for k in keys if winners[k] is None]
    unknown = sorted(set(prefixes) - set(winners.values()))
    assignments = Counter(prefixes[p] for p in winners.values() if p)
    # These are data checks for the European circle. A real country can
    # additionally know a region through ownership, contact or an expedition.
    def opening(tag, region):
        area = prefixes.get(winners[region])
        circle = data["circles"]["europe"].get(area, default)
        return data["tag_overrides"].get(tag, {}).get(area, circle)

    probes = (("ENG", "au_wa", 0), ("NLD", "au_wa", 1), ("NLD", "au_nt", 1),
              ("NLD", "au_nsw", 0), ("ENG", "cd_eq", 0), ("ENG", "us_ny", 2),
              ("ENG", "us_il", 0)) if year == "1619" else (
              ("GBR", "cd_eq", 0), ("GBR", "gl_ku", 1), ("GBR", "au_nsw", 2))
    for tag, region, expected in probes:
        require(winners[region] and opening(tag, region) == expected, f"{year}: {tag} {region} != {expected}")

    return dict(year=year, source_rows=len(keys), matched=len(keys) - len(missing),
                default_only=len(missing), unused_prefixes=unknown, default_level=default,
                spread_days=days, circle_checks=len(probes), matched_by_area=dict(sorted(assignments.items())),
                areas_without_own_circle=sorted(set(areas) - set(data["circles"])),
                default_ids=missing)


if __name__ == "__main__":
    folder = Path(__file__).resolve().parent
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--table", type=Path, default=folder.parents[2] / "game/map_data/source_tables.json")
    parser.add_argument("--json", action="store_true", help="print the complete report")
    args = parser.parse_args()
    states = list(state_keys(read(args.table)))
    reports = [audit(folder, year, states) for year in ("1619", "1854")]
    if args.json:
        print(json.dumps(reports, indent=2, ensure_ascii=False))
    else:
        for report in reports:
            print("{year} matched={matched}/{source_rows} default_only={default_only} "
                  "unused={unused_prefixes} circles_missing={areas_without_own_circle} "
                  "checks={circle_checks}".format(**report))
