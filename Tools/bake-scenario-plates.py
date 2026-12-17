"""Print the four scenario maps from the game's opening-day geography.

Run from the repo root with Python, Pillow and NumPy. SimBench supplies the actual
province raster and ownership, including generated scenarios and unclaimed land.
No screenshots, fonts, external map tiles or names are baked into the images.

  python Tools/bake-scenario-plates.py --bench Tools/SimBench/bin/Release/net10.0/SimBench.dll
  python Tools/bake-scenario-plates.py --sources DIR --out DIR --years 1619 1854

The second form reuses DIR/<year>.gz from a previous --bench run with --sources DIR.
Without --out the images go into game/scenarios/<year>. Temporary data stays outside
the Godot project. The lower part of the preview is reserved for Godot's live title.
"""
import argparse
import gzip
import json
import math
import os
from pathlib import Path
import subprocess
import tempfile

import numpy as np
from PIL import Image, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parents[1]
GAME = ROOT / "game"
MAP = GAME / "map_data"
Image.MAX_IMAGE_PIXELS = 160_000_000  # The campaign's relief is 16,200 by 8,100.

# Centre, field width and orientation in degrees. Ink, shallows, paper, warm
# metal, compass location. Each view belongs to a theatre in its own scenario.
PLATES = {
    "1619": ((10, 47, 49, -3), "173f44", "508987", "f7d693", "f1be67", (.105, .365)),
    "1854": ((82, 23.8, 68, -6), "142f47", "457486", "e9c69d", "f5cd85", (.255, .665)),
    "1986": ((35, 51, 93, -3), "112b46", "366b87", "e9ddb7", "f6d794", (.074, .37)),
    "2024": ((128, 38.5, 58, 3), "081e35", "1c6380", "dbded2", "ffe3ac", (.87, .36)),
}


def rgb(value):
    return np.array(tuple(bytes.fromhex(value.lstrip("#")[:6])), dtype=np.float32)


def mix(a, b, weight):
    return a + (b - a) * weight[..., None]


def blur(field, radius):
    mask = Image.fromarray(np.clip(field * 255, 0, 255).astype(np.uint8))
    return np.asarray(mask.filter(ImageFilter.GaussianBlur(radius)), np.float32) / 255


def sample(layer, u, v):
    """Interpolate continuous relief only. Political indices are always discrete."""
    h, w = layer.shape
    x, y = u * w - .5, v * h - .5
    i, j = np.floor(x).astype(np.int32), np.floor(y).astype(np.int32)
    a, b = x - i.astype(np.float32), y - j.astype(np.float32)
    i0, i1 = i % w, (i + 1) % w
    j0, j1 = np.clip(j, 0, h - 1), np.clip(j + 1, 0, h - 1)
    return ((1 - b) * ((1 - a) * layer[j0, i0] + a * layer[j0, i1]) +
            b * ((1 - a) * layer[j1, i0] + a * layer[j1, i1]))


class Projection:
    """Oblique stereographic chart. The same transform places the cities and graticule."""
    def __init__(self, view, size):
        lon, lat, span, angle = map(math.radians, view)
        self.lon = lon
        self.sn, self.cs = math.sin(lat), math.cos(lat)
        self.sa, self.ca = math.sin(angle), math.cos(angle)
        w, h = size
        self.cx, self.cy, self.scale = w * .5, h * .49, w / (4 * math.tan(span / 4))

    def grid(self, x, y):
        dx, dy = (x - self.cx) / self.scale, (self.cy - y) / self.scale
        east, north = dx * self.ca - dy * self.sa, dy * self.ca + dx * self.sa
        q = (east * east + north * north) * .25
        lon = self.lon + np.arctan2(east, (1 - q) * self.cs - north * self.sn)
        lat = np.arcsin(np.clip(((1 - q) * self.sn + north * self.cs) / (1 + q), -1, 1))
        return (lon / (2 * np.pi) + .5) % 1, .5 - lat / np.pi

    def point(self, lon, lat):
        d, p = math.radians(lon) - self.lon, math.radians(lat)
        e, n, z = math.cos(p) * math.sin(d), math.sin(p), math.cos(p) * math.cos(d)
        k = self.scale * 2 / max(1e-8, 1 + self.cs * z + self.sn * n)
        north = self.cs * n - self.sn * z
        return self.cx + k * (self.ca * e + self.sa * north), self.cy + k * (self.sa * e - self.ca * north)


