"""Check the proposal graph and export a portable Deal or Force roadmap. Standard library only."""
import argparse
import csv
import json
import re
from datetime import date
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
DATA = ROOT / "docs/roadmap"
FIELDS = {"id", "title", "why", "work", "check", "source", "horizon", "needs"}


def require(ok, msg):
    if not ok:
        raise ValueError(msg)


def read(name):
    return json.loads((DATA / f"{name}.json").read_text("utf-8-sig"))


def check_graph(tasks, pilot):
    by_id = {t["id"]: t for t in tasks}
    require(len(by_id) == len(tasks), "Duplicate id")
    require(len(pilot) == len(set(pilot)), "Duplicate pilot id")
    visiting, visited = set(), set()

    def visit(key):
        require(key in by_id, f"Missing dependency {key}")
        require(key not in visiting, f"Cycle at {key}")
        if key in visited:
            return
        visiting.add(key)
        for dep in by_id[key]["needs"]:
            visit(dep)
        visiting.remove(key)
        visited.add(key)

    for key in by_id:
        visit(key)
    done = set()
    for key in pilot:
        require(key in by_id, f"Missing pilot item {key}")
        require(set(by_id[key]["needs"]) <= done, f"Pilot order breaks dependencies at {key}")
        done.add(key)


def attach_evidence(tasks):
    """Keep proposals immutable. Missing evidence says nothing about a feature's availability."""
    by_id = {t["id"]: t for t in tasks}
    with (DATA / "evidence.csv").open("r", encoding="utf-8-sig", newline="") as stream:
        rows = csv.DictReader(stream)
        require(rows.fieldnames == ["id", "date", "stage", "result", "next", "proof"], "Evidence columns changed")
        for row in rows:
            key = row.pop("id")
            require(key in by_id and "evidence" not in by_id[key], f"Unknown or repeated evidence for {key}")
            require(None not in row and all(v and v.strip() for v in row.values()), f"Incomplete evidence for {key}")
            require(row["stage"] in ("partial", "checked", "issue"), f"Invalid stage for {key}")
            require(date.fromisoformat(row["date"]).isoformat() == row["date"], f"Invalid date for {key}")
            proof = (ROOT / row["proof"]).resolve()
            require(proof.is_relative_to(ROOT) and proof.is_file(), f"Missing evidence for {key}")
            by_id[key]["evidence"] = row


def collect():
    config = read("index")
    pilot, tracks = config["pilot"], config["tracks"]
    require(set(p.stem for p in DATA.glob("*.json")) == set(tracks) | {"index"}, "Check index.json")
    tasks = []
    for file, track in tracks.items():
        rows = read(file)
        require(rows, f"Empty track {track}")
        for row in rows:
            require(set(row) == FIELDS, f"Bad record in {file}")
            key = row["id"]
            require(re.fullmatch(r"[A-Z][0-9]{2,3}", key), f"Invalid id {key}")
            for f in FIELDS - {"needs"}:
                require(isinstance(row[f], str) and row[f].strip(), f"{key} empty {f}")
            deps = row["needs"]
            require(isinstance(deps, list) and len(set(deps)) == len(deps), f"{key} dependencies")
            require(row["horizon"] in ("next", "later", "idea"), f"{key} planning horizon")
            source = (ROOT / row["source"]).resolve()
            require(source.is_relative_to(ROOT) and source.exists(), f"{key} missing source {source.name}")
            tasks.append(dict(row, track=track, pilot=pilot.index(key) + 1 if key in pilot else 0))
    check_graph(tasks, pilot)
    attach_evidence(tasks)
    return tasks


def render(tasks):
    template = (HERE / "atlas.template.html").read_text("utf-8-sig")
    token = "__TASKS_JSON__"
    require(template.count(token) == 1, "Template marker should occur exactly once")
    payload = json.dumps(tasks, ensure_ascii=False, separators=(",", ":")).replace("<", "\\u003c")
    return template.replace(token, payload)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--html", type=Path, help="Write an offline copy to this path")
    parser.add_argument("--check", action="store_true", help="Check data and template without writing")
    parser.add_argument("--card", help="Print one item with its dependencies")
    args = parser.parse_args()
    tasks = collect()
    html = render(tasks)
    print(f"{len(tasks)} proposals, {len(set(t['track'] for t in tasks))} tracks, "
          f"{sum(bool(t['pilot']) for t in tasks)} pilot items")
    if args.card:
        item = next((t for t in tasks if t["id"] == args.card.upper()), None)
        require(item is not None, f"Unknown id {args.card}")
        print(json.dumps(item, indent=2, ensure_ascii=False))
    if args.html and not args.check:
        require(args.html.suffix.lower() == ".html" and args.html.resolve() != HERE / "atlas.template.html",
                "Choose another .html file")
        args.html.write_text(html, encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main()
