"""Draw the Union State's regime flags: original designs in the colours of its two founders.

python union_flags.py <out folder> [--sheet sheet.png]
Every flag is 1024x512, drawn four times larger and reduced, so its edges are clean.
"""
import math
import os
import sys

from PIL import Image, ImageDraw

W, H, S = 1024, 512, 4
RED, GREEN, BLUE = (200, 22, 30), (0, 122, 61), (0, 57, 166)
WHITE, GOLD, BLACK = (255, 255, 255), (246, 196, 52), (24, 24, 26)
NAVY, CRIMSON, CREAM = (20, 34, 72), (140, 16, 28), (250, 244, 226)


def canvas(colour):
    image = Image.new("RGB", (W * S, H * S), colour)
    return image, ImageDraw.Draw(image)


def rect(d, x0, y0, x1, y1, colour):
    d.rectangle([x0 * S, y0 * S, x1 * S - 1, y1 * S - 1], fill=colour)


def poly(d, points, colour):
    d.polygon([(x * S, y * S) for x, y in points], fill=colour)


def star(d, cx, cy, r, colour, hollow=None):
    pts = []
    for i in range(10):
        a = -math.pi / 2 + i * math.pi / 5
        k = r if i % 2 == 0 else r * 0.382
        pts.append((cx + k * math.cos(a), cy + k * math.sin(a)))
    poly(d, pts, colour)
    if hollow:
        star(d, cx, cy, r * 0.62, hollow)


def two_stars(d, cx, cy, r, colour, gap=1.25, across=False):
    if across:
        star(d, cx - r * gap, cy, r, colour)
        star(d, cx + r * gap, cy, r, colour)
    else:
        star(d, cx, cy - r * gap, r, colour)
        star(d, cx, cy + r * gap, r, colour)


def ring(d, cx, cy, r, width, colour):
    d.ellipse([(cx - r) * S, (cy - r) * S, (cx + r) * S, (cy + r) * S], outline=colour, width=int(width * S))


def disc(d, cx, cy, r, colour):
    d.ellipse([(cx - r) * S, (cy - r) * S, (cx + r) * S, (cy + r) * S], fill=colour)