def load_layers():
    def channel(path, colour="L"):
        with Image.open(path) as raw:
            return np.asarray(raw.convert(colour))
    return dict(light=channel(MAP / "ground/ground_light.jpg"),
                ground=channel(MAP / "ground/ground_color.jpg"),
                height=channel(MAP / "heightmap.png"),
                depth=channel(MAP / "bathymetry.png"),
                rivers=channel(MAP / "rivers.png"),
                lakes=channel(MAP / "lakes.png"),
                lights=channel(GAME / "gfx/interface/brand/menu_globe_lights.png"))


def read_world(path, year):
    with gzip.open(path) as file:
        info = json.loads(file.readline())
        owners = np.frombuffer(file.read(), dtype="<u2").reshape(info["height"], info["width"])
    if info["scenario"] != year:
        raise ValueError(f"{path} belongs to {info['scenario']}, expected {year}")
    return info["countries"], owners


def inks(year, countries, paper):
    # Preserve the country's hue, but print it on the stock of its era.
    table = np.full((65536, 3), (153, 143, 111), dtype=np.float32)
    for country in countries:
        base = rgb(country["colour"])
        lightness = np.dot(base, np.array([.24, .65, .11], np.float32))
        amount = {"1619": .37, "1854": .26, "1986": .17, "2024": .09}[year]
        pigment = base * .9 + (153 - lightness) * .34 + 13
        table[country["id"]] = pigment * (1 - amount) + paper * amount
    return table


