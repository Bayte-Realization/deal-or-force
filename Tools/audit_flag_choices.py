"""Audit the flag actually selected at each start, from --flag-sheet-only TSVs.

Usage from the project root:
  python Tools/audit_flag_choices.py tmp_logs/play_pass/heritage
Expected file layout: <folder>/<year>/flag-sheet-<year>.tsv.
A source link, a PNG and an individually authored design are different claims.
No row is automatically certified historical or cleared for redistribution.
"""
import argparse
import csv
import hashlib
import json
from pathlib import Path
import re
from collections import Counter

YEARS = (1619, 1854, 1986, 2024)
CREDITS = Path("game/gfx/CREDITS.md")
BINDINGS = Path("game/common/flag_designs/58_banner_bindings.json")


def ledger():
    sources, copies = {}, {}
    for line in CREDITS.read_text(encoding="utf-8-sig").splitlines():
        if not line.startswith("| `flag_"):
            continue
        cells = [s.strip() for s in line.strip("|").split("|")]
        name = cells[0].strip("`")
        if len(cells) >= 4:
            link = re.search(r"\]\((https?://.+)\)$", cells[1])
            sources[name] = (cells[2], cells[3], link[1] if link else "")
        elif len(cells) == 2:
            copies[name] = cells[1].strip("`")
    return sources, copies


def audit(folder):
    sources, copies = ledger()
    targets = json.loads(BINDINGS.read_text(encoding="utf-8-sig"))["opening_banners"]
    seen = set()
    for year in YEARS:
        path = folder / str(year) / f"flag-sheet-{year}.tsv"
        with path.open(encoding="utf-8-sig", newline="") as stream:
            entries = list(csv.DictReader(stream, delimiter="\t"))
        if not entries:
            raise ValueError(f"No data for {year}")
        for row in entries:
            identity = (year, row["tag"])
            if identity in seen:
                raise ValueError(f"Duplicate row {identity}")
            seen.add(identity)
            image = Path(row["picture"])
            if not image.is_file():
                raise FileNotFoundError(f"{identity}: {image}")
            artwork = row["sprite"]
            key = f"flag_{row['tag'].lower()}_{year}"
            if year in (1619, 1854):
                expected = targets.get(key, {}).get("art", key)
                if expected != artwork:
                    raise ValueError(f"{identity} expected {expected}, got {artwork}")
            source = copies.get(image.name, image.name)
            licence, author, url = sources.get(source, ("", "", ""))
            if image.suffix == ".rgba":
                record = "design"
                source = ""
            elif source in sources:
                record = "copy_reference" if image.name in copies else "credit_row"
            else:
                record = "needs_file_record"
            yield dict(year=year, tag=row["tag"], country=row["name"], kind=row["kind"],
                       sprite=artwork, image=image.name, record=record, source=source,
                       licence=licence, artist=author, url=url,
                       sha256=hashlib.sha256(image.read_bytes()).hexdigest())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    args = parser.parse_args()
    rows = list(audit(args.folder))
    with (args.folder / "ledger.csv").open("w", encoding="utf-8-sig", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=rows[0].keys())
        writer.writeheader()
        writer.writerows(rows)
    for year in YEARS:
        subset = [r for r in rows if r["year"] == year]
        print(year, len(subset), dict(Counter(r["record"] for r in subset)))
    print("Selected", len(rows), "entries. Individual file records do not establish period accuracy.")
