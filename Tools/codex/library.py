"""On-demand catalog of local guides. Do not load executable hooks from other hosts."""
import argparse
import json
from pathlib import Path
import sys

HOME = Path.home()
ROOT = Path(__file__).resolve().parents[2]
CLAUDE = HOME / ".claude"
OPEN = HOME / ".config/opencode"
AG = HOME / ".gemini/antigravity"


def data(p):
    return json.loads(p.read_text(encoding="utf-8-sig")) if p.is_file() else {}


def sources(missing):
    yield "project", ROOT / ".agents/skills"
    yield "opencode", OPEN / "skills"
    yield "antigravity", AG / "skills"
    yield "antigravity-builtin", AG / "builtin"
    yield "claude-synced", CLAUDE / "skills/synced"
    yield "claude", CLAUDE / "skills"
    enabled = data(CLAUDE / "settings.json").get("enabledPlugins", {})
    installed = data(CLAUDE / "plugins/installed_plugins.json").get("plugins", {})
    for plugin, items in installed.items():
        if enabled.get(plugin):
            for item in items:
                root = Path(item["installPath"])
                for folder in ("skills", "commands", "agents"):
                    yield plugin.split("@")[0], root / folder
    for directory in data(OPEN / "opencode.json").get("skills", []):
        if not isinstance(directory, str):
            continue
        p = Path(directory).expanduser()
        if not p.is_absolute():
            continue
        if p.name == "skills" and "cache" in p.parts:
            package = p.parent.parent
            if not p.is_dir():
                candidates = [v for v in package.glob("*/skills") if v.is_dir()]
                if not candidates:
                    missing.add(package.name)
                    continue
                p = max(candidates, key=lambda x: x.stat().st_mtime)
            yield package.name, p
        elif p.is_dir():
            yield p.parent.name, p


def catalog():
    result = {}
    paths = set()
    missing = set()
    for owner, root in sources(missing):
        if not root.is_dir():
            continue
        if root.name in ("commands", "agents"):
            files = root.glob("*.md")
        elif owner in ("claude-synced", "antigravity-builtin"):
            files = root.rglob("SKILL.md")
        else:
            files = root.glob("*/SKILL.md")
        for path in sorted(files):
            if not path.is_file() or path in paths or ".trash" in path.parts:
                continue
            paths.add(path)
            key = path.parent.name if path.name == "SKILL.md" else f"{root.name}/{path.stem}"
            label = f"{owner}/{key}"
            if label in result:
                label = f"{label}@{root.parent.name}"
            result[label] = path
    return result, sorted(missing)


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf8")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("filter", nargs="?", default="")
    parser.add_argument("--open", action="store_true", help="print one exact guide ID as text")
    parser.add_argument("--start", type=int, default=0, help="first character of excerpt")
    args = parser.parse_args()
    entries, absent = catalog()
    if args.open:
        if args.filter not in entries or args.start < 0:
            parser.error("Use an exact guide ID and a non-negative offset")
        file = entries[args.filter]
        body = file.read_text(encoding="utf-8-sig", errors="replace")
        print(file, len(body), "characters")
        print(body[args.start:args.start + 3800])
    else:
        matches = sorted(k for k in entries if args.filter.casefold() in k.casefold())
        print(len(matches), "matches in", len(entries), "local references")
        if absent:
            print("Missing source packages:", ", ".join(absent))
        for key in matches[max(0, args.start):max(0, args.start) + 24]:
            print(key)