def render(year, source, layers, size):
    countries, globe = source
    view, deep, shoal, stock, gold, pivot = PLATES[year]
    deep, shoal, paper, brass = map(rgb, (deep, shoal, stock, gold))
    w, h = size
    projection = Projection(view, size)
    y, x = np.indices((h, w), dtype=np.float32)
    u, v = projection.grid(x + .5, y + .5)
    owners = globe[(v * globe.shape[0]).astype(int), (u * globe.shape[1]).astype(int)]
    land = (owners > 0) & (sample(layers["lakes"], u, v) < 70)
    wet = ~land
    sea_depth = sample(layers["depth"], u, v) / 255
    ground = sample(layers["ground"], u, v)
    light = sample(layers["light"], u, v)
    height = sample(layers["height"], u, v) / 255
    river = np.clip(sample(layers["rivers"], u, v) / 145, 0, 1)

    # The engraved hatching follows the highlands. The broad relief layer and
    # the full-resolution slopes light different spatial scales.
    rng = np.random.default_rng(int(year))
    grain = rng.standard_normal((h, w), dtype=np.float32)
    pigment = np.zeros_like(height)
    for period, amount in [(6, 1.7), (29, 3.5), (95, 4.5)]:
        patch = rng.integers(0, 255, (h // period + 1, w // period + 1), dtype=np.uint8)
        pigment += (np.asarray(Image.fromarray(patch).resize(size, Image.Resampling.BICUBIC), np.float32) / 128 - 1) * amount
    relief = blur(height, 1.8)
    dx, dy = np.gradient(relief, axis=1), np.gradient(relief, axis=0)
    hill = np.clip((light - 157) / 47 + 6.5 * (dx + dy), -.93, 1.2)
    hatch = np.clip(np.sin(1.33 * x + 1.75 * y + relief * 38 + pigment * .28) - .18, 0, 1)
    shade = .98 + (ground - 95) * .0017 + hill * .59
    shade -= (np.maximum(-hill, 0) + height * .38) * hatch * .27
    base = inks(year, countries, paper)[owners]
    snow = np.clip((ground - 166) / 83, 0, .74)
    plate = mix(base, rgb("f5efe0"), snow) * shade[..., None]
    if year == "2024":
        plate = plate * np.array([.61, .57, .69], np.float32) + rgb("071827")
    plate = mix(plate, deep * .65, river ** 1.4 * .42)

    # Tidal lines recede from the game's coastline. Vary their separation on
    # the continental shelf instead of outlining each island with a uniform glow.
    shore = blur(land, 1.4)
    near, far = blur(land, 7), blur(land, 24)
    water = mix(deep, shoal, np.clip(.55 * sea_depth ** 3 + far * .65 + near * .33, 0, 1))
    ripple = np.maximum(0, np.cos(64 * near + 30 * far + sea_depth * 6)) ** 6
    water += (np.minimum(near * 16, 1) * ripple * 22 + near * 21)[..., None]
    water += (3 * np.sin(y * 1.67 + np.sin(x * .046)) + pigment)[..., None]
    picture = np.where(land[..., None], plate, water)

    # A two-colour keyline: old dark ink on the border, light dry brush just inside.
    border = np.zeros_like(land)
    for axis in (0, 1):
        other = np.roll(owners, -1, axis)
        border |= (owners != other) & land & np.roll(land, -1, axis)
    border[-1, :] = border[:, -1] = False
    b = blur(border, .64)
    halo = np.clip(blur(border, 2.4) * 2.4 - b, 0, .5) * land
    picture = mix(picture, paper * 1.11, halo * .58)
    picture = mix(picture, rgb("1b2022"), np.clip(b * 1.85, 0, .92))
    picture = mix(picture, paper * 1.08, np.clip((1 - shore) * land * 2.4, 0, .78))
    picture = mix(picture, deep * .35, np.clip(shore * wet * 2.7, 0, .88))

    # A sparse graticule, and rhumb lines on the two older charts.
    spacing = 5 if year in ("1619", "1854") else 10
    angular_px = projection.scale * np.pi / 180
    meridian = abs((u * 360 + spacing / 2) % spacing - spacing / 2) * np.sin(v * np.pi)
    parallel = abs((v * 180 + spacing / 2) % spacing - spacing / 2)
    rule = np.clip(1.1 - np.minimum(meridian, parallel) * angular_px, 0, 1)
    picture = mix(picture, deep * .28, rule * land * .19)
    picture = mix(picture, brass, rule * wet * .22)
    if year in ("1619", "1854"):
        xx, yy = x - w * pivot[0], y - h * pivot[1]
        rho = np.hypot(xx, yy)
        spoke = abs(np.sin(np.arctan2(yy, xx) * 16)) * rho / 16
        picture = mix(picture, brass, np.clip(1.25 - spoke, 0, 1) * (.08 + .25 * wet))
    if year == "2024":
        lights = np.clip(sample(layers["lights"], u, v) / 92, 0, 1) * land
        sparks = lights * np.clip(.29 + grain * .51, 0, 1)
        picture += (sparks + blur(lights, 4) * .16)[..., None] * brass

    radial = ((x / w - .5) * 1.65) ** 2 + ((y / h - .44) * .98) ** 2
    picture *= (1.055 - radial * .29)[..., None]
    picture += (grain * (5.0 if year in ("1619", "1854") else 3.2) + pigment * .65)[..., None]
    image = Image.fromarray(np.clip(picture, 0, 255).astype(np.uint8))
    decorate(image, projection, year, countries, brass, pivot)
    return image


def decorate(image, projection, year, countries, brass, pivot):
    """A changing instrument in the margins, drawn at twice print resolution."""
    w, h = image.size
    sheet = Image.new("RGBA", (w * 2, h * 2))
    pen = ImageDraw.Draw(sheet)
    gold = tuple(int(c) for c in brass)
    dark = (19, 30, 34)
    size = 1 if w > 1000 else .7
    def circle(x, y, r, colour, weight=1, filled=False):
        box = (2 * (x-r), 2 * (y-r), 2 * (x+r), 2 * (y+r))
        pen.ellipse(box, fill=colour if filled else None, outline=colour, width=weight)

    # Cartographic point marks, positioned by the scenario's own capitals.
    marked = []
    for country in sorted(countries, key=lambda a: -a["population"]):
        x, y = projection.point(country["lon"], country["lat"])
        if len(marked) >= 38:
            break
        if not 8 < x < w - 8 or not 8 < y < h - 8:
            continue
        if any(math.hypot(x-a, y-b) < 30 * size for a, b in marked):
            continue
        marked.append((x, y))
        circle(x, y, 4.4 * size, dark + (220,), filled=True)
        circle(x, y, 3.4 * size, gold + (255,), 2)
        circle(x, y, 1.35 * size, (255, 241, 195, 255), filled=True)

    cx, cy = pivot[0] * w, pivot[1] * h
    radius = h * .154
    def p(turn, r):
        phi = turn * math.tau
        return 2 * (cx + math.sin(phi) * radius * r), 2 * (cy - math.cos(phi) * radius * r)
    def line(a, b, alpha=200, weight=2):
        pen.line((a, b), gold + (alpha,), width=weight)
    def ring(r, alpha=195, weight=2):
        circle(cx, cy, r*radius, gold + (alpha,), weight)

    circle(cx, cy, radius * .9, dark + (104,), filled=True)
    for r in (.79, .84, .89, .93):
        ring(r, 195, 2 if r == .89 else 1)
    for i in range(120):
        line(p(i/120, .79 if i%5 == 0 else .84), p(i/120, .89), 220, 2 if i%5 == 0 else 1)
    if year in ("1619", "1854"):
        ring(.64, 190, 2)
        for i in range(16):
            tip = p(i/16, .63 if i%2 else (.83 if i%4 else 1.22))
            for side, colour in ((-1, dark), (1, gold)):
                pen.polygon((p(0, 0), tip, p((i+side*.49)/16, .238)), colour + (242,), gold + (240,), 1)
        if year == "1619":
            # Stylised north lily of a hand-engraved wind rose.
            for side in (-1, 1):
                points = [(0,-1.05), (.15,-1.19), (.17,-1.31), (.10,-1.32), (.05,-1.25), (.06,-1.20), (0,-1.12)]
                pen.line([(2*(cx+side*radius*a),2*(cy+radius*b)) for a,b in points], gold+(235,), 3)
            pen.polygon((p(0,1.08),p(.006,1.30),p(0,1.48),p(-.006,1.30)),gold+(245,))
        else:
            # Cast-iron wheel, with a square tooth on each spoke.
            ring(.97, 234, 4)
            for i in range(16):
                line(p(i/16, .65), p(i/16, .8), 242, 6)
                pen.polygon([p((i+s)/16, r) for s, r in
                             ((-.24, .96), (-.18, 1.075), (.18, 1.075), (.24, .96))], gold+(235,))
    elif year == "2024":
        # An armillary form with orbit marks in place of the earlier radar sweep.
        for i in range(3):
            def orbital_point(step):
                t = step * math.tau / 96
                a = math.sin(t) * .47 * radius
                b = math.cos(t) * 1.34 * radius
                tilt = math.pi * (i + .5) / 3
                return (2 * (cx + math.cos(tilt) * a + math.sin(tilt) * b),
                        2 * (cy - math.sin(tilt) * a + math.cos(tilt) * b))
            pen.line([orbital_point(step) for step in range(97)], gold+(238,), 3)
            px, py = orbital_point(3 if i % 2 == 0 else 51)
            circle(px/2, py/2, radius * .072, gold+(255,), filled=True)
    else:
        for r in (.27,.52,.7,1.17):
            ring(r, 156, 2)
        for i in range(4):
            line(p(i/4,.11),p(i/4,1.30),190,2)
        for i in range(12):
            line(p(i/12,.57),p(i/12,.7),200)
        for a,b in ((.09,.49),(.61,.71),(.8,.33)):
            px,py=p(a,b)
            circle(px/2, py/2, 2.7*size, gold+(255,), filled=True)
        line(p(0,0),p(.09,1.01),220,3)
    circle(cx,cy,radius*.14,dark+(238,),filled=True)
    ring(.143,255,3)
    circle(cx,cy,radius*.061,gold+(255,),filled=True)
    sheet = sheet.resize(image.size, Image.Resampling.LANCZOS)
    image.paste(sheet, mask=sheet.getchannel("A"))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bench", type=Path, help="path to SimBench.dll")
    parser.add_argument("--sources", type=Path, help="cache directory for the four .gz rasters")
    parser.add_argument("--out", type=Path, default=GAME / "scenarios")
    parser.add_argument("--years", nargs="+", choices=PLATES, default=list(PLATES))
    args = parser.parse_args()
    if not (args.bench or args.sources):
        parser.error("Provide a built --bench or an existing --sources directory")
    with tempfile.TemporaryDirectory() as temp:
        cache = (args.sources or Path(temp)).resolve()
        cache.mkdir(parents=True, exist_ok=True)
        if args.bench:
            for year in args.years:
                subprocess.run(["dotnet", str(args.bench.resolve()), "1", "42", "--scenario", year,
                                "--map-pack", "world_standard", "--scenario-plate", str(cache / f"{year}.gz")],
                               cwd=ROOT, env=dict(os.environ, DOF_CORE_DIR=str(ROOT)), check=True)
        layers = load_layers()
        for year in args.years:
            world = read_world(cache / f"{year}.gz", year)
            folder = args.out / year
            folder.mkdir(parents=True, exist_ok=True)
            for file, target in (("preview.jpg", (1550, 470)), ("thumbnail.jpg", (700, 250))):
                image = render(year, world, layers, target)
                image.save(folder / file, quality=94, subsampling=0, optimize=True)
                print(year, file, target, flush=True)


if __name__ == "__main__":
    main()
