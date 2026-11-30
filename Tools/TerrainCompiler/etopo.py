"""Reads windows of the ETOPO 2022 60 arc-second surface GeoTIFF without a GIS library.

The file is 21600x10800 float32 in 256x256 deflate tiles with the floating-point predictor. Only
numpy is needed. `window` reads a longitude/latitude box; when the whole file is not on disk yet it
takes the tiles it needs over HTTP ranges and keeps them in cache/etopo2022/tiles.
"""
import os
import struct
import subprocess
import zlib
from pathlib import Path

import numpy as np

# DOF_TERRAIN_CACHE points a checkout without the ignored cache/ folder at another checkout's.
HERE = Path(os.environ.get("DOF_TERRAIN_CACHE") or Path(__file__).resolve().parent / "cache") / "etopo2022"
FULL = HERE / "ETOPO_2022_v1_60s_N90W180_surface.tif"
URL = ("https://www.ngdc.noaa.gov/mgg/global/relief/ETOPO2022/data/60s/"
       "60s_surface_elev_gtif/ETOPO_2022_v1_60s_N90W180_surface.tif")
SIZE = 465969062
WIDTH, HEIGHT, TILE = 21600, 10800, 256
COLS, ROWS = 85, 43


def tables():
    head = np.fromfile(HERE / "header.bin", dtype=np.uint8) if (HERE / "header.bin").exists() else None
    if head is None:
        with open(FULL, "rb") as f:
            data = f.read(40000)
        (HERE / "header.bin").write_bytes(data)
        head = np.frombuffer(data, dtype=np.uint8)
    raw = head.tobytes()
    offsets = np.frombuffer(raw, dtype="<u4", count=COLS * ROWS, offset=14898)
    counts = np.frombuffer(raw, dtype="<u4", count=COLS * ROWS, offset=278)
    return offsets, counts


def decode(data):
    raw = np.frombuffer(zlib.decompress(data), dtype=np.uint8).reshape(TILE, TILE * 4)
    planes = np.cumsum(raw, axis=1, dtype=np.uint8).reshape(TILE, 4, TILE)
    # Predictor 3 stores the most significant byte plane first.
    return planes.transpose(0, 2, 1)[..., ::-1].copy().view("<f4").reshape(TILE, TILE)


def tile(col, row, tabs):
    offsets, counts = tabs
    i = row * COLS + col
    if FULL.exists() and FULL.stat().st_size == SIZE:
        with open(FULL, "rb") as f:
            f.seek(int(offsets[i]))
            return decode(f.read(int(counts[i])))
    kept = HERE / "tiles" / f"{i:04d}"
    if not kept.exists():
        kept.parent.mkdir(exist_ok=True)
        start = int(offsets[i])
        subprocess.run(["curl", "-fsS", "--retry", "3", "-m", "300", "-r", f"{start}-{start + int(counts[i]) - 1}",
                        "-o", str(kept), URL], check=True)
    return decode(kept.read_bytes())


def window(lon0, lon1, lat0, lat1, workers=8):
    """Elevation in metres, north up, for a box in degrees. Returns (array, x0, y0) in file pixels."""
    from concurrent.futures import ThreadPoolExecutor
    x0, x1 = round((lon0 + 180) * 60), round((lon1 + 180) * 60)
    y0, y1 = round((90 - lat1) * 60), round((90 - lat0) * 60)
    tabs = tables()
    out = np.zeros((y1 - y0, x1 - x0), dtype=np.float32)
    jobs = [(c, r) for r in range(y0 // TILE, (y1 - 1) // TILE + 1) for c in range(x0 // TILE, (x1 - 1) // TILE + 1)]
    with ThreadPoolExecutor(workers) as pool:
        for (c, r), t in zip(jobs, pool.map(lambda j: tile(*j, tabs), jobs)):
            tx, ty = c * TILE, r * TILE
            ax, bx = max(tx, x0), min(tx + TILE, x1)
            ay, by = max(ty, y0), min(ty + TILE, y1)
            out[ay - y0:by - y0, ax - x0:bx - x0] = t[ay - ty:by - ty, ax - tx:bx - tx]
    return out, x0, y0
