"""Read the two historical starts on the shipped province rasters without loading Godot."""
import argparse
import base64
import csv
import hashlib
import json
import math
import re
import struct
from collections import Counter, defaultdict
from pathlib import Path

import numpy as np
from PIL import Image


FORMATS = ("world_standard", "world_tactical", "world_compact")
FREE = "UNORG"
F = np.float32


def data(path):
    # The shipped JSON files permit whole-line comments and trailing commas.
    raw = re.sub(r"(?m)^[ \t]*//.*$", "", path.read_text(encoding="utf-8-sig"))
    return json.loads(re.sub(r",\s*([}\]])", r"\1", raw))


def files(folder, suffix):
    return sorted(folder.glob("*." + suffix), key=lambda p: p.name.casefold())


def places(game, manifest):
    result = {}
    local = game / "scenarios" / manifest["id"]
    for layer in [game] + [local / name for name in manifest.get("content", [])]:
        for path in files(layer / "map_data/cities", "json"):
            for name, city in data(path).items():
                if not isinstance(city, dict):
                    continue
                key = name.casefold()
                result.setdefault(key, {}).update(city)
                if city.get("remove") or city.get("tier", 0) < 0:
                    result.pop(key)
    return result


class Raster:
    def __init__(self, game, fmt):
        self.fmt = fmt
        folder = game / ("map_data" if fmt == FORMATS[0] else "maps/" + fmt)
        config = {} if fmt == FORMATS[0] else data(folder / "map.json")
        image = folder / config.get("provinces", "provinces.png")
        definitions = folder / config.get("definition", "definition.csv")
        sha = lambda blob: hashlib.sha256(blob).digest()
        self.stamp = sha(image.read_bytes()) + sha(definitions.read_bytes().replace(b"\r\n", b"\n"))
        palette = np.zeros(1 << 24, dtype=np.uint16)
        self.land = set()
        self.lakes = set()
        metadata = data(game / "map_data/source_tables.json")
        iso = {int(r[0]): r[1] for r in metadata["countries"]}
        self.reference = {}
        self.polar = set()
        with definitions.open(encoding="utf-8-sig") as file:
            for r in csv.reader(file, delimiter=";"):
                if not r or not r[0].isdigit():
                    continue
                p, red, green, blue, state, territory = map(int, r[:6])
                color = (red << 16) | (green << 8) | blue
                if color == 0 or palette[color] or not 1 <= p <= 65535:
                    raise ValueError(f"{definitions}: invalid province or duplicate RGB in row {p}")
                palette[color] = p
                if not territory:
                    self.lakes.add(p)
                elif iso.get(territory) == "ATA":
                    self.polar.add(p)
                else:
                    self.land.add(p)
                    self.reference[p] = (iso.get(territory, ""), state)
        with Image.open(image) as pic:
            if pic.mode != "RGB":
                raise ValueError(f"Expected an RGB data raster at {image}")
            self.w, self.h = pic.size
            self.grid = np.empty((self.h, self.w), dtype=np.uint16)
            for y in range(0, self.h, 128):
                rgb = np.asarray(pic.crop((0, y, self.w, min(self.h, y + 128))))
                code = rgb[:, :, 0].astype(np.int32) << 16
                code |= rgb[:, :, 1].astype(np.int32) << 8
                code |= rgb[:, :, 2]
                ids = palette[code]
                if np.any((code != 0) & (ids == 0)):
                    raise ValueError(f"{image}: unknown RGB at or below row {y}")
                self.grid[y:y + len(ids)] = ids
        del palette
        self.graph = defaultdict(set)
        self.coast = set()
        self.count = Counter()
        self.point = {}
        self._geometry()

    def _geometry(self):
        # Shared edges only. Both longitude edges touch, the poles do not.
        def boundaries(a, b):
            mask = a != b
            pairs = (a[mask].astype(np.uint32) << 16) | b[mask]
            for packed in np.unique(pairs):
                p, q = divmod(int(packed), 65536)
                if not p or not q:
                    self.coast.add(p or q)
                else:
                    self.graph[p].add(q)
                    self.graph[q].add(p)
        boundaries(self.grid[:-1], self.grid[1:])
        boundaries(self.grid[:, :-1], self.grid[:, 1:])
        boundaries(self.grid[:, :1], self.grid[:, -1:])
        # Pick an actual cell near each centroid. A crescent's centroid can lie at sea.
        total = max(self.land | self.lakes | self.polar) + 1
        counts, xs, ys = np.zeros((3, total))
        for y in range(0, self.h, 128):
            strip = self.grid[y:y + 128]
            rows, cols = np.nonzero(strip)
            ids = strip[rows, cols]
            counts += np.bincount(ids, minlength=total)
            xs += np.bincount(ids, weights=cols, minlength=total)
            ys += np.bincount(ids, weights=rows + y, minlength=total)
        divisor = np.maximum(1, counts)
        xs /= divisor
        ys /= divisor
        candidates = set()
        for p in self.land:
            self.count[p] = int(counts[p])
            if not counts[p]:
                raise ValueError(f"Province {p} has no cells in {self.fmt}")
            x, y = round(xs[p]), round(ys[p])
            if self.grid[y, x] != p:
                candidates.add(p)
            else:
                self.point[p] = self.lonlat(x, y)
        if candidates:
            hits = np.zeros(total, dtype=bool)
            hits[list(candidates)] = True
            rows, cols = np.nonzero(hits[self.grid])
            ids = self.grid[rows, cols]
            order = np.lexsort(((rows - ys[ids]) ** 2 + (cols - xs[ids]) ** 2, ids))
            for i in order[np.r_[True, np.diff(ids[order]) != 0]]:
                self.point[int(ids[i])] = self.lonlat(cols[i], rows[i])

    def lonlat(self, x, y):
        return (round(float((x + .5) * 360 / self.w - 180), 5),
                round(float(90 - (y + .5) * 180 / self.h), 5))

    def pixel(self, lon, lat):
        return ((F(lon) + F(180)) / F(360) * F(self.w), (F(90) - F(lat)) / F(180) * F(self.h))

    def at(self, lon, lat):
        x, y = self.pixel(lon, lat)
        return int(self.grid[min(self.h - 1, max(0, int(y))), int(x) % self.w])

    def at_sea_edge(self, lon, lat):
        x, y = map(int, self.pixel(lon, lat))
        # A province can extend to the coast while its city lies far inland.
        return any(self.grid[row, col % self.w] == 0
                   for row in range(max(y - 2, 0), min(y + 3, self.h))
                   for col in range(x - 2, x + 3))

    def nearest(self, lon, lat, radius, acceptable):
        # Matches CityCatalog.AnchorOnLand / AnchorNear, in float32 and row-major order.
        px, py = self.pixel(lon, lat)
        scale = max(F(.05), np.cos(F(lat) * F(np.pi) / F(180)))
        best, found = math.inf, 0
        for y in range(int(py) - radius, int(py) + radius + 1):
            if not 0 <= y < self.h:
                continue
            for x in range(int(px) - radius, int(px) + radius + 1):
                p = int(self.grid[y, x % self.w])
                if p not in acceptable:
                    continue
                north, east = F(y + .5) - py, (F(x + .5) - px) * scale
                dist = north * north + east * east
                if dist < best:
                    best, found = dist, p
        return found


