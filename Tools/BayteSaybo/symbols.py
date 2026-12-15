"""Original BayteSaybo pictograms. Coordinates are in a 1000-unit em, y upwards."""

from math import cos, hypot, radians, sin

import pathops


def _outline(start, *segments):
    """A pair draws a line. Four coordinates draw a quadratic through a control point."""
    path = pathops.Path()
    path.moveTo(*start)
    for segment in segments:
        if len(segment) == 2:
            path.lineTo(*segment)
        else:
            path.quadTo(*segment)
    path.close()
    if not path.clockwise:
        path.reverse()
    return path


def _polygon(*vertices, rounding=8):
    """Set each corner back by a small, fixed distance along its two edges."""
    segments = []
    for i, (x, y) in enumerate(vertices):
        for j in (i - 1, (i + 1) % len(vertices)):
            dx, dy = vertices[j][0] - x, vertices[j][1] - y
            k = min(0.45, rounding / hypot(dx, dy))
            point = (x + k * dx, y + k * dy)
            segments.append(point if j == i - 1 else (x, y, *point))
    return _outline(*segments)


def _box(x, y, w, h, rounding=10):
    return _polygon((x, y), (x, y + h), (x + w, y + h), (x + w, y), rounding=rounding)


def _radial(radius, angle, x=370, y=330):
    return x + radius * cos(radians(angle)), y + radius * sin(radians(angle))


def _disc(x, y, r):
    # Eight short arcs keep the outline quadratic even before TTF conversion.
    control = r / cos(radians(22.5))
    arcs = [(*_radial(control, a - 22.5, x, y), *_radial(r, a - 45, x, y)) for a in range(90, -270, -45)]
    return _outline((x, y + r), *arcs)


def _turn(path, angle):
    c, s = cos(radians(angle)), sin(radians(angle))
    return path.transform(c, s, -s, c, 370 - 370 * c + 330 * s, 330 - 370 * s - 330 * c)


def _join(*parts, holes=()):
    # The caller simplifies the assembled outline using the nonzero winding rule.
    path = pathops.Path()
    for part in parts:
        path.addPath(part)
    for hole in holes:
        counter = hole.transform(1)
        counter.reverse()
        path.addPath(counter)
    return path


def _anchor():
    body = _outline(
        (370, 0),
        (339, 25),
        (164, 64, 107, 200),
        (47, 183),
        (92, 345),
        (227, 247),
        (173, 228),
        (217, 134, 332, 103),
        (338, 492),
        (402, 492),
        (408, 103),
        (523, 134, 567, 228),
        (513, 247),
        (648, 345),
        (693, 183),
        (633, 200),
        (576, 64, 401, 25),
    )
    return _join(body, _box(204, 370, 332, 60, 25), _disc(370, 561, 99), holes=[_disc(370, 561, 47)])


def _crossed():
    sword = _join(
        _polygon((370, 756), (420, 652), (414, 148), (326, 148), (320, 652)),
        _polygon((234, 162), (506, 162), (506, 72), (474, 72), (449, 100), (291, 100), (266, 72), (234, 72)),
        _box(338, -46, 64, 190),
        _disc(370, -56, 49),
    )
    return _join(_turn(sword, 45), _turn(sword, -45))


def _command():
    # Each loop opens out into the two adjacent sides of the central square.
    loop = _outline((454, 414), (454, 510), (454, 640, 570, 640), (680, 640, 680, 530), (680, 414, 550, 414))
    hole = _outline((517, 477), (517, 524), (517, 580, 570, 580), (620, 580, 620, 530), (620, 477, 564, 477))
    sides = [_box(256, 414, 228, 63), loop]
    return _join(
        *(_turn(part, a) for part in sides for a in range(0, 360, 90)),
        holes=[_turn(hole, a) for a in range(0, 360, 90)],
    )


def _hatching():
    # A diagonal lattice cropped at the inside of the frame.
    center = _polygon((370, 427), (467, 330), (370, 233), (273, 330))
    corner = center.transform(translateX=134, translateY=134)
    wedge = _polygon((310, 561), (430, 561), (370, 501))
    holes = [center]
    for angle in range(0, 360, 90):
        holes.extend((_turn(corner, angle), _turn(wedge, angle)))
    return _join(_box(78, 38, 584, 584, 20), holes=holes)


def _radiation():
    blade = _outline((210, 61), (284, 18, 370, 18), (456, 18, 530, 61), (434, 227), (370, 191, 306, 227))
    sign = _join(_disc(370, 338, 65), *(_turn(blade, a) for a in (0, 120, 240)))
    return sign.transform(translateY=19)


