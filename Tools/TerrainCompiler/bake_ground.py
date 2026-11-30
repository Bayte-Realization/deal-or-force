"""Bakes the two pictures the ground is drawn with. Offline only; the game never runs this.

  ground_color.jpg   what the ground looks like from above, already graded for the map: NASA Blue
                     Marble Next Generation, July 2004, with the sea and lakes filled from the land
                     around them so no dark rim bleeds into a coast
  ground_light_far.jpg   the light's smaller levels, each lit at its own scale (bake_far below)
  ground_light.jpg   how much light a point of the relief gets (flat ground = 1, stored / 1.6): a key
                     light from the north-west, two fills, sky, valley occlusion and a soft cast
                     shadow, over three sizes of landform; the sea bed is lit the same way, faintly

Sources, in the ignored cache/ folder:
  ETOPO 2022 60 arc-second ice surface, NOAA, public domain (cache/etopo2022)
  Blue Marble Next Generation world.200407.3x21600x10800.jpg, NASA, free to use with credit

Baked light replaces the four to eight height samples a pixel used to take, and the ridges come from
real 16-bit elevation instead of an 8-bit picture. Needs numpy and Pillow.
"""
import argparse
from pathlib import Path

import numpy as np
from PIL import Image

import etopo

Image.MAX_IMAGE_PIXELS = None
ROOT = Path(__file__).resolve().parents[2]
CACHE = Path(__file__).resolve().parent / "cache"
BLUE_MARBLE = CACHE / "bluemarble_july" / "world.200407.3x21600x10800.jpg"
W, H = etopo.WIDTH, etopo.HEIGHT
LIGHT_RANGE = 1.6
METRES = 1852.0


def blur(a, sx, sy):
    """Three box passes: a Gaussian near enough, at a cost that does not grow with its size."""
    def axis(v, s, ax):
        if s < 0.35:
            return v
        size = max(1, int(round(s * 3 * np.sqrt(2 * np.pi) / 4 + 0.5)))
        size += 1 - size % 2
        r = size // 2
        for _ in range(3):
            pad = [(0, 0), (0, 0)]
            pad[ax] = (r + 1, r)
            c = np.cumsum(np.pad(v, pad, "edge"), axis=ax, dtype=np.float64)
            hi = np.take(c, np.arange(size, c.shape[ax]), axis=ax)
            lo = np.take(c, np.arange(0, c.shape[ax] - size), axis=ax)
            v = ((hi - lo) / size).astype(np.float32)
        return v
    return axis(axis(a, sx, 1), sy, 0)


def lambert(e, az, alt, dx, dy, z):
    gx = np.gradient(e, axis=1) / dx * z
    gy = np.gradient(e, axis=0) / dy * z
    a, t = np.radians(az), np.radians(alt)
    lx, ly, lz = np.sin(a) * np.cos(t), -np.cos(a) * np.cos(t), np.sin(t)
    return (-gx * lx - gy * ly + lz) / np.sqrt(gx * gx + gy * gy + 1)


def shift(a, dy, dx):
    h, w = a.shape
    y = np.clip(np.arange(h) + dy, 0, h - 1)
    x = np.clip(np.arange(w) + dx, 0, w - 1)
    y0, x0 = np.floor(y).astype(int), np.floor(x).astype(int)
    y1, x1 = np.minimum(y0 + 1, h - 1), np.minimum(x0 + 1, w - 1)
    fy, fx = (y - y0)[:, None].astype(np.float32), (x - x0)[None, :].astype(np.float32)
    top = a[y0][:, x0] * (1 - fx) + a[y0][:, x1] * fx
    low = a[y1][:, x0] * (1 - fx) + a[y1][:, x1] * fx
    return top * (1 - fy) + low * fy