def crosswalk(game, standard_stamp, raster):
    if raster.fmt == FORMATS[0]:
        return None
    path = game / "common/map_crosswalks" / f"world_standard-{raster.fmt}.json"
    meta = data(path)
    blob = base64.b64decode(meta["tables"], validate=True)
    if (meta["format"] != "DOFXWALK1" or meta["from"] != FORMATS[0] or meta["to"] != raster.fmt
            or hashlib.sha256(standard_stamp + raster.stamp).hexdigest() != meta["inputs_sha256"].lower()
            or hashlib.sha256(blob).hexdigest() != meta["tables_sha256"].lower()):
        raise ValueError(f"Stale or invalid crosswalk {path}. Rebuild it before auditing.")
    arrays, offset = [], 0
    for _ in range(2):
        length, = struct.unpack_from("<I", blob, offset)
        arrays.append(np.frombuffer(blob, "<u2", count=length, offset=offset + 4).tolist())
        offset += 4 + 2 * length
    if offset != len(blob):
        raise ValueError(f"Unexpected crosswalk tail in {path}")
    return arrays


def remap(rows, walk, land):
    # ProvinceOwnership.OnMap keeps a one-province participant where the source
    # table can do so. The more specific per-map CSV layer is still applied last.
    src, dst = walk
    result = {i: rows[source] for i, source in enumerate(src) if i in land and source in rows}
    held = Counter(row[0] for row in result.values())
    size = Counter(row[0] for row in rows.values())
    for _ in range(4):
        changed = False
        for p in sorted(rows):
            tag = rows[p][0]
            if held[tag] or p >= len(dst) or dst[p] not in land:
                continue
            t = dst[p]
            if t in result:
                other = result[t][0]
                if held[other] < 2 and size[other] >= size[tag]:
                    continue
                held[other] -= 1
            result[t] = rows[p]
            held[tag] += 1
            changed = True
        if not changed:
            break
    return result