def _alembic():
    bottle = _outline(
        (258, 647),
        (472, 647),
        (448, 587),
        (400, 587),
        (373, 498),
        (478, 472, 540, 376),
        (700, 119),
        (656, 95),
        (439, 310),
        (459, 0, 252, 0),
        (47, 0, 47, 207),
        (47, 362, 218, 457),
        (262, 587),
        (237, 587),
    )
    air = _outline(
        (312, 587),
        (362, 587),
        (309, 454),
        (422, 426, 471, 359),
        (369, 419, 375, 287),
        (377, 223),
        (308, 189, 238, 220),
        (169, 250, 116, 225),
        (122, 325, 267, 413),
    )
    return _join(bottle, holes=[air])


def _gear():
    tooth = _polygon((282, 523), (317, 648), (423, 648), (458, 523), rounding=14)
    return _join(
        _disc(370, 330, 242), *(_turn(tooth, a) for a in range(0, 360, 45)), holes=[_disc(370, 330, 131)]
    )


def _spark(reach, shoulder):
    return _outline(
        (370, 330 + reach),
        (370 + shoulder, 330 + shoulder, 370 + reach, 330),
        (370 + shoulder, 330 - shoulder, 370, 330 - reach),
        (370 - shoulder, 330 - shoulder, 370 - reach, 330),
        (370 - shoulder, 330 + shoulder, 370, 330 + reach),
    )


def _flower():
    petal = _outline(
        (370, 416), (239, 455, 239, 538), (239, 656, 370, 656), (501, 656, 501, 538), (501, 455, 370, 416)
    )
    return _join(
        _disc(370, 330, 182), *(_turn(petal, a) for a in range(0, 360, 72)), holes=[_disc(370, 330, 75)]
    )


def _heart():
    leaf = _outline(
        (370, 128),
        (330, 213, 205, 288),
        (52, 377, 66, 494),
        (79, 614, 205, 615),
        (305, 615, 319, 525),
        (330, 450, 253, 437),
        (188, 428, 179, 494),
        (157, 476, 168, 439),
        (180, 388, 261, 344),
        (339, 301, 370, 247),
        (401, 301, 479, 344),
        (560, 388, 572, 439),
        (583, 476, 561, 494),
        (552, 428, 487, 437),
        (410, 450, 421, 525),
        (435, 615, 535, 615),
        (661, 614, 674, 494),
        (688, 377, 535, 288),
        (410, 213, 370, 128),
    )
    tail = _outline((345, 189), (397, 238), (447, 100, 337, 41), (269, 4, 201, 49), (320, 52, 345, 189))
    return _join(leaf, tail)


def symbols():
    """Return Unicode character -> (advance width, pathops.Path)."""
    arrow = _polygon(
        (55, 410), (489, 410), (473, 310), (691, 446), (473, 582), (489, 482), (55, 482), rounding=13
    )
    triangle = _polygon((142, 194), (370, 483), (598, 194), rounding=15)
    star = _polygon(*(_radial(336 if i % 2 == 0 else 149, 90 - i * 36, y=301) for i in range(10)))
    frame = _join(
        _polygon((370, 660), (700, 330), (370, 0), (40, 330)),
        holes=[_polygon((370, 566), (606, 330), (370, 94), (134, 330))],
    )
    paths = {
        "⇄": _join(arrow, _turn(arrow, 180)),
        "≡": _join(*(_box(72, y, 596, 72, 15) for y in (119, 294, 469))),
        "▴": triangle,
        "▸": _turn(triangle, -90),
        "▾": _turn(triangle, 180),
        "●": _disc(370, 330, 242),
        "★": star,
        "⚓": _anchor(),
        "⚔": _crossed(),
        "⌘": _command(),
        "▣": _join(_box(78, 38, 584, 584, 20), _box(232, 192, 276, 276), holes=[_box(143, 103, 454, 454)]),
        "▩": _hatching(),
        "◇": frame,
        "◈": _join(frame, _polygon((370, 461), (501, 330), (370, 199), (239, 330))),
        "◭": _join(
            _polygon((370, 634), (698, 54), (42, 54)), holes=[_polygon((395, 454), (588, 117), (395, 117))]
        ),
        "☢": _radiation(),
        "⚗": _alembic(),
        "⚙": _gear(),
        "✚": _join(_box(267, 22, 206, 616), _box(62, 227, 616, 206)),
        "✦": _spark(330, 73),
        "✧": _join(_spark(330, 88), holes=[_spark(149, 34)]),
        "✿": _flower(),
        "❦": _heart(),
        "⬟": _polygon(*(_radial(336, 90 - i * 72, y=301) for i in range(5)), rounding=13),
    }
    return {char: (740, path) for char, path in paths.items()}