def light_of(e, lat_rows, cell=METRES, lift=1.0):
    """Baked light for one band of elevation, 1 on flat ground.

    `cell` is the side of a texel in metres and `lift` how many times taller the land is drawn: the
    fine light is baked at one arc-minute with no lift, a level of the far light (bake_far) at its
    own, coarser cell with the lift that keeps its mountains as plain as the fine light's."""
    cosl = np.maximum(np.cos(np.radians(lat_rows)), 0.16)
    dy, dx = cell, (cell * cosl)[:, None].astype(np.float32)
    mid = float(cosl.mean())
    land = np.maximum(e, 0)
    flat = np.sin(np.radians(42))
    out = np.zeros_like(land)
    for s, z, w in ((0.0, 2.0, 0.40), (1.2, 2.6, 0.30), (4.0, 3.6, 0.30)):
        base = blur(land, s / mid, s) if s else land
        z *= lift
        key = lambert(base, 315, 42, dx, dy, z) / flat
        fill = (lambert(base, 270, 42, dx, dy, z) + lambert(base, 0, 42, dx, dy, z)) / (2 * flat)
        sky = lambert(base, 315, 78, dx, dy, z) / np.sin(np.radians(78))
        out += w * (0.62 * np.clip(key, 0, 2) + 0.20 * np.clip(fill, 0, 2) + 0.18 * sky)
    occ = np.zeros_like(land)
    for s, w in ((3, 0.35), (9, 0.40), (24, 0.25)):
        occ += w * np.tanh((land - blur(land, s / mid, s)) / (90 + 26 * s))
    shade = np.zeros_like(land)
    for k in range(1, 18):
        rise = (shift(land, -k * 0.7071, -k * 0.7071 / mid) - land) * 2.4 * lift - k * cell * np.tan(np.radians(30))
        shade = np.maximum(shade, np.clip(rise / (cell * 1.2), 0, 1) * (1 - k / 22))
    shade = blur(shade, 0.8 / mid, 0.8)
    light = np.clip(0.10 + 0.90 * out, 0, 1.5) * (1 - 0.26 * shade) * (1 + 0.16 * occ)
    # Low country gets more of its own relief and the highest less, as a cartographer would draw it.
    rough = np.sqrt(np.maximum(blur(land * land, 14 / mid, 14) - blur(land, 14 / mid, 14) ** 2, 0))
    gain = np.clip((180 / (rough + 40)) ** 0.35, 0.70, 1.45)
    # A plain is a plain: below about fifty metres of relief the light says less and less.
    q = np.clip((rough - 4) / 46, 0, 1)
    gain = gain * (0.30 + 0.70 * q * q * (3 - 2 * q))
    light = 1 + (light - 1) * 1.35 * gain
    light = np.where(light > 1, 1 + 0.42 * np.tanh((light - 1) / 0.42), light)
    # Near the poles a degree of longitude is nothing and the gradients are noise.
    polar = np.clip((np.abs(lat_rows) - 74) / 10, 0, 1)[:, None]
    light = light * (1 - polar * 0.75) + polar * 0.75
    # The sea bed, faint: the shelf edge and the ridges of the ocean floor.
    bed = blur(np.minimum(e, 0), 2.0 / mid, 2.0)
    sea = 1 + (np.clip(lambert(bed, 315, 45, dx, dy, 1.6) / np.sin(np.radians(45)), 0.35, 1.65) - 1) * 0.22
    on_land = blur((e > 0).astype(np.float32), 0.6, 0.6)
    return np.clip(light, 0.34, 1.42) * on_land + sea * (1 - on_land)


BAND, PAD, WRAP = 270, 96, 128