def ownership(game, manifest, raster, walk):
    if manifest.get("country_merges") or manifest.get("ownership"):
        raise ValueError("This audit targets the 1619/1854 history/provinces directory layout.")
    directory = game / "history/provinces" / str(manifest["history"])
    active, overrides = {}, []
    for layer, adapt in [(directory, True), (directory / raster.fmt, False)]:
        for path in files(layer, "csv"):
            rows, points = {}, []
            for line, raw in enumerate(path.read_text(encoding="utf-8-sig").splitlines(), 1):
                raw = raw.strip()
                if not raw or raw.startswith("#"):
                    continue
                fields = [v.strip() for v in raw.split(";")]
                key = fields[0]
                if key.lower() == "province":
                    continue
                where = f"{path.relative_to(game).as_posix()}:{line}"
                if len(fields) < 2 or not fields[1]:
                    raise ValueError(where)
                tag = fields[1].upper()
                if tag == "NONE":
                    tag = FREE
                value = (tag, fields[2].upper() if len(fields) > 2 and fields[2] else tag, where)
                if key.startswith("@"):
                    lon, lat = map(float, key[1:].split(","))
                    if not -180 <= lon <= 180 or not -90 <= lat <= 90:
                        raise ValueError(where)
                    points.append((key, raster.at(lon, lat), value))
                elif key.isdigit() and int(key) > 0:
                    rows[int(key)] = value
                else:
                    raise ValueError(where)
            active.update(remap(rows, walk, raster.land) if adapt and walk else
                          {i: value for i, value in rows.items() if i in raster.land})
            for key, p, value in points:
                overrides.append((key, p, value, active.get(p, ("",))[0]))
                if p in raster.land:
                    active[p] = value
    return active, overrides

def distance(lon, lat, point):
    dx = math.radians(point[0] - lon)
    a, b = math.radians(lat), math.radians(point[1])
    h = math.sin((b - a) / 2) ** 2 + math.cos(a) * math.cos(b) * math.sin(dx / 2) ** 2
    return round(12742 * math.asin(min(1., math.sqrt(h))), 1)


