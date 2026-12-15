"""Additional European letters, marks and the game's historical place names."""

from unicodedata import category, combining, normalize

import pathops
from letters import box, diamond, join, line, mirror, shape, tail


def extensions(f, drawing, put, add, design, group):
    cmap = f.getBestCmap().copy()
    d, t = design.major, design.minor

    def width(c):
        return f["hmtx"][cmap[ord(c)]][0]

    def read(c):
        if c in drawing:
            return drawing[c]
        p = pathops.Path()
        f.getGlyphSet()[cmap[ord(c)]].draw(p.getPen(f.getGlyphSet()))
        return p

    def replace(c, p):
        put(cmap[ord(c)], width(c), p)
        drawing[c] = p

    # Diamond tittle, paired tittle and Cyrillic breve have their own cap size.
    def dots(x, y, r):
        return join(diamond(x - 107, y, r, r * 1.04), diamond(x + 107, y, r, r * 1.04))

    for upper in (False, True):
        y = 797 if upper else 654
        r = 30 + 0.29 * d
        i = "Ï" if upper else "ï"
        replace(i, join(drawing["I" if upper else "ı"], dots(width(i) / 2, y, r)))
        put("glyph00796" if upper else "uni0308", 0, dots(0, y, r))
        put("glyph00794" if upper else "uni0307", 0, diamond(0, y, r + 6, r + 10))
        breve = shape(
            (-171, y + 62),
            (-131, y + 80),
            (-74, y - 58, 74, y - 58, 131, y + 80),
            (171, y + 62),
            (118, y - 118, -118, y - 118, -171, y + 62),
        )
        put("glyph01101" if upper else "glyph01100", 0, breve)

    # Common letters that the original font stores as independent outlines.
    for c, base in zip("ŁłØøĐđ", "LlOoDd"):
        x = width(c)
        stroke = (
            line(50, 205, x - 83, 535, t)
            if c == "Ł"
            else line(9, 240, x - 5, 451, t)
            if c == "ł"
            else line(74, -44, x - 74, 710 if c == "Ø" else 526, t)
            if c in "Øø"
            else box(16, 310, 305, 310 + t)
            if c == "Đ"
            else box(x - 287, 568, x - 9, 568 + t)
        )
        replace(c, join(design.letter(base, x), stroke))
    for c, b in zip("ҖҗҚқҢңҲҳҶҷ", "ЖжКкНнХхЧч"):
        replace(c, join(design.letter(b, width(c)), tail(width(c) - 28, t)))
    for c, b in zip("ӨөѲѳ", "OoOo"):
        replace(
            c,
            join(
                design.letter(b, width(c)),
                box(79, 302 if b == "O" else 212, width(c) - 79, (302 if b == "O" else 212) + t),
            ),
        )
    for c, b in zip("Ŧŧ", "Tt"):
        w = width(b)
        x = w / 2 if c == "Ŧ" else 125 + d * 0.88 / 3
        y = 301 if c == "Ŧ" else 235
        span = w * 0.31
        add(c, w, join(read(b), box(x - span, y, x + span, y + t)))
    for c, text in zip(
        "ĲĳǄǅǆǇǈǉǊǋǌǱǲǳ", ("IJ", "ij", "DŽ", "Dž", "dž", "LJ", "Lj", "lj", "NJ", "Nj", "nj", "DZ", "Dz", "dz")
    ):
        w = sum(map(width, text))
        for letter in text:
            drawing[letter] = read(letter)
        add(c, w, group(text, w))
    for c, b in zip("ԚԛԜԝѸѹ", "QqWwУу"):
        if c in "Ѹѹ":
            text = "Оу" if c == "Ѹ" else "оу"
            w = sum(map(width, text))
            add(c, w, group(text, w))
        else:
            add(c, width(b), read(b))

    # Additional precomposed vowels, historic names and regional alphabets.
    # Place the marks relative to actual ink so a stacked mark stays within the line.
    def accent(mark):
        if mark in "̥̭̰̯̏̑":
            if mark == "̏":
                return mirror(read("̋"), 0)
            if mark == "̑":
                return mirror(read("̆"), 0, 0)
            if mark == "̯":
                return mirror(read("̮"), 0, 0)
            return read({"̥": "̊", "̭": "̂", "̰": "̃"}[mark])
        return read(mark) if ord(mark) in cmap else None

    for start, end in ((0x100, 0x250), (0x400, 0x500), (0x1E00, 0x1F00)):
        for cp in range(start, end):
            c = chr(cp)
            if cp in cmap or not category(c).startswith("L"):
                continue
            seq = normalize("NFD", c)
            if len(seq) < 2 or ord(seq[0]) not in cmap:
                continue
            base = seq[0]
            marks = [(mark, accent(mark)) for mark in seq[1:]]
            if any(path is None for mark, path in marks):
                continue
            base = {"i": "ı", "j": "ȷ"}.get(base, base)
            p = read(base)
            w = width(base)
            high = sum(combining(k) == 230 for k, _ in marks)
            for k, mark in marks:
                l, b, r, h = mark.bounds
                x = (w - l - r) / 2
                if combining(k) == 230:
                    sy = min(1, (1000 - p.bounds[3] - 34 * high) / (high * (h - b)))
                    y = p.bounds[3] + 34 - b * sy
                    high -= 1
                else:
                    sy = 1
                    if k in "̨̧":
                        x = w * (0.62 if k == "̨" else 0.50)
                        y = 0
                    else:
                        y = min(0, p.bounds[1]) - 48 - h
                p = join(p, mark.transform(1, 0, 0, sy, x, y))
            add(c, w, p)