def light_band(top):
    y0, y1 = max(0, top - PAD), min(H, top + BAND + PAD)
    e, _, _ = etopo.window(-180, 180, 90 - y1 / 60, 90 - y0 / 60, workers=2)
    e = np.concatenate([e[:, -WRAP:], e, e[:, :WRAP]], axis=1)
    lat = 90 - (y0 + 0.5 + np.arange(y1 - y0)) / 60
    v = light_of(e, lat)
    # The photograph's own fine contrast - field, forest, city edges - goes into the light, on land only.
    src = Image.open(BLUE_MARBLE)
    rgb = to_linear(np.asarray(src.crop((0, y0, W, y1))).astype(np.float32) / 255)
    lum = rgb @ np.array([0.2126, 0.7152, 0.0722], np.float32)
    lum = np.concatenate([lum[:, -WRAP:], lum, lum[:, :WRAP]], axis=1) + 0.004
    fine = np.clip(lum / blur(lum, 4.0, 4.0), 0.88, 1.12)
    inland = np.clip(blur((e > 0).astype(np.float32), 1.5, 1.5) * 2 - 1, 0, 1)
    v = v * (1 + (fine - 1) * inland * 0.5)
    v = v[top - y0:top - y0 + min(BAND, H - top), WRAP:-WRAP] / LIGHT_RANGE * 255
    rng = np.random.default_rng(top)
    return top, np.clip(v + rng.random(v.shape, dtype=np.float32), 0, 255).astype(np.uint8)


def bake_light(size, quality, workers):
    from concurrent.futures import ProcessPoolExecutor
    out = np.zeros((H, W), np.uint8)
    with ProcessPoolExecutor(workers) as pool:
        for top, v in pool.map(light_band, range(0, H, BAND)):
            out[top:top + v.shape[0]] = v
            print("light", top, flush=True)
    np.save(CACHE / "ground_light_full.npy", out)
    save_light(out, size, quality)


def save_light(out, size, quality):
    image = Image.fromarray(out, "L").resize(size, Image.LANCZOS)
    image.save(ROOT / "game/map_data/ground/ground_light.jpg", quality=quality, optimize=True)


# The far light: the fine light's smaller levels, each lit afresh.
#
# A card draws a picture from far away out of its mipmaps, each the average of the one above. An
# average of a hillshade is grey: the lit and the shaded side of a ridge a few texels wide cancel,
# and from the height a country is looked at from the Alps were a pale smudge and the Caucasus a
# line (docs/RELIEF_VISIBLE_2026_11_30_RU.md). So every level is baked as a relief map of its own
# scale would be drawn: the land averaged to that level's texel first and then lit, with the lift a
# cartographer gives small scales. The game puts these in place of the averages (GroundLightLevels).
FAR_TARGET = 0.150   # the spread of light over the four ranges below, at every level
FAR_BOXES = ((44.5, 48, 6, 15), (27, 31, 80, 90), (41, 44, 40, 48), (-20, -14, -72, -66))
FAR_NAME = "ground_light_far.jpg"
FAR_BAND = 512


def far_layout(width, height):
    """Where each level lies in the one picture they are kept in: [(x, y, w, h)], level 1 first.

    Level 1 on the left, the rest in a column beside it, every origin on a multiple of eight with a
    gutter of eight, so no JPEG block holds two levels. GroundLightLevels.Layout is the same sum."""
    def up(v):
        return (v + 7) // 8 * 8
    boxes, level = [], 1
    w, h = max(1, width >> 1), max(1, height >> 1)
    boxes.append((0, 0, w, h))
    x, y = up(w) + 8, 0
    while w > 1 or h > 1:
        w, h = max(1, w >> 1), max(1, h >> 1)
        boxes.append((x, y, w, h))
        y += up(h) + 8
    return boxes, (x + up(boxes[1][2]) if len(boxes) > 1 else up(boxes[0][2]), max(up(boxes[0][3]), y))


def far_spread(light, lat_rows, lon0, per_degree):
    out = []
    for lat0, lat1, lo0, lo1 in FAR_BOXES:
        rows = (lat_rows >= lat0) & (lat_rows <= lat1)
        x0, x1 = int((lo0 - lon0) * per_degree), int((lo1 - lon0) * per_degree)
        box = light[rows][:, x0:x1]
        if box.size >= 16:
            out.append(float(box.std()))
    return float(np.mean(out)) if out else 0.0