def capitals(roster, cities, grid, active):
    holdings = defaultdict(set)
    for p, (owner, _, _) in active.items():
        holdings[owner].add(p)
    records, shared = [], defaultdict(list)
    for row in roster:
        tag, key = row["tag"].strip().upper(), row["capital"].strip().casefold()
        city = cities.get(key)
        owned = holdings[tag]
        coastal = bool(owned & grid.coast)
        lon = lat = raw = p = edge = ""
        if city:
            lon, lat = city["longitude"], city["latitude"]
            raw = grid.at(lon, lat)
            p = raw if raw in grid.land else grid.nearest(lon, lat, 6, grid.land)
            edge = p if p in owned else grid.nearest(lon, lat, 3, owned)
            if p:
                shared[p].append(tag)
        owner, controller, origin = active.get(p, ("", "", ""))
        risk, status = "OK", "owned"
        if not owned:
            risk, status = "P0", "no_territory"
        elif not city:
            risk, status = "P0", "missing_city"
        elif not p:
            risk, status = "P0", "water_no_land_in_6"
        elif p not in active:
            risk, status = "P0", "missing_owner"
        elif owner != tag:
            risk = "P2" if edge else "P1"
            status = "unclaimed" if owner == FREE else "foreign"
        elif p != raw:
            risk, status = "INFO", "water_resolved"
        shore = bool(city and grid.at_sea_edge(lon, lat))
        if not coastal and shore:
            status += "+inland_with_coastal_seat"
            risk = "P0" if not edge else min(risk, "P2")
        nearest, km = "", ""
        if city and owned and not edge:
            km, nearest = min((distance(lon, lat, grid.point[q]), q) for q in owned)
        records.append(dict(priority=risk, tag=tag, polity=row["name"], city_key=key, city=city["name"] if city else "",
                            lon=lon, lat=lat, raw=raw, anchor=p, owner=owner, controller=controller,
                            own_edge=edge, status=status, provinces=len(owned), has_coast=int(coastal), city_near_sea=int(shore),
                            nearest_owned_sample=nearest, approx_km=km, source=origin))
    for row in records:
        row["shares_anchor"] = " ".join(tag for tag in shared[row["anchor"]] if tag != row["tag"])
    return records


def nearby_city(grid, group, center, cities):
    lon, lat = grid.point[center]
    best = (math.inf, "")
    for band in range(math.floor(lat) - 1, math.floor(lat) + 2):
        for x, y, name in cities[band]:
            delta = abs(x - lon)
            if min(delta, 360 - delta) > 6:
                continue
            km = distance(lon, lat, (x, y))
            if km <= 90 and grid.at(x, y) in group:
                best = min(best, (km, name))
    return best[1]


def neutral_components(grid, active, limit, cities):
    city_bands = defaultdict(list)
    for city in cities.values():
        city_bands[math.floor(city["latitude"])].append((city["longitude"], city["latitude"], city["name"]))
    free = {p for p, row in active.items() if row[0] == FREE}
    result = []
    while free:
        p = free.pop()
        group, pending, rim = {p}, [p], set()
        while pending:
            for q in grid.graph[pending.pop()]:
                if q in free:
                    free.remove(q)
                    group.add(q)
                    pending.append(q)
                elif q not in group:
                    rim.add(q)
        borders = Counter(active[q][0] for q in rim if q in active)
        sea, lake = bool(group & grid.coast), bool(rim & grid.lakes)
        missing = rim - grid.lakes - active.keys()
        center = max(group, key=lambda q: (grid.count[q], -q))
        lon, lat = grid.point[center]
        if not sea and not lake and not missing and borders and len(group) <= limit:
            status = "enclave" if len(borders) == 1 else "land_pocket"
        elif sea and not borders and not missing and any(
                -32 <= grid.point[i][0] <= 45 and 34 <= grid.point[i][1] <= 82 for i in group):
            status = "europe_island"
        elif sea and len(group) <= limit and borders and not missing and -32 <= lon <= 45 and 34 <= lat <= 82:
            status = "europe_coast"
        else:
            continue
        iso, state = grid.reference[center]
        result.append(dict(status=status, provinces=len(group), pixels=sum(grid.count[i] for i in group),
                           reference_iso=iso, source_state=state, city_on_land=nearby_city(grid, group, center, city_bands),
                           lon=lon, lat=lat, sample_id=center, ids=" ".join(map(str, sorted(group))),
                           border_provinces=" ".join(f"{tag}={borders[tag]}" for tag in sorted(borders)),
                           source=active[center][2]))
    return sorted(result, key=lambda r: (r["status"], -r["pixels"], r["sample_id"]))


def table(path, rows, fields):
    with path.open("w", newline="", encoding="utf-8-sig") as file:
        csvout = csv.DictWriter(file, fieldnames=fields)
        csvout.writeheader()
        csvout.writerows(rows)


