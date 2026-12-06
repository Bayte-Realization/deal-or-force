"""Draw own flags for six formables whose flag was one founder's flag.

python formable_flags.py <out folder> [sheet.png]
Each flag is 768x512 (3:2), drawn four times larger and reduced so its edges are clean.
Original designs in the founders' colours; none of them is any country's flag.
"""
import math
import os
import sys

from PIL import Image, ImageDraw

W, H, S = 768, 512, 4
WHITE = (255, 255, 255)


def canvas(colour):
    image = Image.new("RGB", (W * S, H * S), colour)
    return image, ImageDraw.Draw(image)


def rect(d, x0, y0, x1, y1, colour):
    d.rectangle([x0 * S, y0 * S, x1 * S - 1, y1 * S - 1], fill=colour)


def poly(d, points, colour):
    d.polygon([(x * S, y * S) for x, y in points], fill=colour)


def star(d, cx, cy, r, colour, points=5, inner=0.382, turn=0.0):
    pts = []
    for i in range(points * 2):
        a = -math.pi / 2 + turn + i * math.pi / points
        k = r if i % 2 == 0 else r * inner
        pts.append((cx + k * math.cos(a), cy + k * math.sin(a)))
    poly(d, pts, colour)


def disc(d, cx, cy, r, colour):
    d.ellipse([(cx - r) * S, (cy - r) * S, (cx + r) * S, (cy + r) * S], fill=colour)


def ring(d, cx, cy, r, width, colour):
    d.ellipse([(cx - r) * S, (cy - r) * S, (cx + r) * S, (cy + r) * S], outline=colour, width=int(width * S))


def band(d, x0, y0, x1, y1, half, colour):
    """A straight band of half-width `half` from (x0, y0) to (x1, y1), its ends past the edges."""
    dx, dy = x1 - x0, y1 - y0
    n = math.hypot(dx, dy)
    nx, ny = -dy / n * half, dx / n * half
    ex, ey = dx / n * 200, dy / n * 200
    poly(d, [(x0 - ex + nx, y0 - ey + ny), (x1 + ex + nx, y1 + ey + ny),
             (x1 + ex - nx, y1 + ey - ny), (x0 - ex - nx, y0 - ey - ny)], colour)


def finish(image):
    return image.resize((W, H), Image.LANCZOS)


def australasia():
    """A green hoist fimbriated gold with a large white star, the Cross on navy in the fly."""
    navy, green, gold = (1, 33, 105), (0, 122, 61), (255, 200, 30)
    im, d = canvas(navy)
    rect(d, 0, 0, 236, H, gold)
    rect(d, 0, 0, 220, H, green)
    star(d, 110, H / 2, 66, WHITE, points=7, inner=0.45)
    for x, y, r in ((520, 84, 34), (430, 214, 34), (608, 190, 34), (520, 400, 38), (566, 286, 18)):
        star(d, x, y, r, WHITE, points=7, inner=0.45)
    return finish(im)


def maphilindo():
    """Red over white parted by a blue line, a blue disc on the line at the hoist with a fourteen-pointed gold star."""
    red, blue, gold = (206, 17, 38), (0, 56, 168), (252, 209, 22)
    im, d = canvas(WHITE)
    rect(d, 0, 0, W, H // 2, red)
    rect(d, 0, H / 2 - 22, W, H / 2 + 22, blue)
    disc(d, 200, H / 2, 132, blue)
    star(d, 200, H / 2, 104, gold, points=14, inner=0.5)
    return finish(im)


def greater_india():
    """Saffron, a green band at the hoist, a white disc ringed in navy with six navy stars around a hub."""
    saffron, green, navy = (255, 153, 51), (4, 106, 56), (0, 0, 128)
    im, d = canvas(saffron)
    rect(d, 0, 0, 192, H, green)
    cx, cy = 480, H / 2
    disc(d, cx, cy, 150, WHITE)
    ring(d, cx, cy, 120, 14, navy)
    disc(d, cx, cy, 24, navy)
    for i in range(6):
        a = -math.pi / 2 + i * math.pi / 3
        star(d, cx + 72 * math.cos(a), cy + 72 * math.sin(a), 22, navy)
    return finish(im)


def bay_of_bengal_union():
    """Green land over a blue bay, a saffron sun rising between them, five white stars in an arc above it."""
    green, blue, saffron = (0, 106, 78), (16, 52, 120), (255, 153, 51)
    im, d = canvas(green)
    horizon = 330
    disc(d, W / 2, horizon, 118, saffron)
    rect(d, 0, horizon, W, H, blue)
    for k, y in enumerate((horizon + 4, horizon + 62, horizon + 120)):
        pts = []
        for x in range(-20, W + 21, 4):
            pts.append((x * S, (y + 9 * math.sin(x / 38.0 + k)) * S))
        d.line(pts, fill=WHITE, width=int((12 - 3 * k) * S))
    for i in range(5):
        a = math.pi + (i + 1) * math.pi / 6
        star(d, W / 2 + 190 * math.cos(a), horizon + 190 * math.sin(a) + 10, 22, WHITE)
    return finish(im)


def british_isles():
    """Quarterly green and navy, a red cross fimbriated white over all."""
    navy, red, green = (1, 33, 105), (200, 16, 46), (22, 140, 88)
    im, d = canvas(navy)
    cx, cy, f, r = W / 2, H / 2, 26, 30
    rect(d, 0, 0, cx, cy, green)
    rect(d, cx, cy, W, H, green)
    rect(d, cx - f - r, 0, cx + f + r, H, WHITE)
    rect(d, 0, cy - f - r, W, cy + f + r, WHITE)
    rect(d, cx - r, 0, cx + r, H, red)
    rect(d, 0, cy - r, W, cy + r, red)
    return finish(im)


def panama_reunited():
    """The mainland's yellow, blue and red, with the isthmus's two stars on a white canton."""
    yellow, blue, red = (252, 209, 22), (0, 56, 147), (206, 17, 38)
    isthmus_blue = (0, 82, 147)
    im, d = canvas(yellow)
    rect(d, 0, H // 2, W, H * 3 // 4, blue)
    rect(d, 0, H * 3 // 4, W, H, red)
    rect(d, 0, 0, 256, 256, WHITE)
    star(d, 82, 80, 44, isthmus_blue)
    star(d, 174, 176, 44, red)
    return finish(im)


FLAGS = {
    "flag_formable_australasia": australasia,
    "flag_formable_maphilindo": maphilindo,
    "flag_formable_greater_india": greater_india,
    "flag_formable_bay_of_bengal_union": bay_of_bengal_union,
    "flag_formable_british_isles": british_isles,
    "flag_formable_panama_reunited": panama_reunited,
}


def main():
    out = sys.argv[1]
    os.makedirs(out, exist_ok=True)
    drawn = []
    for name, draw in FLAGS.items():
        image = draw()
        image.save(os.path.join(out, name + ".png"), optimize=True)
        drawn.append((name, image))
    if len(sys.argv) > 2:
        tw, th = 300, 200
        sheet = Image.new("RGB", (tw * 3, (th + 20) * 2), (60, 60, 60))
        sd = ImageDraw.Draw(sheet)
        for i, (name, image) in enumerate(drawn):
            x, y = (i % 3) * tw, (i // 3) * (th + 20)
            sheet.paste(image.resize((tw - 10, th - 10 * 2 // 3 - 4)), (x + 5, y + 5))
            sd.text((x + 5, y + th + 2), name.replace("flag_formable_", ""), fill=WHITE)
        sheet.save(sys.argv[2])


if __name__ == "__main__":
    main()
