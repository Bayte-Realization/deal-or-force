"""Build an offline, bilingual reader from the shipped era decks (Python 3.10+)."""

import argparse
import base64
import json
from pathlib import Path
import re
from xml.etree import ElementTree

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
GAME = ROOT / "game"
LANGUAGES = {"ru": "russian", "en": "english"}
DECKS = (
    ("62_era_choices", "zz_867_era_choices"),
    ("63_early_life", "zz_868_early_life"),
    ("64_industry_and_war", "zz_869_industry_and_war"),
    ("65_connected_world", "zz_870_connected_world"),
    ("66_era_branches", "zz_873_era_branches"),
    ("67_historical_choices", "488_historical_choices"),
)


def merge(items, additions):
    for key, value in additions:
        if key in items:
            raise ValueError(f"Duplicate key {key!r}")
        items[key] = value
    return items


def read(path, *, line_comments=False):
    source = path.read_text(encoding="utf-8-sig")
    if line_comments:
        source = re.sub(r"(?m)^[ \t]*//[^\n]*", "", source)
    return json.loads(source, object_pairs_hook=lambda pairs: merge({}, pairs))


def requirement_names(cards):
    """Keep only the government and technology names needed by the shipped stories."""
    forms = {form for c in cards.values() for form in c.get("trigger", {}).get("governments", [])}
    techs = {tech for c in cards.values() for tech in c.get("available", {}).get("requires_technologies", [])}
    governments = read(GAME / "common/governments/00_governments.json", line_comments=True)
    technologies = {}
    era = GAME / "scenarios/_eras/modern_history/content/common/technologies"
    for path in sorted(era.glob("*.json")):
        technologies.update(read(path, line_comments=True))
    result = {}
    for lang, folder in LANGUAGES.items():
        root = GAME / "localization" / folder
        terms = read(root / f"00_{folder}.json", line_comments=True)
        terms.update(read(root / "zz_572_historical_technologies.json"))
        result[lang] = {
            "forms": {key: terms[governments[key]["name"]] for key in sorted(forms)},
            "techs": {key: terms[technologies[key]["name"]] for key in sorted(techs)}
        }
    return result


def catalog():
    cards, sources, pictures, parents, labels = {}, {}, {}, {}, {}
    strings = {lang: {} for lang in LANGUAGES}
    for deck, translations in DECKS:
        path = GAME / "events" / f"{deck}.json"
        entries = read(path)
        merge(cards, entries.items())
        sources.update(dict.fromkeys(entries, path.name))
        for lang, folder in LANGUAGES.items():
            file = GAME / "localization" / folder / f"{translations}.json"
            merge(strings[lang], read(file).items())

    modifiers = read(GAME / "common" / "modifiers" / "61_era_choices.json")
    for lang, folder in LANGUAGES.items():
        file = GAME / "localization" / folder / "zz_872_era_trade.json"
        merge(strings[lang], read(file).items())

    eras = list(dict.fromkeys(card["era"] for card in cards.values()))
    for lang, folder in LANGUAGES.items():
        terms = {}
        for name in ("zz_570_early_bookmarks", "zz_530_historical_era"):
            terms.update(read(GAME / "localization" / folder / f"{name}.json"))
        labels[lang] = {era: terms[f"era.{era}"] for era in eras}

    needed = set()
    count = 0
    for key, card in cards.items():
        pic = card["picture"]
        if pic not in pictures:
            if not re.fullmatch(r"[\w-]+", pic):
                raise ValueError(f"Invalid picture id {pic!r}")
            data = (GAME / "gfx" / "events" / f"event_{pic}.jpg").read_bytes()
            pictures[pic] = "data:image/jpeg;base64," + base64.b64encode(data).decode("ascii")
        needed.update((card["title"], card["description"]))
        for i, answer in enumerate(card["options"]):
            count += 1
            needed.update((answer["title"], answer["consequence"]))
            for mod, days in answer["effects"].get("add_modifier", {}).items():
                if mod not in modifiers or not isinstance(days, int) or days <= 0:
                    raise ValueError(f"Invalid temporary modifier {key} -> {mod}")
                needed.update((modifiers[mod]["name"], modifiers[mod]["description"]))
            if dest := answer.get("next"):
                # The shipped reader displays one parent for each direct continuation.
                if (dest not in cards or dest in parents or cards[dest]["era"] != card["era"]
                        or cards[dest].get("weight") != 0 or answer.get("next_days", 0) <= 0):
                    raise ValueError(f"Unsupported chapter link {key} -> {dest}")
                parents[dest] = [key, i]

    # Each chapter in the shipped decks has one parent. An orphaned cycle
    # would pass that test but never appear in the reader's index.
    reachable = {key for key, card in cards.items() if card.get("weight", 1) > 0}
    pending = list(reachable)
    while pending:
        for option in cards[pending.pop()]["options"]:
            child = option.get("next")
            if child and child not in reachable:
                reachable.add(child)
                pending.append(child)
    if missing := cards.keys() - reachable:
        raise ValueError(f"Unreachable chapters: {sorted(missing)}")
    for lang, translations in strings.items():
        for term in sorted(needed):
            if not translations.get(term, "").strip():
                raise ValueError(f"Missing {lang} translation for {term!r}")

    version = ElementTree.parse(ROOT / "GameVersion.props").findtext(".//Version")
    return dict(cards=cards, strings=strings, pics=pictures, eras=eras, labels=labels, requirements=requirement_names(cards),
                sources=sources, parents=parents, options=count, version=version, modifiers=modifiers)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, nargs="?", default=ROOT / "tmp_logs" / "era-events.html")
    parser.add_argument("--private-choices", action="store_true",
                        help="Start with the private chronicle filter selected. Reset still opens the full index.")
    args = parser.parse_args()
    dest = args.output
    if dest.suffix.lower() != ".html" or dest.resolve() == HERE / "reader.template.html":
        parser.error("Choose an HTML output file separate from the template.")
    payload = catalog()
    payload["privateChoices"] = args.private_choices
    data = json.dumps(payload, ensure_ascii=False, separators=(",", ":")).replace("<", r"\u003c")
    # The defines file permits line comments, unlike the event packs.
    defines = (GAME / "common" / "defines" / "04_country.json").read_text(encoding="utf-8-sig")
    match = re.search(r'^\s*"EraEventSpacingDays"\s*:\s*(\d+)', defines, re.MULTILINE)
    if not match:
        raise ValueError("Cannot find EraEventSpacingDays")
    template = (HERE / "reader.template.html").read_text(encoding="utf-8")
    page = template.replace("__INTERVAL__", match[1]).replace("__PAYLOAD__", data)
    dest.parent.mkdir(parents=True, exist_ok=True)
    dest.write_text(page, encoding="utf-8", newline="\n")
    print(f"{len(payload['cards'])} events, {payload['options']} choices, {len(payload['parents'])} links")
    print(dest)


if __name__ == "__main__":
    main()
