"""BayteSaybo drawings. Coordinates are in 1/1000 em, baseline 0, positive y up."""

from math import hypot

import pathops


def shape(start, *segments):
    p = pathops.Path()
    p.moveTo(*start)
    for s in segments:
        {2: p.lineTo, 4: p.quadTo, 6: p.cubicTo}[len(s)](*s)
    p.close()
    if not p.clockwise:
        p.reverse()
    return p


def join(*parts):
    p = pathops.Path()
    for part in parts:
        p.addPath(part)
    return p


def mirror(p, w, h=None):
    a = p.transform(-1, 0, 0, 1, w, 0) if h is None else p.transform(1, 0, 0, -1, 0, h)
    a.reverse()
    return a


def cut(a, b):
    return pathops.op(a, b, pathops.PathOp.DIFFERENCE, clockwise=True)


def box(x, y, X, Y):
    return shape((x, y), (x, Y), (X, Y), (X, y))


def line(x, y, X, Y, weight):
    k = weight / (2 * hypot(X - x, Y - y))
    a, b = k * (Y - y), k * (x - X)
    return shape((x + a, y + b), (X + a, Y + b), (X - a, Y - b), (x - a, y - b))


def diamond(x, y, a, b):
    # Small clipped tips hold their weight at low resolution.
    return shape(
        (x - 0.1 * a, y + b),
        (x + a, y + 0.08 * b),
        (x + a, y - 0.08 * b),
        (x + 0.1 * a, y - b),
        (x - a, y - 0.08 * b),
        (x - a, y + 0.08 * b),
    )


def oval(l, b, r, t, slant=0):
    """Four compass points, a slightly faceted turn at north and south."""
    a, c = (r - l) / 2, (t - b) / 2
    x, y = l + a, b + c
    return shape(
        (x - slant, t),
        (x + 0.56 * a, t - 0.02 * c, r, y + 0.63 * c, r, y + 0.04 * c),
        (r, y - 0.54 * c, x + 0.66 * a, b + 0.03 * c, x + slant, b),
        (x - 0.56 * a, b + 0.02 * c, l, y - 0.63 * c, l, y - 0.04 * c),
        (l, y + 0.54 * c, x - 0.66 * a, t - 0.03 * c, x - slant, t),
    )


def ring(l, b, r, t, thick, thin):
    drift = (r - l) * 0.035
    return cut(oval(l, b, r, t, drift), oval(l + thick, b + thin, r - thick, t - thin, drift))


