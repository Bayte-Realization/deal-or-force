"""Regression checks for BayteSaybo. Run from any directory after building."""

import json
import re
import unicodedata

import uharfbuzz as hb
from fontTools.ttLib import TTFont
from symbols import symbols

from build import ALPHABET, FAMILY, FONTS, STYLES


def corpus():
    # The game's Latin/Cyrillic translations are flat, one JSON pair per line.
    # Exclude descriptor metadata such as system fallback families in other scripts.
    text = set()
    value = re.compile(r'^\s*"(?:[^"\\]|\\.)+"\s*:\s*("(?:[^"\\]|\\.)*")')
    for lang in ("russian", "english", "french", "italian", "portuguese", "spanish", "turkish", "german"):
        tables = FONTS.parent / "localization" / lang
        count = 0
        for path in tables.glob("*.json"):
            if path.name.startswith("_"):
                continue
            for line in path.read_text(encoding="utf-8-sig").splitlines():
                match = value.match(line)
                if match:
                    text.update(json.loads(match[1]).splitlines())
                    count += 1
        assert count, lang
    text.discard("")
    return text


def advances(font, text):
    buf = hb.Buffer()
    buf.add_str(text)
    buf.guess_segment_properties()
    hb.shape(font, buf)
    return [p.x_advance for p in buf.glyph_positions]


def check(style, texts, chars):
    before_path = FONTS / f"SourceSerif4-{style}.ttf"
    after_path = FONTS / f"{FAMILY}-{style}.ttf"
    a, b = TTFont(before_path), TTFont(after_path)
    # A sub-two-unit straight edge on N used to draw an extra white
    # rectangle for every occurrence in a country name on the 3D map.
    n = b["glyf"][b.getBestCmap()[ord("N")]]
    points = list(n.coordinates)
    for i, (x, y) in enumerate(points):
        j = (i + 1) % len(points)
        if n.flags[i] & n.flags[j] & 1:
            dx, dy = points[j][0] - x, points[j][1] - y
            assert dx * dx + dy * dy >= 4, (style, "N", i, "MSDF sliver")
    assert b["name"].getDebugName(16) == FAMILY
    assert b["name"].getDebugName(17) == style
    old, new = a.getBestCmap(), b.getBestCmap()
    missing = sorted(c for c in chars if ord(c) not in new)
    assert not missing, missing
    for table, fields in [
        ("head", ("unitsPerEm",)),
        ("hhea", ("ascent", "descent", "lineGap")),
        (
            "OS/2",
            ("usWeightClass", "sTypoAscender", "sTypoDescender", "sTypoLineGap", "usWinAscent", "usWinDescent"),
        ),
    ]:
        for field in fields:
            assert getattr(a[table], field) == getattr(b[table], field), field
    for code, name in old.items():
        assert a["hmtx"][name][0] == b["hmtx"][new[code]][0], hex(code)
    for c in ALPHABET:
        g = b["glyf"][new[ord(c)]]
        assert g.numberOfContours > 0 and g.yMax <= 1036 and g.yMin >= -335, c
    assert len({b["hmtx"][new[ord(c)]][0] for c in "0123456789"}) == 1
    assert b["glyf"][new[ord("у")]].coordinates == b["glyf"][new[ord("y")]].coordinates
    # Compare advances at every glyph, so equal totals cannot hide a shifted wrap.
    # Text previously requiring fallback cannot be compared to the old face alone.
    old_face = hb.Font(hb.Face(before_path.read_bytes()))
    new_face = hb.Font(hb.Face(after_path.read_bytes()))
    checked = 0
    for line in texts:
        if all(ord(c) in old for c in line):
            assert advances(old_face, line) == advances(new_face, line), (style, line[:90])
            checked += 1
    print(
        f"{style}: {len(new)} code points, {len(old)} original advances, "
        f"{checked} shaped lines identical, {len(texts) - checked} require fallback in original"
    )


if __name__ == "__main__":
    texts = corpus()
    chars = {c for c in "".join(texts) if unicodedata.category(c) not in ("Cc", "Cf")}
    print(f"{len(texts)} distinct localized lines, {len(chars)} visible characters")
    chars.update(ALPHABET + "ЁёЙйІіЇїҐґЄєЎўӘәӨөҚқҢңҰұҒғҺһҮүĲĳ")
    chars.update(map(chr, range(0xC0, 0x180)))
    chars.update(symbols())
    for style in STYLES:
        check(style, texts, chars)