def far_level(land_sea, w, h, lift=None):
    """One level lit at its own scale. Without a lift, the one that reaches FAR_TARGET is found."""
    wrap = min(w, 96)  # the widest blur below reaches about seventy cells
    e = np.concatenate([land_sea[:, -wrap:], land_sea, land_sea[:, :wrap]], axis=1) if w > 1 else land_sea
    lat = 90 - (np.arange(h) + 0.5) * 180 / h
    cell = METRES * W / w

    def lit(by):
        # Bands of latitude with a margin, as the fine light is baked: a whole large level at once
        # is more arrays of its size than a busy machine has memory for.
        out = np.empty((h, w), np.float32)
        for top in range(0, h, FAR_BAND):
            y0, y1 = max(0, top - PAD), min(h, top + FAR_BAND + PAD)
            v = light_of(e[y0:y1], lat[y0:y1], cell, by)
            rows = min(FAR_BAND, h - top)
            out[top:top + rows] = v[top - y0:top - y0 + rows, wrap:-wrap] if w > 1 else v[top - y0:top - y0 + rows]
        return out

    if lift is None:
        lift, low, high = (W / w) ** 0.8, 1.0, 64.0
        for _ in range(7):
            spread = far_spread(lit(lift), lat, -180, w / 360)
            if spread <= 0 or abs(spread - FAR_TARGET) < 0.004:
                break
            if spread < FAR_TARGET:
                low = lift
            else:
                high = lift
            lift = float(np.sqrt(low * high))
    return lit(lift), lift