def audit(args):
    game = args.root.resolve()
    if (game / "game").is_dir():
        game /= "game"
    out = args.out.resolve()
    if out == game or game in out.parents:
        raise ValueError("Choose an output directory outside game/")
    out.mkdir(exist_ok=True, parents=True)
    records, patches, holes, summary = [], [], [], []
    standard_stamp = None
    for fmt in FORMATS:
        grid = Raster(game, fmt)
        if fmt == FORMATS[0]:
            standard_stamp = grid.stamp
        walk = crosswalk(game, standard_stamp, grid)
        for year in ("1619", "1854"):
            key = dict(year=year, map=fmt)
            manifest = data(game / f"scenarios/{year}/scenario.json")
            with (game / manifest["roster"]).open(encoding="utf-8-sig", newline="") as file:
                roster = list(csv.DictReader(file))
            active, overrides = ownership(game, manifest, grid, walk)
            cities = places(game, manifest)
            rows = capitals(roster, cities, grid, active)
            records.extend(key | row for row in rows)
            for point, p, (tag, controller, origin), previous in overrides:
                row = active.get(p, ("", "", ""))
                status = "water" if p not in grid.land else "effective" if origin == row[2] else "overridden"
                patches.append(key | dict(point=point, province=p, previous=previous, requested=tag,
                                           requested_controller=controller, effective=row[0], controller=row[1],
                                           status=status, source=origin, effective_source=row[2]))
            components = neutral_components(grid, active, args.tiny, cities)
            holes.extend(key | row for row in components)
            stats = Counter(r["status"] for r in components)
            priorities = Counter(r["priority"] for r in rows)
            unknown = {value[0] for value in active.values()} - {r["tag"] for r in rows} - {FREE}
            missing = grid.land - active.keys()
            summary.append(key | dict(countries=len(rows), P0=priorities["P0"], P1=priorities["P1"],
                P2=priorities["P2"], water_resolved=priorities["INFO"], cases_unclaimed=sum(
                    r["owner"] == FREE for r in rows), enclaves=stats["enclave"], land_pockets=stats["land_pocket"],
                european_islands=stats["europe_island"], european_coast=stats["europe_coast"],
                missing_land=len(missing), unknown_tags=" ".join(sorted(unknown))))
            print(f"{year} {fmt} P0={priorities['P0']} P1={priorities['P1']} P2={priorities['P2']} "
                  f"enclaves={stats['enclave']} european_islands={stats['europe_island']} "
                  f"unmapped={len(missing)} unknown={len(unknown)}", flush=True)
        del grid
    by_country = defaultdict(list)
    for row in records:
        by_country[row["year"], row["tag"]].append(row)
    flagged = []
    for (year, tag), rows in by_country.items():
        priority = min((r["priority"] for r in rows if r["priority"].startswith("P")), default="")
        if not priority:
            continue
        flagged.append(dict(priority=priority, year=year, tag=tag, polity=rows[0]["polity"], city=rows[0]["city"],
            unclaimed=sum(r["owner"] == FREE for r in rows),
            maps=sum(r["priority"].startswith("P") for r in rows),
            hard=sum(r["priority"] in ("P0", "P1") for r in rows),
            **{r["map"]: f'{r["status"]}/{r["anchor"]}/{r["owner"]}' for r in rows}))
    flagged.sort(key=lambda r: (r["priority"], -r["hard"], -r["unclaimed"], -r["maps"], r["year"], r["tag"]))
    table(out / "summary.csv", summary, summary[0].keys())
    table(out / "priority.csv", flagged, ["priority", "year", "tag", "polity", "city", "maps", "hard", "unclaimed", *FORMATS])
    table(out / "capitals.csv", records, records[0].keys())
    table(out / "neutral.csv", holes, "year map status provinces pixels reference_iso source_state city_on_land lon lat sample_id ids border_provinces source".split())
    table(out / "overrides.csv", patches, "year map point province previous requested requested_controller effective controller status source effective_source".split())
    print(f"Review {len(flagged)} country starts. No ownership was changed.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", required=True, type=Path, help="directory containing game/, or game/ itself")
    parser.add_argument("--out", required=True, type=Path, help="CSV report directory outside game/")
    parser.add_argument("--tiny", type=int, default=3, help="largest neutral land pocket by province count")
    opts = parser.parse_args()
    if opts.tiny < 1:
        parser.error("--tiny must be positive")
    audit(opts)
