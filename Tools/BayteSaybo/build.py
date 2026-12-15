"""Build the three OFL BayteSaybo faces using the shipped spacing and shaping tables."""

import argparse
from pathlib import Path
from string import ascii_letters, digits

import pathops
from extended import extensions
from fontTools.pens.cu2quPen import Cu2QuPen
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.ttLib import TTFont
from letters import Drawing, join
from symbols import symbols

FONTS = Path(__file__).resolve().parents[2] / "game" / "fonts"
STYLES = ("Regular", "SemiBold", "Bold")
ALPHABET = ascii_letters + "".join(chr(i) for i in range(0x410, 0x450) if chr(i) not in "Йй") + digits
EXTRA = ".,:;ІіЈјЅѕЉљЊњЏџЄєҐґҮүҺһӘәӀӏҒғıȷə"
FAMILY = "BayteSaybo"


def outline(path):
    pen = TTGlyphPen(None)
    pathops.simplify(path, clockwise=True).draw(Cu2QuPen(pen, max_err=0.75))
    return pen.glyph()


def set_names(f, style):
    # WPF reads the typographic family. Keep the four-style legacy grouping, too.
    names = f["name"]
    legal = names.getDebugName(0)
    names.names = [n for n in names.names if n.nameID in (7, 258, 259)]
    post = FAMILY + "-" + style
    values = {
        0: legal,
        1: FAMILY + (" SemiBold" if style == "SemiBold" else ""),
        2: "Bold" if style == "Bold" else "Regular",
        3: "1.000;DOF ;" + post,
        4: FAMILY + " " + style,
        5: "Version 1.000",
        6: post,
        8: "Deal or Force",
        9: "Deal or Force / Source Serif 4 by Frank Grießhammer",
        10: "Original Latin and Cyrillic lettering, figures and game symbols for Deal or Force. "
        "Spacing, OpenType layout, marks and supplementary glyphs from Source Serif 4.",
        13: (FONTS / "OFL.txt").read_text(encoding="utf-8").strip(),
        14: "https://openfontlicense.org/",
        16: FAMILY,
        17: style,
    }
    for key, value in values.items():
        names.setName(value, key, 3, 1, 0x409)
    del f["STAT"]
    f["head"].fontRevision = 1
    f["OS/2"].achVendID = "DOF "


def build(style, dest):
    f = TTFont(FONTS / f"SourceSerif4-{style}.ttf", recalcTimestamp=False)
    assert f["head"].unitsPerEm == 1000
    assert round(f["head"].fontRevision, 3) == 4.004
    cmap = dict(f.getBestCmap())
    glyf = f["glyf"]
    metrics = f["hmtx"].metrics
    design = Drawing(f["OS/2"].usWeightClass)
    drawing = {}

    def put(name, width, path):
        g = outline(path)
        assert g.numberOfContours > 0, name
        glyf[name] = g
        g.recalcBounds(glyf)
        metrics[name] = (width, g.xMin)

    def add(ch, width, path):
        assert ord(ch) not in cmap
        name = f"uni{ord(ch):04X}"
        put(name, width, path)
        for t in f["cmap"].tables:
            if t.isUnicode() and t.format in (4, 12):
                t.cmap[ord(ch)] = name

    def advance(ch):
        return metrics[cmap[ord(ch)]][0]

    def group(text, width):
        x = 0
        parts = []
        for ch in text:
            parts.append(drawing[ch].transform(1, 0, 0, 1, x, 0))
            x += advance(ch)
        return join(*parts).transform(width / x, 0, 0, 1, 0, 0)

    for ch in ALPHABET + EXTRA:
        name = cmap[ord(ch)]
        path = design.letter(ch, advance(ch))
        assert path is not None, ch
        drawing[ch] = path
        put(name, advance(ch), path)
    # The Turkish dotted i and the nine standard f ligatures are substitutions.
    for lookup in f["GSUB"].table.LookupList.Lookup:
        if lookup.LookupType == 4:
            for subtable in lookup.SubTable:
                for lig in subtable.ligatures.get("f", []):
                    w = metrics[lig.LigGlyph][0]
                    put(lig.LigGlyph, w, group("f" + "".join(lig.Component), w))
        if lookup.LookupType == 1:
            for subtable in lookup.SubTable:
                if getattr(subtable, "mapping", {}).get("i") == "glyph00298":
                    put("glyph00298", metrics["glyph00298"][0], drawing["i"])
    extensions(f, drawing, put, add, design, group)
    for ch, (width, path) in symbols().items():
        add(ch, width, path)
    # Recalculate composite bearings after substituting their bases. Old TrueType
    # instructions refer to the former point numbers, including in composites.
    for n in f.getGlyphOrder():
        g = glyf[n]
        g.removeHinting()
        if g.isComposite():
            g.recalcBounds(glyf)
            metrics[n] = (metrics[n][0], g.xMin)
    for table in ("prep", "fpgm", "cvt "):
        if table in f:
            del f[table]
    set_names(f, style)
    out = dest / f"{FAMILY}-{style}.ttf"
    f.save(out)
    test = TTFont(out)
    assert set(cmap) <= test.getBestCmap().keys()
    print(out.name, len(test.getBestCmap()), "code points")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, default=FONTS)
    args = parser.parse_args()
    args.out.mkdir(parents=True, exist_ok=True)
    for style in STYLES:
        build(style, args.out)
