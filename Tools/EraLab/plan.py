"""Build the 0.11 plan viewer from the authoritative Markdown and optional SimBench rows."""
import csv
import html
import json
from pathlib import Path
import re
import sys

ROOT = Path(__file__).resolve().parents[2]
DOCS = ROOT / "docs"
PLAN = DOCS / "RELEASE_PLAN_0_11_RU.md"
CSV = DOCS / "PILOT_1986_42.csv"
AUDIT = DOCS / "PILOT_1986_MULTI_SEED_2026_12_15.csv"
CONTROL = DOCS / "PILOT_1986_CORRECTED_FULL_42.csv"


def trace(path):
    rows = []
    for line in Path(path).read_text(encoding="utf-8-sig", errors="replace").splitlines():
        if line.startswith("ERA_TRACE year="):
            rows.append(dict(field.split("=", 1) for field in line.split()[1:]))
    if not rows:
        raise ValueError(f"No recorded years in {path}")
    return rows


def inline(text):
    text = html.escape(text)
    text = re.sub(r"\*\*([^*]+)\*\*", r"<strong>\1</strong>", text)
    return re.sub(r"\[([^\]]+)\]\(((?:https://|[.A-Za-z0-9_])[^)]+)\)", r'<a href="\2">\1</a>', text)


def render(md):
    parts = []
    codes = set()
    sec = ""
    tbl = False
    for line in md.splitlines() + [""]:
        if tbl and not line.startswith("|"):
            parts.append("</tbody></table></div>")
            tbl = False
        if not line or line.startswith("# "): continue
        if line.startswith("## "):
            if sec: parts.append("</section>")
            sec, title = line[3:].split(". ", 1)
            parts.append(f'<section id="s{sec}"><h2><em>{sec}</em>{inline(title)}</h2>')
        elif line.startswith("### "):
            parts.append(f'<h3>{inline(line[4:])}</h3>')
        elif line.startswith("|"):
            cells = [c.strip() for c in line.strip("|").split("|")]
            if cells[0].startswith("---"): continue
            if not tbl:
                tbl = True
                headers = cells
                kind = "tasks" if cells[0] == "Код" else "schedule" if cells[0] == "Дата" else "info"
                parts.append(f'<div class="table"><table class="{kind}"><thead><tr>')
                parts.extend("<th>"+inline(cell)+"</th>" for cell in cells)
                parts.append("</tr></thead><tbody>")
            else:
                assert len(cells) == len(headers), line
                if kind == "tasks":
                    code, status = cells[:2]
                    assert re.fullmatch(r"[А-Я]\d\d", code) and code not in codes, line
                    codes.add(code)
                    parts.append(f'<tr id="{code}" data-status="{html.escape(status)}">')
                else:
                    parts.append("<tr>")
                for i, cell in enumerate(cells):
                    value = inline(cell)
                    if kind == "tasks" and i == 0: value = f'<a href="#{code}">{code}</a>'
                    if kind == "tasks" and i == 1: value = f'<span class="tag">{value}</span>'
                    parts.append(f'<td data-name="{html.escape(headers[i])}">{value}</td>')
                parts.append("</tr>")
        elif re.match(r"^\d+\. ", line):
            num, body = line.split(". ", 1)
            parts.append(f'<p class="milestone"><b>{num}</b>{inline(body)}</p>')
        elif line.startswith("- "):
            parts.append(f'<p class="item">{inline(line[2:])}</p>')
        else:
            parts.append(f"<p>{inline(line)}</p>")
    parts.append("</section>")
    return "\n".join(parts), len(codes)


def audit_rows():
    with CONTROL.open(encoding="utf-8-sig") as stream:
        reference, = (r for r in csv.DictReader(stream) if r["series"] == "reference")
    with AUDIT.open(encoding="utf-8-sig") as stream:
        rows = list(csv.DictReader(stream))
    for seed in ("42", "1", "7", "13"):
        run = [r for r in rows if r["seed"] == seed]
        if [int(r["year"]) for r in run] != list(range(1986, 2025)):
            raise ValueError(f"Incomplete 1986–2024 series for seed {seed}")
        for earlier, later in zip(run, run[1:]):
            if int(earlier["countries"]) + int(later["born_total"]) - int(later["lost_total"]) != int(later["countries"]):
                raise ValueError(f"Unbalanced country ledger for seed {seed}, {later['year']}")
    return [*rows, reference]


def main():
    archived = len(sys.argv) == 1
    if len(sys.argv) == 3:
        rows, control = trace(sys.argv[1]), trace(sys.argv[2])[0]
        if rows[0]["year"] != "1986" or control["year"] != "2024": raise ValueError("Check scenario inputs")
        with CSV.open("w", encoding="utf-8", newline="") as stream:
            out = csv.DictWriter(stream, fieldnames=["series", *rows[0].keys()], lineterminator="\n")
            out.writeheader()
            out.writerows(dict(series="1986", **r) for r in rows)
            out.writerow(dict(series="reference", **control))
    elif not archived:
        raise SystemExit("usage: plan.py [trace-1986 trace-2024]")
    if archived:
        data = audit_rows()
    else:
        with CSV.open(encoding="utf-8") as stream:
            data = list(csv.DictReader(stream))
    content, count = render(PLAN.read_text(encoding="utf-8-sig"))
    tpl = Path(__file__).with_name("plan-template.html").read_text(encoding="utf-8")
    page = tpl.replace("%%SECTIONS%%", content).replace("%%COUNT%%", str(count))
    page = page.replace("%%SOURCE%%", AUDIT.name if archived else CSV.name)
    page = page.replace("/*DATA*/", json.dumps(data, ensure_ascii=False).replace("<", "\\u003c"))
    PLAN.with_suffix(".html").write_bytes(page.encode())
    print(f"{count} tasks, {len(data)} observations")


if __name__ == "__main__":
    main()
