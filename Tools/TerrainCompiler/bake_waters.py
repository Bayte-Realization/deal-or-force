"""Bakes the rivers and lake shores the map is DRAWN with. Offline only; the game never runs this.

  game/gfx/water/river_courses.bin.gz   smooth centrelines, with a rank each (0 is the Amazon)
  game/gfx/water/lake_shores.png        signed distance to the nearest lake shore, 128 = the shore,
                                        16 steps a texel, the layout HydrologySurfaceData builds

Picture only. Crossings, navigability and supply go on reading game/map_data/rivers.png, lakes.png
and hydrography/lakes.json, which this never touches, so the world plays exactly as before.

Sources, in the ignored cache/ folder: Natural Earth 1:10m rivers and lakes with the European
supplement, public domain.
"""
import gzip
import struct
import zipfile
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw

Image.MAX_IMAGE_PIXELS = None
ROOT = Path(__file__).resolve().parents[2]
CACHE = Path(__file__).resolve().parent / "cache"
OUT = ROOT / "game/gfx/water"
W, H = 5760, 2880
TEXEL = 360 / W


def layer(folder, name):
    z = zipfile.ZipFile(CACHE / folder / f"{name}.zip")
    shp = z.read(next(n for n in z.namelist() if n.endswith(".shp")))
    dbf = z.read(next(n for n in z.namelist() if n.endswith(".dbf")))
    count = struct.unpack("<I", dbf[4:8])[0]
    head, size = struct.unpack("<HH", dbf[8:12])
    fields, o, at = {}, 32, 1
    while dbf[o] != 0x0D:
        fields[dbf[o:o + 11].split(b"\0")[0].decode().lower()] = (at, dbf[o + 16])
        at += dbf[o + 16]
        o += 32
    rows = [{k: dbf[head + i * size + a:head + i * size + a + n].decode("utf8", "replace").strip()
             for k, (a, n) in fields.items()} for i in range(count)]
    shapes, o = [], 100
    while o < len(shp):
        length = struct.unpack(">I", shp[o + 4:o + 8])[0] * 2
        rec = shp[o + 8:o + 8 + length]
        kind = struct.unpack("<I", rec[:4])[0]
        parts = []
        if kind in (3, 5, 13, 15):
            nparts, npoints = struct.unpack("<II", rec[36:44])
            starts = list(struct.unpack(f"<{nparts}I", rec[44:44 + 4 * nparts])) + [npoints]
            pts = np.frombuffer(rec, "<f8", npoints * 2, 44 + 4 * nparts).reshape(-1, 2)
            parts = [pts[a:b] for a, b in zip(starts, starts[1:])]
        shapes.append(parts)
        o += 8 + length
    return rows, shapes


def smooth(line, sigma=0.5, step=0.2):
    """Resampled to a fifth of a texel and low-passed, ends kept: bends a texel can hold, no finer."""
    d = np.hypot(np.diff(line[:, 0]), np.diff(line[:, 1])) / TEXEL
    s = np.concatenate([[0], np.cumsum(d)])
    if s[-1] < 0.4:
        return line[[0, -1]]
    n = max(3, int(s[-1] / step) + 1)
    at = np.linspace(0, s[-1], n)
    p = np.stack([np.interp(at, s, line[:, 0]), np.interp(at, s, line[:, 1])], 1)
    r = int(3 * sigma / step) + 1
    k = np.exp(-0.5 * (np.arange(-r, r + 1) * step / sigma) ** 2)
    k /= k.sum()
    # Reflected about each end, so the end itself does not move and joints stay joined.
    head = 2 * p[0] - p[1:r + 1][::-1] if n > r else np.repeat(p[:1], r, 0)
    tail = 2 * p[-1] - p[-r - 1:-1][::-1] if n > r else np.repeat(p[-1:], r, 0)
    if len(head) < r:
        head = np.repeat(p[:1], r, 0)
    if len(tail) < r:
        tail = np.repeat(p[-1:], r, 0)
    q = np.concatenate([head, p, tail])
    out = np.stack([np.convolve(q[:, i], k, "valid") for i in (0, 1)], 1)
    out[0], out[-1] = p[0], p[-1]
    return out


def simplify(p, tolerance):
    keep = np.zeros(len(p), bool)
    keep[[0, -1]] = True
    stack = [(0, len(p) - 1)]
    while stack:
        a, b = stack.pop()
        if b - a < 2:
            continue
        v = p[b] - p[a]
        w = p[a + 1:b] - p[a]
        n = np.hypot(*v)
        dist = np.abs(v[0] * w[:, 1] - v[1] * w[:, 0]) / n if n > 1e-12 else np.hypot(w[:, 0], w[:, 1])
        i = int(np.argmax(dist))
        if dist[i] > tolerance:
            keep[a + 1 + i] = True
            stack += [(a, a + 1 + i), (a + 1 + i, b)]
    return p[keep]