def bake_far(size, quality):
    width, height = size
    boxes, sheet_size = far_layout(width, height)
    # The land at level 1, averaged from the full surface ten latitude bands at a time.
    w1, h1 = boxes[0][2], boxes[0][3]
    bands = 10
    if H % bands or h1 % bands:
        raise SystemExit("the far light wants a height that divides into ten bands")
    land = np.zeros((h1, w1), np.float32)
    for band in range(bands):
        y0, y1 = band * H // bands, (band + 1) * H // bands
        e, _, _ = etopo.window(-180, 180, 90 - y1 / 60, 90 - y0 / 60)
        land[band * h1 // bands:(band + 1) * h1 // bands] = np.asarray(
            Image.fromarray(e, "F").resize((w1, h1 // bands), Image.BOX))
        print("far land", band, flush=True)
    sheet = np.full((sheet_size[1], sheet_size[0]), round(255 / LIGHT_RANGE), np.uint8)
    # Small levels first: they are quick, and their lifts say what the two large ones need.
    lands = [land]
    for x, y, w, h in boxes[1:]:
        lands.append(np.asarray(Image.fromarray(lands[-1], "F").resize((w, h), Image.BOX)))
    found = {}
    for index in range(len(boxes) - 1, -1, -1):
        x, y, w, h = boxes[index]
        if h < 8:
            light, lift = np.ones((h, w), np.float32), 0.0
        elif index < 2 and len(found) >= 2:
            # Lift grows as a power of the cell: carry the slope of the two levels below up.
            a, b = found[index + 1], found[index + 2]
            light, lift = far_level(lands[index], w, h, lift=a * a / b if b > 0 else a)
        else:
            light, lift = far_level(lands[index], w, h)
        found[index] = lift
        rng = np.random.default_rng(index)
        v = np.clip(light / LIGHT_RANGE * 255 + rng.random(light.shape, dtype=np.float32), 0, 255).astype(np.uint8)
        gy, gx = min(8, sheet.shape[0] - y - h), min(8, sheet.shape[1] - x - w)
        sheet[y:y + h + gy, x:x + w + gx] = np.pad(v, ((0, gy), (0, gx)), "edge")
        lat = 90 - (np.arange(h) + 0.5) * 180 / h
        print("far level %d %dx%d lift %.2f spread %.3f" % (index + 1, w, h, lift, far_spread(light, lat, -180, w / 360)), flush=True)
    Image.fromarray(sheet, "L").save(ROOT / "game/map_data/ground" / FAR_NAME, quality=quality, optimize=True)


def to_linear(c):
    return np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4).astype(np.float32)


def to_srgb(c):
    c = np.clip(c, 0, 1)
    return np.where(c <= 0.0031308, c * 12.92, 1.055 * c ** (1 / 2.4) - 0.055)


def bake_colour(size, quality):
    w, h = size
    src = Image.open(BLUE_MARBLE)
    src.load()
    land = np.zeros((h, w), np.float32)
    colour = np.zeros((h, w, 3), np.float32)
    # Average the land pixels only, strip by strip, so water never mixes into the land's colour.
    strips = 16  # 10800 and 4096 both divide by it, so the picture does not drift from the map
    rows = h // strips
    for s in range(strips):
        y0, y1 = s * H // strips, (s + 1) * H // strips
        rgb = to_linear(np.asarray(src.crop((0, y0, W, y1))).astype(np.float32) / 255)
        e, _, _ = etopo.window(-180, 180, 90 - y1 / 60, 90 - y0 / 60)
        lum = rgb @ np.array([0.2126, 0.7152, 0.0722], np.float32)
        blue = rgb[..., 2] > np.maximum(rgb[..., 0] * 1.25, rgb[..., 1] * 1.02)
        water = (e <= 0) | ((lum < 0.010) & (rgb[..., 2] > rgb[..., 0])) | (blue & (lum < 0.30))
        keep = (~water).astype(np.float32)
        def down(a):
            return np.asarray(Image.fromarray(a, "F").resize((w, rows), Image.BOX))
        k = down(keep)
        land[s * rows:(s + 1) * rows] = k
        for i in range(3):
            colour[s * rows:(s + 1) * rows, :, i] = down(rgb[..., i] * keep)
        print("colour", s, flush=True)
    filled = colour / np.maximum(land, 1e-4)[..., None]
    have = land > 0.25
    result = np.where(have[..., None], filled, 0)
    weight = have.astype(np.float32)
    for s in (1.5, 4, 10, 28, 80):
        k = blur(weight * have, s, s)
        for i in range(3):
            g = blur(np.where(have, filled[..., i], 0).astype(np.float32), s, s) / np.maximum(k, 1e-5)
            result[..., i] = np.where((weight < 0.5) & (k > 1e-3), g, result[..., i])
        weight = np.where(k > 1e-3, 1.0, weight).astype(np.float32)
        have = have  # the source of the fill stays the real land
    mean = np.array([0.06, 0.07, 0.05], np.float32)
    result = np.where(weight[..., None] > 0.5, result, mean)
    lum = (result @ np.array([0.2126, 0.7152, 0.0722], np.float32))[..., None]
    hue = 1 + (result / np.maximum(lum, 1e-4) - 1) * 0.78
    graded = hue * (0.030 + 0.64 * np.power(np.clip(lum, 0, 1), 0.62)) * np.array([1.03, 1.0, 0.94], np.float32)
    Image.fromarray((to_srgb(graded) * 255 + 0.5).astype(np.uint8)).save(
        ROOT / "game/map_data/ground/ground_color.jpg", quality=quality, optimize=True, subsampling=0)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--only", choices=["light", "colour", "far"])
    parser.add_argument("--light-size", default="16200x8100")
    parser.add_argument("--workers", type=int, default=6)
    parser.add_argument("--colour-size", default="8192x4096")
    args = parser.parse_args()
    if args.only in (None, "light"):
        bake_light(tuple(map(int, args.light_size.split("x"))), 90, args.workers)
    if args.only in (None, "light", "far"):
        bake_far(tuple(map(int, args.light_size.split("x"))), 90)
    if args.only in (None, "colour"):
        bake_colour(tuple(map(int, args.colour_size.split("x"))), 90)
    for name in ("ground_light.jpg", FAR_NAME, "ground_color.jpg"):
        path = ROOT / "game/map_data/ground" / name
        if path.exists():
            print(name, path.stat().st_size // 1024, "KB")