class Drawing:
    def __init__(self, weight):
        # Nominal pen widths, interpolated individually for text and capitals.
        self.major, self.minor = {400: (91, 45), 600: (119, 57), 700: (139, 65)}[weight]

    def letter(self, ch, w):
        lower = ch.islower()
        h = 478 if lower else 670
        d = self.major * (0.88 if lower else 1)
        t = self.minor * (0.93 if lower else 1)
        foot = 65 if lower else 77
        inset = 31 if lower else 34
        a = inset + foot + d / 2
        z = w - a
        m = w / 2
        v = int(0.474 * h)

        # One-sided beaks and the raised shoulder of the serif echo an engraved chart.
        def serif(x, y=0, up=1, wt=d, l=foot, r=foot):
            L, R = x - wt / 2, x + wt / 2
            return shape(
                (L - l, y),
                (L - l, y + up * t * 0.53),
                (L - 12, y + up * t * 1.00),
                (L, y + up * t * 1.76),
                (R, y + up * t * 1.76),
                (R + 10, y + up * t * 0.97),
                (R + r, y + up * t * 0.42),
                (R + r, y),
            )

        def stem(x, y=0, H=h, wt=d, bottom=True, top=True):
            sticks = [box(x - wt / 2, y, x + wt / 2, H)]
            if top:
                sticks.append(serif(x, H, -1, wt))
            if bottom:
                sticks.append(serif(x, y, 1, wt))
            return join(*sticks)

        def spike(x, y=h, size=1, side=1, down=-1):
            delta = side * t * 0.74
            return shape(
                (x, y),
                (x + side * 9, y + down * size * 156),
                (x - delta, y + down * size * 144),
                (x - side * 86, y + down * t * 0.76),
                (x - side * 94, y),
            )

        def rail(l, r, y=h, u=-1):
            return join(box(l, y, r, y + u * t), spike(r, y, 1 if h > 500 else 0.78, 1, u))

        def cross(x, X, y=v):
            return box(x, y - t * 0.51, X, y + t * 0.51)

        def bowl(l, r, b, H, wt=d):
            c = (H + b) * 0.5
            edge = l + (r - l) * 0.32

            def half(o, p):
                return shape(
                    (l, b + o),
                    (edge, b + o),
                    (r - p - 0.18 * (r - l), b + o, r - p, b + o + 0.22 * (H - b), r - p, c),
                    (r - p, H - o - 0.16 * (H - b), r - p - 0.19 * (r - l), H - o, edge, H - o),
                    (l, H - o),
                )

            return cut(half(0, 0), half(t, wt))

        def leg(x, y, X, Y, wt):
            return shape((x - wt / 2, y), (x + wt / 2, y), (X + wt / 2, Y), (X - wt / 2, Y))

        def foot_at(x, y, wt, slope, span):
            # Join a sloping stroke on its own axis. An upright cap on a diagonal
            # leaves two visible spurs just above the foot.
            up = 1 if y == 0 else -1
            L, R = x - wt / 2, x + wt / 2
            rise = t * 0.90
            mid = x + slope * rise * up
            return shape(
                (L - span, y),
                (L - span, y + up * t * 0.45),
                (mid - wt / 2, y + up * rise),
                (mid, y + up * t * 0.58),
                (mid + wt / 2, y + up * rise),
                (R + span, y + up * t * 0.45),
                (R + span, y),
            )

        def fork(x, y, X, u, wt):
            return join(leg(x, y, X, u, wt), foot_at(X, u, wt, (X - x) / (u - y), foot * 0.65))

        def diamond_dot(x, y):
            return diamond(x, y, d * 0.54 + 9, d * 0.57 + 10)

        def arc(l, r, b=-10, H=h + 10, wt=d):
            return ring(l, b, r, H, wt, t)

        def open_c(l, r, bar=False):
            c = (l + r) / 2 + 12
            k = h * 0.735
            # Open counters stay round right up to the two tapered terminals.
            shell = shape(
                (r, h * 0.938),
                (r - 6, k),
                (r - t * 0.72, k + 4),
                (r - 1.42 * t, h - t * 0.69, c + 54, h + 10 - t, c, h + 10 - t),
                (l + d + 75, h + 10 - t, l + d, h * 0.744, l + d, h * 0.488),
                (l + d, h * 0.226, l + d + 80, t - 10, c + 13, t - 10),
                (r - 91, t - 10, r - t * 1.25, h * 0.115, r - t * 0.63, h * 0.264),
                (r + 8, h * 0.242),
                (r - 7, h * 0.070),
                (r - 84, 17, c + 103, -10, c, -10),
                (l + 0.16 * w, -10, l, h * 0.20, l, h * 0.48),
                (l, h * 0.79, l + 0.20 * w, h + 10, c + 7, h + 10),
                (r - 92, h + 10, r - 63, h - 8, r, h * 0.938),
            )
            if bar:
                shell = join(
                    shell,
                    box(r - d, h * 0.097, r - 4, v),
                    shape(
                        (r - 1.7 * d, v),
                        (r + 37, v),
                        (r + 37, v - t * 0.65),
                        (r - 36, v - t),
                        (r - d, v - t * 1.2),
                        (r - 1.7 * d, v - t * 0.7),
                    ),
                )
            return shell

        # Shared skeletons belong to the same design in both alphabets.
        ch = {
            "А": "A",
            "В": "B",
            "Е": "E",
            "М": "M",
            "Н": "H",
            "О": "O",
            "Р": "P",
            "С": "C",
            "Т": "T",
            "Х": "X",
            "а": "a",
            "е": "e",
            "о": "o",
            "р": "p",
            "с": "c",
            "у": "y",
            "х": "x",
            "І": "I",
            "і": "i",
            "Ј": "J",
            "ј": "j",
            "Ѕ": "S",
            "ѕ": "s",
            "Ӏ": "I",
            "ӏ": "l",
            "Ү": "Y",
            "ү": "y",
            "Һ": "h",
            "һ": "h",
            "Ԛ": "Q",
            "ԛ": "q",
        }.get(ch, ch)
        if ch in "OoQ":
            o = arc(42, w - 42)
            if ch == "Q":
                return join(
                    o,
                    shape(
                        (m - 88, 146),
                        (m - 44, 164),
                        (m + 87, -16, w - 56, -74, w + 13, -91),
                        (w + 1, -125),
                        (m + 100, -122, m + 68, -78, m - 88, 146),
                    ),
                )
            return o
        if ch in "CcGЄєЭэ":
            if ch in "CcG":
                return open_c(43, w - 54, ch == "G")
            base = join(open_c(40, w - 60), cross(65, w * 0.60, h * 0.5))
            return mirror(base, w) if ch in "Ээ" else base
        if ch in "IilıjȷJ":
            height = 738 if ch == "l" else h
            x = m if ch not in "jȷJ" else m + 26
            if ch in "jȷJ":
                base = join(
                    stem(x, 74, height, bottom=False, top=not lower),
                    shape(
                        (x - d / 2, 80),
                        (x - d / 2, -80, x - 66, -126, -12, -173),
                        (-3, -206),
                        (x + 39, -173, x + d / 2, -56, x + d / 2, 80),
                    ),
                )
                if ch == "J":
                    base = base.transform(1, 0, 0, 0.81, 0, 127)
            else:
                base = stem(x, H=height, top=not lower)
            if lower:
                base = join(base, cap(x, height, d, t))
            if ch in "ij":
                base = join(base, diamond_dot(x, 661))
            return base
        if ch in "HИиНнПпЦцШшЩщЏџ":
            first = ch not in "Пп"
            bottom = ch in "ЦцШшЩщЏџ"
            mid = ch in "ШшЩщ"
            parts = [stem(a, top=first, bottom=not bottom), stem(z, top=first, bottom=not bottom)]
            if not first:
                parts.append(box(34, h - t, w - 34, h))
            elif bottom:
                parts.append(box(a - d / 2, 0, z + d / 2, t))
                if mid:
                    parts.append(stem(m, bottom=False))
                if ch in "ЩщЦц":
                    parts.append(tail(z + d / 2 + 68, t))
                if ch in "Џџ":
                    parts.append(tail(m + 42, t))
            elif ch in "Ии":
                parts.append(leg(a + d * 0.35, t * 0.87, z - d * 0.35, h - t * 0.87, t * 1.34))
            else:
                parts.append(cross(a, z, h * 0.515))
            return join(*parts)
        if ch in "EFLГгҐґҒғ":
            p = stem(a, top=ch == "L", bottom=ch != "L" and ch != "E")
            if ch != "L":
                p = join(p, rail(34, w - 64))
            if ch in "EFL" and ch != "F":
                p = join(p, rail(34, w - 57, 0, 1))
            if ch in "EF":
                x = w - 149
                p = join(
                    p,
                    cross(a, x, h * 0.502),
                    shape(
                        (x - t, h * 0.502),
                        (x - t * 0.59, h * 0.502 + 91),
                        (x, h * 0.502 + 98),
                        (x, h * 0.502 - 98),
                        (x - t * 0.59, h * 0.502 - 91),
                    ),
                )
            if ch in "Ґґ":
                p = join(p, box(w - 64 - d * 0.75, h, w - 64, h + 108))
            if ch in "Ғғ":
                p = join(p, cross(32, w * 0.67, h * 0.48))
            return p
        if ch in "Tт":
            return join(stem(m, top=False), rail(49, w - 49), spike(49, h, 1 if not lower else 0.78, -1))
        if ch in "DPBRЯявБ":
            rev = ch in "Яя"
            is_b = ch in "Bв"
            knee = h * (0.49 if is_b else 0.435)
            parts = [stem(a, top=False, bottom=not (is_b or ch in "DБ")), serif(a, h, -1)]
            if ch == "D":
                parts.extend([serif(a), bowl(a, w - 45, 0, h)])
            elif ch == "Б":
                parts.extend([rail(37, w - 107), serif(a), bowl(a, w - 42, 0, h * 0.54)])
            else:
                parts.append(bowl(a, w - (83 if ch in "RЯя" or is_b else 38), knee, h))
                if is_b:
                    parts.extend([serif(a), bowl(a, w - 45, 0, knee + t)])
                if rev or ch == "R":
                    x = w - 58 - d * 0.40
                    parts.append(
                        shape(
                            (m - d * 0.40, knee + 10),
                            (m + d * 0.49, knee + 10),
                            (m + d * 0.78, knee - 21, x - 35, t + 9, x + 27, t * 0.78),
                            (w - 11, t * 0.60),
                            (w - 11, 4),
                            (x - d * 0.32, -7),
                            (x - d * 0.69, 3, m + d * 0.24, knee - 89, m - d * 0.40, knee + 10),
                        )
                    )
            p = join(*parts)
            return mirror(p, w) if rev else p
        if ch in "ЬьЫыЪъ":
            hard = ch in "Ъъ"
            x = a + (85 if hard else 0)
            end = w - 40 if ch not in "Ыы" else z - d / 2 - 77
            parts = [stem(x, top=not hard), bowl(x - 4, end, 0, round(h * (0.56 if not lower else 0.59)))]
            if hard:
                parts.extend([box(45, h - t, x + d / 2 + foot, h), spike(45, h, 0.9, -1)])
            if ch in "Ыы":
                parts.append(stem(z))
            return join(*parts)
        if ch in "AЛлДд":
            # Splayed, asymmetric legs. A and Cyrillic Л share a cut apex.
            lo = 90 if ch == "A" else 114
            hi = w - lo - d * 0.28
            apex = m - 4
            bridge = ch in "Дд"
            if bridge:
                lo += 27
                hi -= 20
            lx = apex - (12 if ch == "A" else 48)
            rx = apex + (12 if ch == "A" else 58)
            p = shape(
                (lo - t * 0.61, 0),
                (lx - t * 0.61, h),
                (rx + d * 0.535, h),
                (hi + d * 0.535, 0),
                (hi - d * 0.535, 0),
                (rx - d * 0.535 * (1 - t / h) + (hi - rx) * t / h, h - t),
                (lx + t * 0.61 + (lo - lx) * t / h, h - t),
                (lo + t * 0.61, 0),
            )
            if ch == "A":
                p = shape(
                    (lo - t * 0.61, 0),
                    (lx - t * 0.61, h),
                    (rx + d * 0.535, h),
                    (hi + d * 0.535, 0),
                    (hi - d * 0.535, 0),
                    (m - 6, h - d * 0.91),
                    (lo + t * 0.61, 0),
                )
            if bridge:
                return join(p, box(42, 0, w - 42, t), tail(w - 37, t), mirror(tail(w - 37, t), w))
            if ch == "A":
                p = join(p, cross(w * 0.264, w * 0.696, h * 0.329))
            return join(
                p,
                foot_at(lo, 0, t * 1.22, (lx - lo) / h, foot * 0.59),
                foot_at(hi, 0, d * 1.07, (rx - hi) / h, foot * 0.51),
            )
        if ch in "VvWw":
            l, r = 72 + d * 0.42, w - 68 - t * 0.35
            big, small = d * 1.02, t * 1.20
            left, right = (
                foot_at(l, h, big, (l - w * 0.32) / h, foot * 0.60),
                foot_at(r, h, small, (r - w * 0.70) / h, foot * 0.60),
            )
            if ch in "Vv":
                x = m - 3
                p = shape(
                    (l - big / 2, h),
                    (x - d * 0.44, 0),
                    (x + d * 0.37, 0),
                    (r + small / 2, h),
                    (r - small / 2, h),
                    (x + 18, d * 1.15),
                    (l + big / 2, h),
                )
                return join(
                    p,
                    foot_at(l, h, big, (l - x) / h, foot * 0.61),
                    foot_at(r, h, small, (r - x) / h, foot * 0.61),
                )
            c = m - 18
            p = shape(
                (l - big / 2, h),
                (w * 0.30 - d * 0.46, 0),
                (w * 0.30 + d * 0.29, 0),
                (c, h * 0.74),
                (w * 0.70 - d * 0.47, 0),
                (w * 0.70 + d * 0.29, 0),
                (r + small / 2, h),
                (r - small / 2, h),
                (w * 0.70 + 12, d * 1.40),
                (c + big / 2, h),
                (c - big / 2, h),
                (w * 0.30 + 16, d * 1.40),
                (l + big / 2, h),
            )
            return join(p, left, right, foot_at(c, h, big, (c - w * 0.68) / h, foot * 0.51))
        if ch in "XxYУy":
            l, r = 86 + d * 0.37, w - 88 - t * 0.32
            if ch in "Xx":

                def diagonal(x, wt):
                    slope = (2 * x - w) / h
                    return join(
                        leg(x, h, w - x, 0, wt),
                        foot_at(x, h, wt, slope, foot * 0.62),
                        foot_at(w - x, 0, wt, slope, foot * 0.62),
                    )

                return join(diagonal(l, d * 1.15), diagonal(r, t * 1.46))
            # A single crotch and a single contour through both arms and the tail.
            # The inner vertex is the intersection of the two sloping edges.
            big, small = d * 1.10, t * 1.21
            y = h * 0.40 if ch == "Y" else (155 if ch == "У" else 4)
            x = m - d / 2 if ch == "Y" else (m - 3 if ch == "У" else m - small * 0.49)
            right = x + d if ch == "Y" else x + small
            u = (x - l + big / 2) / (h - y)
            v = (r - small / 2 - x) / (h - y)
            dy = big / (u + v)
            arms = [
                (l - big / 2, h),
                (l + big / 2, h),
                (x + v * dy, y + dy),
                (r - small / 2, h),
                (r + small / 2, h),
                (right, y),
            ]
            if ch == "Y":
                ends = [(right, 0), (x, 0), (x, y)]
                foot_piece = serif(m)
            elif ch == "У":
                ends = [
                    (right - v * 175, -20, 142, -60, 46, 27),
                    (57, 96),
                    (118, 137),
                    (m - 120, 28, x - v * 64, y - 64, x, y),
                ]
                foot_piece = pathops.Path()
            else:
                ends = [
                    (right - v * 150, y - 150, 143, -243, 39, -207),
                    (11, -142),
                    (62, -90),
                    (149, -165, x - v * 54, y - 54, x, y),
                ]
                foot_piece = pathops.Path()
            return join(
                shape(*arms, *ends),
                foot_piece,
                foot_at(l, h, big, -u, foot * 0.61),
                foot_at(r, h, small, v, foot * 0.61),
            )
        if ch in "MмN":
            x = 108 + t / 2
            if ch == "N":
                # Snap a near-coincident tip to the upright. A one-unit spur in
                # SemiBold makes the map's distance field fill outside the N.
                half = d * 1.12 / 2
                start, end = x + 47, w - x - 33
                edge = w - x + t * 1.15 / 2
                tip = end + half
                if abs(tip - edge) < 2:
                    tip = edge
                return join(
                    stem(x, wt=t * 1.15),
                    stem(w - x, wt=t * 1.15, bottom=False),
                    shape((start - half, h), (start + half, h), (tip, 0), (end - half, 0)),
                )
            x = w * 0.16
            p = shape(
                (x - d * 0.20, h),
                (x + d * 0.79, h),
                (m + 24, d * 1.15),
                (w - x - d * 0.44, h),
                (w - x + t * 0.47, h),
                (m + d * 0.30, 9),
                (m - d * 0.49, 9),
            )
            return join(stem(x, wt=t * 1.15), stem(w - x), p)
        if ch in "KkКкЖж":
            many = ch in "Жж"
            x = m if many else a
            knee = x + (0.063 * w if many else 0.135 * w)
            arms = join(
                cross(x, knee + 19, h * 0.46),
                fork(knee, h * 0.455, w - 116, h, t * 1.5),
                fork(knee, h * 0.50, w - d * 0.53 - 76, 0, d * 1.08),
            )
            if many:
                arms = join(arms, mirror(arms, w))
            if ch == "k":
                return join(stem(x, H=736, top=False), cap(x, 736, d, t), arms)
            return join(stem(x), arms)
        if ch in "Zz":
            return join(
                rail(64, w - 49, 0, 1),
                mirror(rail(60, w - 59), w),
                leg(60 + d * 0.55, 0, w - 60 - d * 0.55, h, d * 1.1),
            )
        if ch in "Юю":
            x = a + 119
            return join(stem(a), cross(a, x + 50), arc(x, w - 42))
        if ch in "Фф":
            return join(
                arc(40, w - 40, 52 if not lower else -9, h - 48 if not lower else h + 9, d * 0.85),
                stem(m, -41 if not lower else -214, h + 43 if not lower else 717),
            )
        if ch in "UuЧч":
            if ch in "Чч":
                return join(
                    stem(z),
                    stem(a, h * 0.53, bottom=False),
                    shape(
                        (a - d / 2, h * 0.54),
                        (a - d / 2, h * 0.25, m, h * 0.25, z, h * 0.38),
                        (z, h * 0.38 + t),
                        (m, h * 0.28 + t, a + d / 2, h * 0.27 + t, a + d / 2, h * 0.54),
                    ),
                )
            thin = t * 1.17 if ch == "U" else d
            x = w - inset - foot - thin / 2
            floor = h * 0.386
            p = join(
                stem(a, floor, bottom=False),
                stem(x, floor, wt=thin, bottom=False),
                shape(
                    (a - d / 2, floor + 1),
                    (a - d / 2, 91, a + 35, -10, m, -10),
                    (x - 42, -10, x + thin / 2, 92, x + thin / 2, floor + 1),
                    (x - thin / 2, floor + 1),
                    (x - thin / 2, 104, x - 78, t, m + 7, t),
                    (a + 83, t, a + d / 2, 106, a + d / 2, floor + 1),
                ),
            )
            if lower:
                p = join(p, stem(x, H=floor, top=False))
            return p
        return self.curves(ch, w, h, d, t, a, stem, serif, arc, diamond_dot, leg, spike)

    def curves(self, ch, w, h, d, t, a, stem, serif, arc, dot, leg, spike):
        m, z = w / 2, w - a
        if ch in "eəӘә":
            r = w - 41
            p = shape(
                (r, h * 0.465),
                (41 + d, h * 0.465),
                (41 + d, t + 71, m - 29, t, m + 23, t),
                (w - 153, t, w - 94, 86, w - 61, 133),
                (w - 29, 109),
                (w - 66, 31, w - 151, -10, m - 4, -10),
                (106, -10, 41, 98, 41, 222),
                (41, 380, 137, h + 10, m + 8, h + 10),
                (r - 71, h + 10, r, 402, r, h * 0.465),
            )
            p = cut(
                p,
                shape(
                    (41 + d, h * 0.465 + t * 0.83),
                    (49 + d, 400, m - 55, h + 10 - t, m + 4, h + 10 - t),
                    (r - d * 0.88, h + 10 - t, r - d * 0.90, h * 0.465 + t * 0.83),
                ),
            )
            if ch != "e":
                return mirror(mirror(p, w), 0, h)
            return p
        if ch in "bpdq":
            desc = ch in "pq"
            x = a - 23
            p = join(
                arc(x - 24, w - 40),
                stem(x, -222 if desc else 0, h if desc else 732, bottom=desc, top=False),
                cap(x, h if desc else 732, d, t),
            )
            if not desc:
                p = join(p, shape((x - d / 2, -8), (x + d / 2, 41), (x + d / 2, 140), (x - d / 2, 140)))
            return mirror(p, w) if ch in "dq" else p
        if ch in "nhrm":
            height = 731 if ch == "h" else h
            top = h * 0.555
            p = join(stem(a, H=height, top=False), cap(a, height, d, t))
            if ch == "r":
                return join(
                    p,
                    shape(
                        (a, top),
                        (a + 54, h - 8, w - 116, h + 35, w - 34, h - 9),
                        (w - 60, h - 108),
                        (w - 135, h - 83),
                        (w - 174, h - 37, a + 94, h - 84, a, top - 119),
                    ),
                )

            def arch(x, X):
                return join(
                    stem(X, H=top, top=False),
                    shape(
                        (x, top + 69),
                        (x + 69, h + 18, X + d / 2 + 1, h + 96, X + d / 2, top),
                        (X - d / 2, top),
                        (X - d / 2, h - 66, x + 141, h - 28, x, top - 8),
                    ),
                )

            return join(p, arch(a, m), arch(m, z)) if ch == "m" else join(p, arch(a, z))
        if ch == "a":
            x = w - 95
            cx = x - d
            p = shape(
                (66, 365),
                (96, 442, 201, 489, m + 19, 489),
                (x - 28, 489, x, 424, x, 299),
                (x, 116),
                (x, 58, x + 37, 40, w - 23, 66),
                (w - 10, 37),
                (w - 58, -16, x - 58, -50, cx, 63),
                (cx, 306),
                (cx, 402, cx - 44, 440, m - 13, 440),
                (168, 440, 176, 383, 156, 334),
                (98, 330),
            )
            b = shape(
                (cx + 5, 294),
                (cx + 5, 294 - t),
                (181, 201, 44 + d, 171, 44 + d, 125),
                (44 + d, 35, cx - 63, 36, cx + 3, 119),
                (cx + 4, 65),
                (265, -39, 44, -47, 44, 114),
                (44, 219, 176, 238, cx + 5, 294),
            )
            return join(p, b)
        if ch == "g":
            # Open descender, so that the loop stays clear at 16 px.
            x = w - 118
            return join(
                arc(38, x + 15, 77, h + 10, d * 0.94),
                shape(
                    (x - d + 14, 292),
                    (x - d + 14, 460),
                    (w - 46, 485),
                    (w - 27, 429),
                    (x + 14, 403),
                    (x + 14, 9),
                    (x + 14, -157, m + 105, -236, 60, -196),
                    (39, -132),
                    (106, -78),
                    (171, -150, m + 49, -196, x - d + 14, -9),
                ),
            )
        if ch in "ft":
            x = 125 + d / 3
            if ch == "f":
                base = join(
                    stem(x, H=500, top=False),
                    shape(
                        (x - d / 2, 492),
                        (x - d / 2, 681, 221, 773, w - 52, 731),
                        (w - 26, 675),
                        (w - 66, 627),
                        (w - 110, 646),
                        (w - 174, 743, x + d / 2, 628, x + d / 2, 492),
                    ),
                )
            else:
                base = shape(
                    (x - d / 2, 459),
                    (x - d / 2, 532),
                    (x + d / 2 - 23, 605),
                    (x + d / 2, 605),
                    (x + d / 2, 136),
                    (x + d / 2, 41, w - 98, 43, w - 33, 88),
                    (w - 10, 56),
                    (w - 115, -45, x - d / 2, -37, x - d / 2, 131),
                )
            return join(base, shape((32, 476 - t), (32, 470), (x, 486), (w - 14, 486), (w - 27, 476 - t)))
        if ch in "Ss":
            # Curved spine with engraved wedge ends.
            H = h + 11
            s = d * 0.97
            x = w - 56
            return shape(
                (x - 2, H - 0.06 * h),
                (x - 8, H - 0.28 * h),
                (x - 8 - 0.7 * t, H - 0.27 * h),
                (x - 1.6 * t, H - 0.09 * h, x - 99, H - t, m - 5, H - t),
                (65 + s, H - t, 32 + s, 0.68 * h, m + 0.12 * w, 0.57 * h),
                (w - 52, 0.48 * h, w - 43, 0.38 * h, w - 43, 0.27 * h),
                (w - 43, 0.10 * h, w - 126, -11, m - 7, -11),
                (125, -11, 53, 0.062 * h),
                (47, 0.277 * h),
                (47 + 0.73 * t, 0.277 * h),
                (119, 0.13 * h, 139, t - 11, m, t - 11),
                (w - 50 - s, t - 11, w - 11 - s, 0.32 * h, m - 0.128 * w, 0.411 * h),
                (61, 0.49 * h, 51, 0.615 * h, 51, 0.723 * h),
                (51, 0.916 * h, m - 122, H, m + 15, H),
                (x - 55, H, x - 2, H - 0.06 * h),
            )
        if ch in "Зз3":
            x = w - 46
            k = h * 0.494
            return shape(
                (67, h * 0.707),
                (53, h * 0.918),
                (m - 6, h + 100, x - 19, h + 19, x - 19, h * 0.765),
                (x - 19, h * 0.64, m + 92, k + 35, m + 54, k + 16),
                (x - 25, k - 6, x, k - 69, x, h * 0.26),
                (x, -23, m - 54, -67, 39, h * 0.083),
                (64, h * 0.209),
                (111, h * 0.21),
                (147, t * 0.59, m + 112, -2, x - d, h * 0.257),
                (x - d, k - 36, m + 24, k - t * 0.56, w * 0.313, k - t * 0.56),
                (w * 0.313, k + t * 0.46),
                (m + 57, k + t * 0.46, x - d - 16, k + 76, x - d - 16, h * 0.747),
                (x - d - 16, h + 9, w * 0.32, h + 17, 68 + t * 0.74, h * 0.707),
            )
        if ch == "б":
            return join(
                arc(44, w - 42),
                shape(
                    (44, 246),
                    (42, 706, w - 197, 616, w - 91, 751),
                    (w - 51, 735),
                    (w - 90, 525, 110, 657, 105, 279),
                ),
            )
        if ch in "ЊњЉљ":
            x = w * 0.515
            base = self.letter("Н" if ch == "Њ" else "н" if ch == "њ" else "Л" if ch == "Љ" else "л", x + a)
            return join(base, ring(x - d / 2, 0, w - 41, h * 0.54, d, t))
        if ch in "012456789":
            return self.figure(ch, w, d, t, serif, leg, spike)
        if ch in ".,:;":
            p = (
                dot(m, 57)
                if ch in ".:"
                else shape(
                    (m - 47, -146),
                    (m - 64, -119),
                    (m + 13, -51, m + 8, -2, m - 58, 23),
                    (m - 60, 82),
                    (m + 4, 136),
                    (m + 125, 66, m + 43, -88, m - 47, -146),
                )
            )
            return join(p, dot(m, 413)) if ch in ":;" else p

    def figure(self, ch, w, d, t, serif, leg, spike):
        m = w / 2
        l, r = 42, w - 42
        h = 662
        if ch == "0":
            return ring(l, -11, r, h + 11, d * 0.95, t)
        if ch == "1":
            x = m + 21
            return join(
                box(x - d / 2, 0, x + d / 2, h - 31),
                serif(x, 0, 1, d, 121, 119),
                shape(
                    (91, 534),
                    (x + d / 2 - 28, h + 9),
                    (x + d / 2, h + 9),
                    (x + d / 2, 544),
                    (x - d / 2, 544),
                    (104, 491),
                ),
            )
        if ch == "2":
            return join(
                shape(
                    (54, 504),
                    (99, 702, r, 760, r, 488),
                    (r, 325, 293, 206, 132, 90),
                    (r, 90),
                    (r, 0),
                    (47, 0),
                    (47, 63),
                    (286, 307, r - d, 352, r - d, 487),
                    (r - d, 645, 205, 698, 157, 472),
                    (93, 458),
                ),
                spike(r, 0, 1, 1, 1),
            )
        if ch == "4":
            x = w - 133
            return join(
                box(x - d / 2, 0, x + d / 2, h),
                box(22, 164, w - 16, 164 + t * 1.22),
                leg(53, 203, x - d * 0.22, h, t * 1.27),
                serif(x, 0, 1, d, 94, 61),
            )
        if ch == "5":
            return join(
                shape(
                    (104, h),
                    (r, h),
                    (r - 19, h - d * 0.87),
                    (158, h - d * 0.87),
                    (139, 396),
                    (256, 440, r, 428, r, 214),
                    (r, -16, 199, -73, 43, 61),
                    (77, 152),
                    (126, 149),
                    (178, 8, r - d, 5, r - d, 204),
                    (r - d, 314, 317, 392, 82, 321),
                )
            )
        if ch in "69":
            p = join(
                ring(47, -10, r, 399, d * 0.94, t),
                shape(
                    (47, 185),
                    (37, 503, m + 53, 660, r - 23, 679),
                    (r - 19, 635),
                    (m + 46, 596, 47 + d, 475, 47 + d, 185),
                ),
            )
            return p if ch == "6" else p.transform(-1, 0, 0, -1, w, h)
        if ch == "7":
            return join(
                box(65, h - d * 0.91, r, h),
                spike(65, h, 1, -1),
                shape(
                    (r, h - 10),
                    (r, h - 71),
                    (m + 27, 218, m + 14, 91, m + 12, 0),
                    (m - d - 14, 0),
                    (m - d - 14, 133, m, 286, r - 93, h - 72),
                ),
            )
        if ch == "8":
            return join(ring(62, 302, w - 62, h + 11, d * 0.90, t), ring(42, -11, r, 302 + t, d * 0.95, t))


def cap(x, h, d, t):
    return shape(
        (x - d / 2 - 65, h - 29),
        (x + d / 2 - 14, h + 14),
        (x + d / 2, h + 14),
        (x + d / 2, h - 115),
        (x - d / 2, h - 115),
        (x - d / 2 - 8, h - t - 18),
        (x - d / 2 - 65, h - t - 12),
    )


def tail(x, t):
    return shape((x - 119, t), (x, t), (x - 12, -142), (x - t, -149), (x - 102, 0), (x - 119, 0))