def lozenges(d, x0, x1, colour, ground):
    """A woven band of plain lozenges down the hoist: the idea of an ornament, nobody's ornament."""
    rect(d, x0, 0, x1, H, ground)
    cx, half, step = (x0 + x1) / 2, (x1 - x0) * 0.36, 64
    for k in range(H // step):
        cy = step * (k + 0.5)
        poly(d, [(cx, cy - 26), (cx + half, cy), (cx, cy + 26), (cx - half, cy)], colour)
        poly(d, [(cx, cy - 12), (cx + half * 0.46, cy), (cx, cy + 12), (cx - half * 0.46, cy)], ground)


def wheat(d, cx, cy, r, colour, side):
    for k in range(9):
        a = math.radians(100 + k * 17) if side < 0 else math.radians(80 - k * 17)
        x, y = cx + r * math.cos(a), cy + r * math.sin(a)
        t = a + (math.pi / 2 if side < 0 else -math.pi / 2)
        ux, uy = math.cos(t), math.sin(t)
        px, py = -uy, ux
        l, w = r * 0.20, r * 0.07
        poly(d, [(x - ux * l, y - uy * l), (x + px * w, y + py * w), (x + ux * l, y + uy * l), (x - px * w, y - py * w)], colour)


def liberalism():
    i, d = canvas(WHITE)
    rect(d, 0, 171, W, 341, BLUE)
    rect(d, 0, 341, W, H, RED)
    lozenges(d, 0, 118, GREEN, WHITE)
    return i


def conservatism():
    i, d = canvas(WHITE)
    rect(d, 0, 171, W, 341, BLUE)
    rect(d, 0, 341, W, H, RED)
    disc(d, 512, 256, 118, NAVY)
    ring(d, 512, 256, 118, 8, GOLD)
    two_stars(d, 512, 256, 42, GOLD, across=True)
    return i


def social_democracy():
    i, d = canvas(RED)
    rect(d, 0, 384, W, 426, WHITE)
    rect(d, 0, 426, W, H, GREEN)
    two_stars(d, 130, 190, 54, GOLD, across=False)
    return i


def socialism():
    i, d = canvas(RED)
    rect(d, 0, 341, W, H, GREEN)
    two_stars(d, 512, 170, 66, GOLD, gap=1.35, across=True)
    return i


def communism():
    i, d = canvas(RED)
    rect(d, 0, 0, 96, H, (0, 120, 200))
    rect(d, 96, 402, W, H, GREEN)
    ring(d, 270, 190, 118, 22, GOLD)
    for k in range(12):
        a = k * math.pi / 6
        x, y = 270 + 126 * math.cos(a), 190 + 126 * math.sin(a)
        ux, uy = math.cos(a), math.sin(a)
        poly(d, [(x - uy * 14 - ux * 6, y + ux * 14 - uy * 6), (x - uy * 10 + ux * 18, y + ux * 10 + uy * 18),
                 (x + uy * 10 + ux * 18, y - ux * 10 + uy * 18), (x + uy * 14 - ux * 6, y - ux * 14 - uy * 6)], GOLD)
    star(d, 270, 194, 84, GOLD)
    return i


def nationalism():
    i, d = canvas(BLACK)
    rect(d, 0, 171, W, 341, GOLD)
    rect(d, 0, 341, W, H, WHITE)
    poly(d, [(0, 0), (300, 256), (0, H)], RED)
    two_stars(d, 92, 256, 44, GOLD)
    return i


def fascism():
    i, d = canvas(BLACK)
    rect(d, 0, 156, W, 356, WHITE)
    rect(d, 0, 176, W, 336, CRIMSON)
    poly(d, [(512, 96), (700, 256), (512, 416), (324, 256)], BLACK)
    poly(d, [(512, 124), (668, 256), (512, 388), (356, 256)], GOLD)
    poly(d, [(512, 148), (640, 256), (512, 364), (384, 256)], BLACK)
    two_stars(d, 512, 256, 34, GOLD, across=False)
    return i


def crown(d, cx, cy, w, colour):
    h = w * 0.62
    pts = [(cx - w / 2, cy + h / 2), (cx - w / 2 - w * 0.06, cy - h * 0.22), (cx - w * 0.26, cy + h * 0.06), (cx, cy - h * 0.5),
           (cx + w * 0.26, cy + h * 0.06), (cx + w / 2 + w * 0.06, cy - h * 0.22), (cx + w / 2, cy + h / 2)]
    poly(d, pts, colour)
    rect(d, cx - w / 2, cy + h * 0.56, cx + w / 2, cy + h * 0.72, colour)
    for x, y in ((cx - w / 2 - w * 0.06, cy - h * 0.28), (cx, cy - h * 0.58), (cx + w / 2 + w * 0.06, cy - h * 0.28)):
        disc(d, x, y, w * 0.055, colour)


def absolute_monarchy():
    i, d = canvas(BLACK)
    rect(d, 0, 171, W, 341, GOLD)
    rect(d, 0, 341, W, H, WHITE)
    disc(d, 512, 256, 150, CRIMSON)
    ring(d, 512, 256, 150, 10, WHITE)
    crown(d, 512, 248, 150, GOLD)
    return i


def traditionalism():
    i, d = canvas(WHITE)
    poly(d, [(0, 0), (84, 0), (W, 470), (W, H), (940, H), (0, 42)], BLUE)
    poly(d, [(W, 0), (940, 0), (0, 470), (0, H), (84, H), (W, 42)], BLUE)
    rect(d, 0, 0, 330, 200, RED)
    two_stars(d, 165, 100, 46, GOLD, across=True)
    return i


def theocracy():
    i, d = canvas(CREAM)
    rect(d, 0, 0, W, 54, RED)
    rect(d, 0, 458, W, H, GREEN)
    c = (186, 132, 24)
    rect(d, 494, 104, 530, 408, c)
    rect(d, 402, 182, 622, 218, c)
    rect(d, 452, 128, 572, 152, c)
    poly(d, [(440, 296), (440, 326), (584, 372), (584, 342)], c)
    return i


def libertarianism():
    i, d = canvas(NAVY)
    poly(d, [(0, 0), (W, 0), (0, H)], GOLD)
    poly(d, [(W, 0), (W, 56), (112, H), (0, H), (0, 456), (912, 0)], WHITE)
    two_stars(d, 800, 372, 48, GOLD, across=True)
    return i


def technocratic_rule():
    i, d = canvas(NAVY)
    rect(d, 0, 0, W, 22, RED)
    rect(d, 0, 490, W, H, GREEN)
    for k in range(3):
        layer = Image.new("RGBA", (W * S, H * S), (0, 0, 0, 0))
        e = ImageDraw.Draw(layer)
        e.ellipse([(512 - 190) * S, (256 - 66) * S, (512 + 190) * S, (256 + 66) * S], outline=WHITE + (255,), width=9 * S)
        layer = layer.rotate(60 * k, center=(512 * S, 256 * S), resample=Image.BICUBIC)
        i.paste(layer, (0, 0), layer)
    d = ImageDraw.Draw(i)
    disc(d, 512, 256, 52, NAVY)
    star(d, 512, 258, 50, GOLD)
    return i


def agrarianism():
    i, d = canvas(GREEN)
    rect(d, 0, 0, W, 62, RED)
    rect(d, 0, 62, W, 78, WHITE)
    for side in (-1, 1):
        wheat(d, 512, 296, 140, GOLD, side)
    two_stars(d, 512, 290, 44, GOLD, across=True)
    return i


FLAGS = [liberalism, conservatism, social_democracy, socialism, communism, nationalism, fascism,
         absolute_monarchy, traditionalism, theocracy, libertarianism, technocratic_rule, agrarianism]


def main():
    out = sys.argv[1]
    os.makedirs(out, exist_ok=True)
    made = []
    for draw in FLAGS:
        image = draw().resize((W, H), Image.LANCZOS)
        path = os.path.join(out, f"flag_formable_union_state_{draw.__name__}.png")
        image.save(path, optimize=True)
        made.append((draw.__name__, image))
        print(os.path.basename(path), os.path.getsize(path) // 1024, "kB")
    if "--sheet" in sys.argv:
        sheet = Image.new("RGB", (4 * 330, 4 * 200), (40, 40, 40))
        for k, (name, image) in enumerate(made):
            sheet.paste(image.resize((310, 155), Image.LANCZOS), ((k % 4) * 330 + 10, (k // 4) * 200 + 10))
            ImageDraw.Draw(sheet).text(((k % 4) * 330 + 12, (k // 4) * 200 + 170), name, fill=(220, 220, 220))
        sheet.save(sys.argv[sys.argv.index("--sheet") + 1])


if __name__ == "__main__":
    main()