def rivers():
    features = []
    for folder, name, offset in (("ne10_rivers", "ne_10m_rivers_lake_centerlines", 0),
                                 ("ne10_rivers_europe", "ne_10m_rivers_europe", 0)):
        rows, shapes = layer(folder, name)
        for row, parts in zip(rows, shapes):
            rank = int(float(row.get("scalerank") or 9))
            if rank > 10:
                continue
            for part in parts:
                if len(part) < 2:
                    continue
                line = simplify(smooth(np.array(part)), 0.02 * TEXEL)
                features.append((min(rank, 9), line.astype(np.float32)))
    blob = [b"DOFR", struct.pack("<I", len(features))]
    for rank, line in features:
        blob.append(struct.pack("<BI", rank, len(line)))
        blob.append(line.astype("<f4").tobytes())
    data = gzip.compress(b"".join(blob), 9, mtime=0)
    (OUT / "river_courses.bin.gz").write_bytes(data)
    print("rivers", len(features), "points", sum(len(l) for _, l in features), len(data) // 1024, "KB")


def lakes():
    s = 4
    cover = np.zeros((H, W), np.float32)
    rings = []
    for folder, name in (("ne10_lakes", "ne_10m_lakes"), ("ne10_lakes_europe", "ne_10m_lakes_europe")):
        rows, shapes = layer(folder, name)
        for row, parts in zip(rows, shapes):
            rank = int(float(row.get("scalerank") or 9))
            if rank > 10 or not parts:
                continue
            rings.append(parts)
    band = 360
    for top in range(0, H, band):
        image = Image.new("L", (W * s, band * s), 0)
        draw = ImageDraw.Draw(image)
        lat1 = 90 - top * TEXEL
        lat0 = lat1 - band * TEXEL
        for parts in rings:
            if max(p[:, 1].max() for p in parts) < lat0 or min(p[:, 1].min() for p in parts) > lat1:
                continue
            for p in parts:
                # ESRI: outer rings run clockwise, holes the other way.
                area = np.sum(p[:-1, 0] * p[1:, 1] - p[1:, 0] * p[:-1, 1])
                xy = np.stack([(p[:, 0] + 180) / TEXEL * s, (lat1 - p[:, 1]) / TEXEL * s], 1)
                draw.polygon([tuple(v) for v in xy], fill=255 if area < 0 else 0)
        a = np.asarray(image, np.float32).reshape(band, s, W, s).mean((1, 3)) / 255
        cover[top:top + band] = a
    inside = cover >= 0.5
    # The exact distance from every texel's centre to the nearest piece of shore, eight texels out.
    d = np.full((H, W), 127.0, np.float32)
    reach = 7.9
    for parts in rings:
        for p in parts:
            px = (p[:, 0] + 180) / TEXEL - 0.5
            py = (90 - p[:, 1]) / TEXEL - 0.5
            # Pieces a fifth of a texel long are plenty; longer ones are kept whole.
            for ax, ay, bx, by in zip(px[:-1], py[:-1], px[1:], py[1:]):
                x0, x1 = int(np.floor(min(ax, bx) - reach)), int(np.ceil(max(ax, bx) + reach)) + 1
                y0, y1 = max(0, int(np.floor(min(ay, by) - reach))), min(H, int(np.ceil(max(ay, by) + reach)) + 1)
                x0, x1 = max(0, x0), min(W, x1)
                if x0 >= x1 or y0 >= y1:
                    continue
                gx = np.arange(x0, x1, dtype=np.float32)[None, :]
                gy = np.arange(y0, y1, dtype=np.float32)[:, None]
                dx, dy = bx - ax, by - ay
                n = dx * dx + dy * dy
                k = np.clip(((gx - ax) * dx + (gy - ay) * dy) / n, 0, 1) if n > 1e-9 else 0.0
                e = np.hypot(gx - ax - k * dx, gy - ay - k * dy) * 16
                box = d[y0:y1, x0:x1]
                np.minimum(box, e, out=box)
    signed = np.where(inside, -d, d)
    out = np.clip(np.round(128 + np.clip(signed, -127, 127)), 1, 255).astype(np.uint8)
    Image.fromarray(out, "L").save(OUT / "lake_shores.png", optimize=True)
    print("lakes", len(rings), "rings; wet cells", int(inside.sum()), (OUT / "lake_shores.png").stat().st_size // 1024, "KB")


if __name__ == "__main__":
    rivers()
    lakes()
