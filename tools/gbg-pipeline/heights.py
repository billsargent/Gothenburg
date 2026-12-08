"""Elevation from the open AWS Terrain Tiles (Terrarium PNG encoding, zoom 13, about 10 m/pixel here).

  python heights.py            download the tiles covering KOMMUN_BBOX into data/raw/terrain/13/x/y.png
  python heights.py --probe    print heights at a few known places

Terrarium: h = R*256 + G + B/256 - 32768 metres. Over the sea the values are bathymetry (negative).
Sources behind the tiles (SRTM, EU-DEM, ETOPO1, ...) are listed at
https://github.com/tilezen/joerd/blob/master/docs/attribution.md
"""
import argparse
import math
import os
import time
import urllib.error
import urllib.request

import numpy as np
from PIL import Image

from config import KOMMUN_BBOX, ORIGIN_LATLON, RAW_DIR
from sweref import to_sweref, to_wgs84

Z = 13
RELIEF = 0.7  # share of the model's relief above the shore that is kept
URL = "https://s3.amazonaws.com/elevation-tiles-prod/terrarium/{z}/{x}/{y}.png"
DIR = os.path.join(RAW_DIR, "terrain", str(Z))
N0, E0 = to_sweref(*ORIGIN_LATLON)


def merc(lat, lon, z=Z):
    n = 2 ** z
    return (lon + 180) / 360 * n, (1 - math.asinh(math.tan(math.radians(lat))) / math.pi) / 2 * n


def tile_range():
    s, w, n, e = KOMMUN_BBOX
    x0, y0 = merc(n + .01, w - .02)
    x1, y1 = merc(s - .01, e + .02)
    return range(int(x0), int(x1) + 1), range(int(y0), int(y1) + 1)


def fetch():
    xs, ys = tile_range()
    got = 0
    for x in xs:
        os.makedirs(os.path.join(DIR, str(x)), exist_ok=True)
        for y in ys:
            p = os.path.join(DIR, str(x), f"{y}.png")
            if os.path.exists(p):
                continue
            urllib.request.urlretrieve(URL.format(z=Z, x=x, y=y), p)
            got += 1
    print(f"{got} new tiles, {len(xs) * len(ys)} total in {DIR}")


class Dem:
    """Mosaic of the downloaded tiles; sample() takes Unity world x, z (metres from the origin)."""

    def __init__(self):
        xs, ys = tile_range()
        self.x0, self.y0 = xs.start, ys.start
        self.h = np.zeros((len(ys) * 256, len(xs) * 256), np.float32)
        for a, x in enumerate(xs):
            for b, y in enumerate(ys):
                p = os.path.join(DIR, str(x), f"{y}.png")
                if not os.path.exists(p):
                    raise SystemExit(f"missing {p}: run python heights.py first")
                rgb = np.asarray(Image.open(p).convert("RGB"), np.float32)
                self.h[b * 256:(b + 1) * 256, a * 256:(a + 1) * 256] = rgb[..., 0] * 256 + rgb[..., 1] + rgb[..., 2] / 256 - 32768
        # a light blur takes the stair-steps out of the 1 m integer source values
        k = np.array([1, 2, 1], np.float32) / 4
        for ax in (0, 1):
            self.h = np.apply_along_axis(lambda v: np.convolve(np.pad(v, 1, mode="edge"), k, "valid"), ax, self.h)

    def sample(self, x, z):
        """x, z: numpy arrays of world metres. Returns heights (bilinear)."""
        lat, lon = to_wgs84(np.asarray(z) + N0, np.asarray(x) + E0)
        n = 2 ** Z
        px = ((lon + 180) / 360 * n - self.x0) * 256 - .5
        py = ((1 - np.arcsinh(np.tan(np.radians(lat))) / np.pi) / 2 * n - self.y0) * 256 - .5
        ix = np.clip(np.floor(px).astype(int), 0, self.h.shape[1] - 2)
        iy = np.clip(np.floor(py).astype(int), 0, self.h.shape[0] - 2)
        fx, fy = np.clip(px - ix, 0, 1), np.clip(py - iy, 0, 1)
        h = self.h
        return (h[iy, ix] * (1 - fx) * (1 - fy) + h[iy, ix + 1] * fx * (1 - fy)
                + h[iy + 1, ix] * (1 - fx) * fy + h[iy + 1, ix + 1] * fx * fy)


# ---------------------------------------------------------------- Goeteborgs Stad elevation model
# Laser-scanned ground model from 2022 (0.5 m, RH2000), CC0, served by the city's open WCS. It covers the
# municipality only; outside it (Moelnlycke) the Terrain Tiles above are used. Fetched per 512 m tile at
# about 4 m, reprojected by the server to SWEREF 99 TM.
CITY_WCS = ("https://opengeodata.goteborg.se/services/hojdmodell/wcs/v2?service=WCS&version=2.0.1&request=GetCoverage"
            "&coverageId=hojdmodell-v2__hojdgrid&format=image/tiff"
            "&subsettingCrs=http://www.opengis.net/def/crs/EPSG/0/3006&outputCrs=http://www.opengis.net/def/crs/EPSG/0/3006"
            "&subset=E({e0},{e1})&subset=N({n0},{n1})&SCALEFACTOR=0.125")
CITY_DIR = os.path.join(RAW_DIR, "citydem")


def city_tile(i, j, tile_size):
    """(heights array with NaN for no data, transform) for one tile, downloading it once."""
    os.makedirs(CITY_DIR, exist_ok=True)
    p = os.path.join(CITY_DIR, f"t_{i}_{j}.tif")
    if os.path.exists(p + ".none"):
        return None  # the service had nothing for this tile last time (delete the .none file to ask again)
    if not os.path.exists(p):
        m = 16  # margin so samples on the tile edge have neighbours
        e0, n0 = E0 + i * tile_size - m, N0 + j * tile_size - m
        url = CITY_WCS.format(e0=e0, e1=e0 + tile_size + 2 * m, n0=n0, n1=n0 + tile_size + 2 * m)
        data = b""
        for attempt in range(4):  # the service now and then answers 500 or times out: try again, then go without
            try:
                data = urllib.request.urlopen(url, timeout=120).read()
                break
            except (urllib.error.URLError, TimeoutError, ConnectionError) as ex:
                print(f"  city WCS tile {i},{j}: {ex} (attempt {attempt + 1})")
                time.sleep(3 * (attempt + 1))
        if data[:2] not in (b"MM", b"II"):
            print(f"  city WCS gave no TIFF for tile {i},{j}; the terrain tiles stand in there")
            open(p + ".none", "w").close()
            return None
        with open(p, "wb") as f:
            f.write(data)
    im = Image.open(p)
    a = np.asarray(im, np.float32).copy()
    a[a < -100] = np.nan
    t = im.tag_v2.get(34264)  # ModelTransformation: x = t0*col + t3, y = t5*row + t7
    return a, (t[0], t[3], t[5], t[7])


def city_sample(a, tr, x, z):
    """Bilinear sample of a city tile at world x, z (arrays); NaN where there is no data."""
    sx, ox, sy, oy = tr
    col = (np.asarray(x) + E0 - ox) / sx - .5
    row = (np.asarray(z) + N0 - oy) / sy - .5
    c0 = np.clip(np.floor(col).astype(int), 0, a.shape[1] - 2)
    r0 = np.clip(np.floor(row).astype(int), 0, a.shape[0] - 2)
    fc, fr = np.clip(col - c0, 0, 1), np.clip(row - r0, 0, 1)
    return (a[r0, c0] * (1 - fc) * (1 - fr) + a[r0, c0 + 1] * fc * (1 - fr)
            + a[r0 + 1, c0] * (1 - fc) * fr + a[r0 + 1, c0 + 1] * fc * fr)


def bridge_ends(tiles, out, water, gx, gz, step, line_h=None, under_clear=4.7):
    """Deck heights at the ends of every bridge piece, stored with the piece (tile format v4).

    OSM splits bridges into pieces, often right above whatever they cross. Each piece taking the ground at its
    own ends would dip the deck to the road underneath at the split. Here the pieces are joined into whole
    bridges: an end that meets a line on the ground (or nothing at all) is an abutment and takes the ground
    height there; an end where only bridge pieces meet is mid-span and takes the abutments' heights weighted by
    distance along the bridge, kept at least under_clear above the land below it.
    """
    import heapq
    import gbgtile as G
    from collections import defaultdict
    nz, nx = out.shape
    key = lambda p: (round(p[0] * 2), round(p[1] * 2))

    def land(x, z):  # GbgTile.LandHeight on the global grid
        fx = min(max((x - gx[0]) / step, 0), nx - 1.001)
        fz = min(max((z - gz[0]) / step, 0), nz - 1.001)
        a, b = int(fx), int(fz)
        fx, fz = fx - a, fz - b
        c = [(out[b, a], (1 - fx) * (1 - fz)), (out[b, a + 1], fx * (1 - fz)), (out[b + 1, a], (1 - fx) * fz), (out[b + 1, a + 1], fx * fz)]
        dry = [(v, w) for v, w in c if v >= .2]
        if sum(w for _, w in dry) > 1e-4:
            return float(sum(v * w for v, w in dry) / sum(w for _, w in dry))
        far = [(out[q, p], 1 / ((p - a - fx) ** 2 + (q - b - fz) ** 2 + .01)) for q in range(b - 1, b + 3) for p in range(a - 1, a + 3)
               if 0 <= p < nx and 0 <= q < nz and out[q, p] >= .2]
        c = far or c
        return float(sum(v * w for v, w in c) / sum(w for _, w in c))

    ground, pieces, traffic = set(), [], set()
    for t in tiles.values():
        if t is None:
            continue
        for r in list(t.roads) + list(t.rails):
            if r["flags"] & G.F_TUNNEL or len(r["pts"]) < 2:
                continue
            if r["flags"] & G.F_BRIDGE:
                pieces.append(r)
            else:
                ground |= {key(p) for p in r["pts"]}
                if r in t.roads and G.ROAD_KINDS[r["kind"]] in ("footway", "path", "steps", "cycleway", "track"):
                    continue
                for p, q in zip(r["pts"], r["pts"][1:]):  # where roads and tracks run, by 8 m cell
                    n = max(1, math.ceil(math.dist(p, q) / 4))
                    for k in range(n + 1):
                        traffic.add((int((p[0] + (q[0] - p[0]) * k / n) // 8), int((p[1] + (q[1] - p[1]) * k / n) // 8)))
    adj, where = defaultdict(list), {}
    for r in pieces:
        k0, k1 = key(r["pts"][0]), key(r["pts"][-1])
        ln = sum(math.dist(p, q) for p, q in zip(r["pts"], r["pts"][1:]))
        adj[k0].append((k1, ln))
        adj[k1].append((k0, ln))
        where[k0], where[k1] = r["pts"][0], r["pts"][-1]
    abut = {k for k in adj if k in ground or len(adj[k]) == 1}
    # an abutment takes the height the road or track was laid at there (its profile runs on across the bridge with
    # the grade limit, so the two ends of a short bridge agree); the ground, where no line was laid
    line_h = line_h or {}
    height = {k: line_h.get(k, land(*where[k])) for k in abut}
    # inverse graph distance from every abutment, within each bridge
    acc = defaultdict(lambda: [0.0, 0.0])
    near = {}  # distance along the bridge to the nearest abutment
    for a in abut:
        dist, heap = {a: 0.0}, [(0.0, a)]
        while heap:
            d, k = heapq.heappop(heap)
            if d > dist.get(k, 1e18) or d > 3000:
                continue
            if k != a:
                acc[k][0] += height[a] / d
                acc[k][1] += 1 / d
                near[k] = min(near.get(k, 1e18), d)
                if k in abut:
                    continue  # don't reach through another abutment
            for m, ln in adj[k]:
                nd = d + max(ln, .1)
                if nd < dist.get(m, 1e18):
                    dist[m] = nd
                    heapq.heappush(heap, (nd, m))
    mid = 0
    for k in adj:
        if k in abut:
            continue
        p = where[k]
        h = acc[k][0] / acc[k][1] if acc[k][1] else land(*p)
        if k in line_h:  # the line profiles ran across the bridge with the grade limit (and over what it crosses)
            h = max(h, line_h[k])
        i, j = int((p[0] - gx[0]) / step), int((p[1] - gz[0]) / step)
        dry = 0 <= i < nx - 1 and 0 <= j < nz - 1 and not water[j:j + 2, i:i + 2].any()
        over = any((int(p[0] // 8) + di, int(p[1] // 8) + dj) in traffic for di in (-1, 0, 1) for dj in (-1, 0, 1))
        if dry and over:  # over a road or track: room for the traffic underneath, ramped at no more than 6 %
            h = max(h, min(land(*p) + under_clear, h + .06 * near.get(k, 0)))
        height[k] = h
        mid += 1
    for r in pieces:
        r["deck"] = (height[key(r["pts"][0])], height[key(r["pts"][-1])])
    print(f"bridges: {len(pieces)} pieces, {len(abut)} abutments, {mid} joints mid-span")


def bridge_decks(tiles, gx, gz, step, nx, nz, min_len=120.0):
    """Cells within a few metres of a bridge longer than min_len."""
    import gbgtile as G
    mask = np.zeros((nz, nx), bool)
    for t in tiles.values():
        if t is None:
            continue
        for r in list(t.roads) + list(t.rails):
            pts = r["pts"]
            if not r["flags"] & G.F_BRIDGE or len(pts) < 2:
                continue
            if sum(math.dist(p, q) for p, q in zip(pts, pts[1:])) < min_len:
                continue
            reach = r.get("width", 4) * .5 + 6
            for p, q in zip(pts, pts[1:]):
                n = max(1, math.ceil(math.dist(p, q) / 4))
                for k in range(n + 1):
                    x, z = p[0] + (q[0] - p[0]) * k / n, p[1] + (q[1] - p[1]) * k / n
                    ci, cj = (x - gx[0]) / step, (z - gz[0]) / step
                    rr = int(reach / step) + 1
                    a0, a1 = max(0, int(ci) - rr), min(nx, int(ci) + rr + 2)
                    b0, b1 = max(0, int(cj) - rr), min(nz, int(cj) + rr + 2)
                    if a0 >= a1 or b0 >= b1:
                        continue
                    X, Z = np.meshgrid(gx[a0:a1], gz[b0:b1])
                    mask[b0:b1, a0:a1] |= np.hypot(X - x, Z - z) <= reach
    return mask


def water_levels(water, h):
    """Level for every water cell: the median of h over its 4-connected body, or 0 (sea level) below 12 m."""
    from collections import deque
    nz, nx = water.shape
    level = np.zeros(water.shape, np.float32)
    bodies = []
    seen = np.zeros(water.shape, bool)
    for z0, x0 in zip(*np.nonzero(water)):
        if seen[z0, x0]:
            continue
        seen[z0, x0] = True
        cells, q = [], deque([(z0, x0)])
        while q:
            z, x = q.popleft()
            cells.append((z, x))
            for dz, dx in ((1, 0), (-1, 0), (0, 1), (0, -1)):
                a, b = z + dz, x + dx
                if 0 <= a < nz and 0 <= b < nx and water[a, b] and not seen[a, b]:
                    seen[a, b] = True
                    q.append((a, b))
        zs, xs = np.array(cells).T
        lv = float(np.median(h[zs, xs]))
        level[zs, xs] = lv if lv >= 12 else 0.0
        if lv >= 12:
            bodies.append((zs, xs))
    return level, bodies


def clamp_levels(level, bodies, water, land):
    """Water cannot stand above its shore. Covered reservoirs and ponds on hills read the structure's or the
    trees' height in the coarse model; hold each lake to the low tenth of the land around it."""
    nz, nx = water.shape
    n = 0
    for zs, xs in bodies:
        rim = set()
        for z, x in zip(zs, xs):
            for dz, dx in ((1, 0), (-1, 0), (0, 1), (0, -1)):
                a, b = z + dz, x + dx
                if 0 <= a < nz and 0 <= b < nx and not water[a, b]:
                    rim.add((a, b))
        if not rim:
            continue
        rz, rx = np.array(list(rim)).T
        top = float(np.percentile(land[rz, rx], 10))
        if level[zs[0], xs[0]] > top:
            level[zs, xs] = top
            n += 1
    print(f"lakes: {len(bodies)}, {n} lowered to their shore")
    return level


def _distance(mask, step, reach):
    """Approximate distance in metres to the nearest True cell (8-neighbour chamfer), up to reach."""
    d = np.where(mask, 0.0, np.inf).astype(np.float32)
    diag = step * 2 ** .5
    for _ in range(int(reach / step) + 1):
        p = np.pad(d, 1, mode="edge")
        d = np.minimum.reduce([d, p[1:-1, :-2] + step, p[1:-1, 2:] + step, p[:-2, 1:-1] + step, p[2:, 1:-1] + step,
                               p[:-2, :-2] + diag, p[:-2, 2:] + diag, p[2:, :-2] + diag, p[2:, 2:] + diag])
    return d


def tile_heights(tiles, tile_size, hn, water_kind):
    """Fill t.heights (hn*hn metres) for every tile, sampled on one shared 8 m grid so edges match.

    The source model reads several metres high in the dense centre (buildings averaged in), which would
    leave quays standing metres above the river. So land is capped by distance d to water: 1.5 m above
    the water at the shore, then 1.5 + 0.02 d + 0.0004 d^2 (gentle along the quays and canals, steep
    enough by 200-300 m to keep the real hills). Water cells hold the water level: 0 for the sea and
    the river, the model height for lakes above sea level.
    """
    from PIL import ImageDraw
    keys = [k for k, t in tiles.items() if t is not None]
    if not keys:
        return
    step = tile_size / (hn - 1)
    i0, j0 = min(k[0] for k in keys) - 1, min(k[1] for k in keys) - 1
    i1, j1 = max(k[0] for k in keys) + 2, max(k[1] for k in keys) + 2
    nx, nz = (i1 - i0) * (hn - 1) + 1, (j1 - j0) * (hn - 1) + 1
    gx = i0 * tile_size + np.arange(nx) * step
    gz = j0 * tile_size + np.arange(nz) * step
    dem = Dem()
    h = np.empty((nz, nx), np.float32)
    for r0 in range(0, nz, 512):  # rows in chunks to keep memory down
        X, Z = np.meshgrid(gx, gz[r0:r0 + 512])
        h[r0:r0 + 512] = dem.sample(X, Z)

    # water raster from the OSM water areas (image row = z index, so row 0 is the south edge)
    img = Image.new("L", (nx, nz), 0)
    dr = ImageDraw.Draw(img)
    for t in tiles.values():
        if t is None:
            continue
        for a in t.areas:
            if a["kind"] != water_kind:
                continue
            for k, ring in enumerate(a["rings"]):
                pts = [((x - gx[0]) / step, (z - gz[0]) / step) for x, z in ring]
                if len(pts) >= 3:
                    dr.polygon(pts, fill=255 if k == 0 else 0)
    osm_water = np.asarray(img) > 0
    # plus open sea from the model's bathymetry, but only where it joins mapped water: inland, a reading below sea
    # level is a road in a cutting or a hole in the model, not water
    low = (h < -0.5) & ~osm_water
    sea = osm_water.copy()
    frontier = osm_water
    while True:
        p = np.pad(frontier, 1)
        grow = low & ~sea & (p[1:-1, :-2] | p[1:-1, 2:] | p[:-2, 1:-1] | p[2:, 1:-1])
        if not grow.any():
            break
        sea |= grow
        frontier = grow
    print(f"water: {int(osm_water.sum())} mapped cells, {int((sea & ~osm_water).sum())} open-sea cells joined, {int((low & ~sea).sum())} low inland cells left as land")
    water = sea
    # clipping water areas to tiles leaves zero-width slivers along the tile edges; drawn, they become one-cell
    # trenches across the land. Drop water cells on a tile edge line that have land on both sides of it.
    e = hn - 1
    for c in range(0, nx, e):
        if 0 < c < nx - 1:
            water[:, c] &= water[:, c - 1] | water[:, c + 1]
    for r in range(0, nz, e):
        if 0 < r < nz - 1:
            water[r, :] &= water[r - 1, :] | water[r + 1, :]
    # one level per connected body of water, from the median of the model over it: cell by cell the coarse model
    # reads buildings and bridges beside the canals (up to ~13 m at Kungsportsplatsen). Canals and the river come
    # out near sea level; real lakes in the kommun sit well above 12 m.
    level, bodies = water_levels(water, h)

    # the shore level spreads inland with the distance, so a lake's shore is capped from the lake's level
    dist = _distance(water, step, 400)
    shore = np.where(water, level, np.inf).astype(np.float32)
    for _ in range(int(400 / step) + 1):
        p = np.pad(shore, 1, mode="edge")
        shore = np.minimum.reduce([shore, p[1:-1, :-2], p[1:-1, 2:], p[:-2, 1:-1], p[2:, 1:-1]])
    shore = np.where(np.isfinite(shore), shore, 0)
    cap = shore + 1.5 + 0.02 * dist + 0.0004 * dist * dist
    land = np.maximum(np.minimum(h, cap), 0.5)

    # soften: the source is a surface model with bumps from buildings and trees, and its slopes read
    # steeper than the streets really are. Blur the land (water cells left out) and scale the relief
    # above the shore level by RELIEF.
    m = (~water).astype(np.float32)
    def blur(a):
        for _ in range(3):  # three box passes ~ a Gaussian with sigma ~ 2 cells (16 m)
            for ax in (0, 1):
                p = np.pad(a, [(2, 2) if k == ax else (0, 0) for k in (0, 1)], mode="edge")
                a = sum(np.take(p, range(o, o + a.shape[ax]), axis=ax) for o in range(5)) / 5
        return a
    smooth = blur(np.where(water, 0, land) * m) / np.maximum(blur(m), 1e-3)
    # floor: the nearby water level (never above the land itself, e.g. beside a pond on a hilltop)
    floor = np.minimum(shore + 0.5, smooth)
    land = np.maximum(floor + (smooth - floor) * RELIEF, 0.5)

    # inside the municipality the city's laser ground model replaces all of that, blended over ~50 m at its edge
    city = np.full(h.shape, np.nan, np.float32)
    got = 0
    for (i, j), t in tiles.items():
        if t is None:
            continue
        got_tile = city_tile(i, j, tile_size)
        if got_tile is None:
            continue
        a, tr = got_tile
        a0, b0 = (i - i0) * (hn - 1), (j - j0) * (hn - 1)
        X, Z = np.meshgrid(gx[a0:a0 + hn], gz[b0:b0 + hn])
        v = city_sample(a, tr, X, Z)
        old = city[b0:b0 + hn, a0:a0 + hn]  # tiles share their edge rows: no data here must not erase the neighbour's
        city[b0:b0 + hn, a0:a0 + hn] = np.where(np.isfinite(v), v, old)
        # two cells past the tile (inside the download's margin), where no neighbour tile fills them, so the
        # blend below stays on the city model up to the edge of the tiled area
        e0, e1, f0, f1 = max(a0 - 2, 0), min(a0 + hn + 2, nx), max(b0 - 2, 0), min(b0 + hn + 2, nz)
        X, Z = np.meshgrid(gx[e0:e1], gz[f0:f1])
        ve = city_sample(a, tr, X, Z)
        old = city[f0:f1, e0:e1]
        city[f0:f1, e0:e1] = np.where(np.isnan(old) & np.isfinite(ve), ve, old)
        got += int(np.isfinite(v).any())
    valid = np.isfinite(city) & ~water
    # outside the municipality the other source can sit tens of metres off the city's model (forest canopy, coarse
    # cells), which leaves a cliff along the boundary. Carry the difference out from the boundary, fading over
    # ~150 m, so the two meet.
    def wide(a):
        for _ in range(3):
            for ax in (0, 1):
                p = np.pad(a, [(8, 8) if k == ax else (0, 0) for k in (0, 1)], mode="edge")
                c = np.cumsum(p, axis=ax, dtype=np.float64)
                c = np.concatenate([np.zeros_like(np.take(c, [0], axis=ax)), c], axis=ax)
                a = ((np.take(c, range(17, 17 + a.shape[ax]), axis=ax) - np.take(c, range(0, a.shape[ax]), axis=ax)) / 17).astype(np.float32)
        return a
    if valid.any() and (~valid & ~water).any():
        cov = wide(valid.astype(np.float32))
        delta = wide(np.where(valid, np.nan_to_num(city) - land, 0).astype(np.float32)) / np.maximum(cov, 1e-4)
        land = np.where(valid | water, land, land + delta * np.clip(cov * 4, 0, 1))
    w = np.clip(blur(valid.astype(np.float32)) * 1.5 - .25, 0, 1) * valid
    land = np.where(valid, w * np.nan_to_num(city) + (1 - w) * land, land)
    # the city's laser model reads the sea surface (about 0 m) where OSM maps no water, round the archipelago and in
    # bays: low ground there that joins the sea is sea, not a plain at 0.3 m
    low = valid & ~water & (np.nan_to_num(city, nan=9.0) < 0.45)
    joined, frontier = np.zeros_like(water), water & (level < 0.5)
    while True:
        p = np.pad(frontier, 1)
        grow = low & ~joined & (p[1:-1, :-2] | p[1:-1, 2:] | p[:-2, 1:-1] | p[2:, 1:-1])
        if not grow.any():
            break
        joined |= grow
        frontier = grow
    water = water | joined
    level = np.where(joined, 0.0, level).astype(np.float32)
    print(f"sea read by the city model: {int(joined.sum())} cells joined to the sea")
    land = np.maximum(land, 0.3)
    print(f"city elevation model: {got} tiles with data")
    level = clamp_levels(level, bodies, water, land)
    land = fill_pits(land, water, level)
    land, line_h = burn_lines(land, water, gx, gz, step, tiles, soft=~valid & ~water)
    out = np.where(water, level, land)
    # under the long bridges (Hisingsbron, Götaälvbron, Älvsborgsbron, the motorway viaducts) the coarse model
    # holds the deck, which is the best height there is for the bridge to follow; the canal bridges are short
    # and sit at street level, so only bridges over 120 m use it
    deck = bridge_decks(tiles, gx, gz, step, nx, nz)
    out = np.where(water & deck, np.maximum(out, h), out)

    for (i, j), t in tiles.items():
        if t is None:
            continue
        a0, b0 = (i - i0) * (hn - 1), (j - j0) * (hn - 1)
        t.heights = [float(v) for v in out[b0:b0 + hn, a0:a0 + hn].ravel()]
    bridge_ends(tiles, out, water, gx, gz, step, line_h)


# grade limits by kind: roads and tracks are built with cuttings and embankments, so the ground under them is
# re-shaped to a profile no steeper than this. Footways, paths and steps follow the ground as it is.
ROAD_GRADE = {"motorway": .05, "trunk": .06, "primary": .08, "secondary": .09, "tertiary": .10, "unclassified": .12,
              "residential": .14, "living_street": .14, "service": .15}
RAIL_GRADE = {"rail": .035, "tram": .065, "light_rail": .065, "narrow_gauge": .05}
PATH_GRADE = .15  # footways and paths, where they are laid in (see burn_lines)
RANK = {"motorway": 6, "trunk": 5, "rail": 4.6, "tram": 4.4, "light_rail": 4.4, "primary": 4, "secondary": 3,
        "tertiary": 2.5, "unclassified": 2, "residential": 1.5, "living_street": 1.5, "service": 1}


def chain_lines(lines):
    """Join pieces of the same kind that meet end to end (tile edges, way splits) into one polyline, so the whole
    road gets one profile. Pieces only join where exactly two ends of that kind meet (not at junctions)."""
    from collections import defaultdict
    key = lambda p: (round(p[0] * 2), round(p[1] * 2))
    ends = defaultdict(list)  # (grade, rank, end key) -> [(line index, 0 start / 1 end)]
    for n, (g, r, half, pts, br) in enumerate(lines):
        ends[(g, r, key(pts[0]))].append((n, 0))
        ends[(g, r, key(pts[-1]))].append((n, 1))
    used = [False] * len(lines)
    out = []
    for n, (g, r, half, pts, br) in enumerate(lines):
        if used[n]:
            continue
        used[n] = True
        chain, flags = list(pts), list(br)
        for direction in (1, 0):  # grow from the end, then from the start
            while True:
                tip = chain[-1] if direction else chain[0]
                cand = [(m, e) for m, e in ends[(g, r, key(tip))] if not used[m]]
                if len(ends[(g, r, key(tip))]) != 2 or len(cand) != 1:
                    break
                m, e = cand[0]
                used[m] = True
                seg, sf = list(lines[m][3]), list(lines[m][4])
                if direction:
                    chain += (seg if e == 0 else seg[::-1])[1:]
                    flags += sf if e == 0 else sf[::-1]
                else:
                    chain = (seg[::-1] if e == 0 else seg)[:-1] + chain
                    flags = (sf[::-1] if e == 0 else sf) + flags
        out.append((g, r, half, chain, flags))
    print(f"  {len(lines)} pieces chained into {len(out)} lines")
    return out


def burn_lines(land, water, gx, gz, step, tiles, passes=3, soft=None, tile_size=512.0):
    """Lay every road and track into the ground with a limited grade.

    Along each line the ground is opened (bumps narrower than ~25 m removed: outside the city's ground model the
    terrain source includes forest canopy), smoothed over ~30 m and held to the grade limit for its kind. The result
    is pressed into the grid under the line and blended out to the sides; where lines cross, the more important one
    wins. A second pass lets the minor lines follow the major ones they meet.
    """
    import gbgtile as G
    nz, nx = land.shape
    x0, z0 = gx[0], gz[0]
    lines = []
    for t in tiles.values():
        if t is None:
            continue
        for r in t.roads:
            k = G.ROAD_KINDS[r["kind"]]
            if k in ROAD_GRADE and not r["flags"] & G.F_TUNNEL:
                lines.append((ROAD_GRADE[k], RANK[k], r["width"] * .5, r["pts"], [bool(r["flags"] & G.F_BRIDGE)] * (len(r["pts"]) - 1)))
        for r in t.rails:
            k = G.RAIL_KINDS[r["kind"]]
            if k in RAIL_GRADE and not r["flags"] & G.F_TUNNEL:
                lines.append((RAIL_GRADE[k], RANK.get(k, 4), 2.0, r["pts"], [bool(r["flags"] & G.F_BRIDGE)] * (len(r["pts"]) - 1)))

    # footways and paths are laid in too where they need it: outside the city's ground model (where the terrain
    # source is the forest canopy) and on and next to footbridges (so the bridge's two ends meet the ground at a
    # walkable slope instead of whatever the ground does at each end)
    path_kinds = ("footway", "path", "cycleway", "track", "bridleway")
    pbridge = set()
    for t in tiles.values():
        if t is None:
            continue
        for r in t.roads:
            if G.ROAD_KINDS[r["kind"]] in path_kinds and r["flags"] & G.F_BRIDGE and not r["flags"] & G.F_TUNNEL:
                pbridge |= {(round(p[0] * 2), round(p[1] * 2)) for p in (r["pts"][0], r["pts"][-1])}
    npath = 0
    for t in tiles.values():
        if t is None:
            continue
        for r in t.roads:
            if G.ROAD_KINDS[r["kind"]] not in path_kinds or r["flags"] & G.F_TUNNEL or len(r["pts"]) < 2:
                continue
            want = bool(r["flags"] & G.F_BRIDGE) or any((round(p[0] * 2), round(p[1] * 2)) in pbridge for p in (r["pts"][0], r["pts"][-1]))
            if not want and soft is not None:
                ij = [(int((p[0] - x0) / step + .5), int((p[1] - z0) / step + .5)) for p in r["pts"]]
                ins = [soft[j, i] for i, j in ij if 0 <= i < nx and 0 <= j < nz]
                want = bool(ins) and sum(ins) * 2 > len(ins)
            if want:
                lines.append((PATH_GRADE, .5, max(r["width"] * .5, 1.0), r["pts"], [bool(r["flags"] & G.F_BRIDGE)] * (len(r["pts"]) - 1)))
                npath += 1
    print(f"  {npath} footways and paths laid in")
    lines = chain_lines(lines)
    portal = set()  # tunnel ends: the line running into one is in a cutting, under whatever crosses above the portal
    for t in tiles.values():
        if t is None:
            continue
        for r in list(t.roads) + list(t.rails):
            if r["flags"] & G.F_TUNNEL and len(r["pts"]) > 1:
                portal |= {(round(p[0] * 2), round(p[1] * 2)) for p in (r["pts"][0], r["pts"][-1])}

    def sample(a, xs, zs):
        fx = np.clip((xs - x0) / step, 0, nx - 1.001)
        fz = np.clip((zs - z0) / step, 0, nz - 1.001)
        i, j = fx.astype(int), fz.astype(int)
        fx, fz = fx - i, fz - j
        return (a[j, i] * (1 - fx) + a[j, i + 1] * fx) * (1 - fz) + (a[j + 1, i] * (1 - fx) + a[j + 1, i + 1] * fx) * fz

    def run_filter(v, r, f):
        p = np.pad(v, r, mode="edge")
        return f.reduce([p[o:o + len(v)] for o in range(2 * r + 1)])

    # points every 4 m along each line; original vertices are kept, so lines that share a junction share a point
    dense, ends = [], []
    spans = []  # per line: True for points on a bridge (between its ends), where the ground below means nothing
    for grade, rank, half, pts, br in lines:
        P, sb = [pts[0]], []
        for (p, q), b in zip(zip(pts, pts[1:]), br):
            n = max(1, math.ceil(math.dist(p, q) / 4))
            P += [(p[0] + (q[0] - p[0]) * k / n, p[1] + (q[1] - p[1]) * k / n) for k in range(1, n + 1)]
            sb += [b] * n
        P = np.array(P, np.float32)
        if len(P) >= 3:
            dense.append((grade, rank, half, P, np.hypot(*np.diff(P, axis=0).T)))
            arc = np.concatenate([[0], np.cumsum(dense[-1][4])])
            ends.append((arc, (round(pts[0][0] * 2), round(pts[0][1] * 2)) in portal, (round(pts[-1][0] * 2), round(pts[-1][1] * 2)) in portal))
            sb = np.array(sb, bool)
            spans.append(np.concatenate([[sb[0]], sb[:-1] & sb[1:], [sb[-1]]]) if len(sb) > 1 else np.array([False, False]))
    # junction nodes: points shared by two or more lines
    from collections import defaultdict
    at = defaultdict(list)
    for n, (grade, rank, half, P, ds) in enumerate(dense):
        for k in range(len(P)):
            at[(round(float(P[k, 0]) * 2), round(float(P[k, 1]) * 2))].append((n, k))
    # not junctions: points where every line merely ends on the edge of a tile (two lines cut off by the edge of the
    # tiled area can happen to end at the same spot), and a ground line touching a bridge between its ends (it
    # passes under; joining would pin a road to the deck height)
    def edge_end(n, k):
        if 0 < k < len(dense[n][3]) - 1:
            return False
        x, z = (float(c) / tile_size for c in dense[n][3][k])
        return min(abs(x - round(x)), abs(z - round(z))) * tile_size < .05

    def real(v):
        if len({n for n, _ in v}) < 2 or all(edge_end(n, k) for n, k in v):
            return False
        on = [bool(spans[n][k]) and 0 < k < len(dense[n][3]) - 1 for n, k in v]
        return all(on) or not any(on)
    nodes = [v for v in at.values() if real(v)]
    # parallel twins: the two carriageways of a divided road, or the two tracks of a line, are separate ways a few
    # metres apart. Laid in one by one they can end up at very different heights (a cutting on one side, the old
    # ground on the other) with a cliff between them, so points that face a twin of the same rank within 25 m are
    # pulled towards it.
    cell = 25.0
    grid = defaultdict(list)
    dirs = []
    for n, (grade, rank, half, P, ds) in enumerate(dense):
        d = np.gradient(P, axis=0)
        d /= np.maximum(np.hypot(d[:, 0], d[:, 1]), 1e-6)[:, None]
        dirs.append(d)
        if rank >= 2.5:
            for k in range(0, len(P), 2):
                grid[(int(P[k, 0] // cell), int(P[k, 1] // cell))].append((n, k))
    twins = defaultdict(list)  # line -> [(point, other line, its point)]
    for n, (grade, rank, half, P, ds) in enumerate(dense):
        if rank < 2.5:
            continue
        for k in range(len(P)):
            ci, cj = int(P[k, 0] // cell), int(P[k, 1] // cell)
            best, hit = 25.0, None
            for i in (ci - 1, ci, ci + 1):
                for j in (cj - 1, cj, cj + 1):
                    for m, q in grid.get((i, j), ()):
                        if m == n or dense[m][1] != rank:
                            continue
                        dd = math.dist(P[k], dense[m][3][q])
                        if dd < best and abs(float(dirs[n][k] @ dirs[m][q])) > .9:
                            best, hit = dd, (k, m, q)
            if hit:
                twins[n].append(hit)
    print(f"  {len(nodes)} junctions shared between lines, {sum(map(len, twins.values()))} points paired with a twin")

    def envelope(h, g, pins):
        for _ in range(3):
            for k in range(1, len(h)):
                if k not in pins:
                    h[k] = min(max(h[k], h[k - 1] - g[k - 1]), h[k - 1] + g[k - 1])
            for k in range(len(h) - 2, -1, -1):
                if k not in pins:
                    h[k] = min(max(h[k], h[k + 1] - g[k]), h[k + 1] + g[k])
        return h

    # bridge points over another road or track (crossing it, not running alongside): the deck needs headroom over
    # what runs underneath, so the profile is lifted there and the grade limit ramps the approaches up to it
    under = defaultdict(list)
    for n, (grade, rank, half, P, ds) in enumerate(dense):
        for k in np.flatnonzero(~spans[n]):
            under[(int(P[k, 0] // 8), int(P[k, 1] // 8))].append((n, k))
    over = []
    for n, (grade, rank, half, P, ds) in enumerate(dense):
        o = np.zeros(len(P), bool)
        for k in np.flatnonzero(spans[n]):
            i, j = int(P[k, 0] // 8), int(P[k, 1] // 8)
            wi, wj = int((P[k, 0] - x0) / step), int((P[k, 1] - z0) / step)
            if not (0 <= wi < nx - 1 and 0 <= wj < nz - 1) or water[wj:wj + 2, wi:wi + 2].any():
                continue
            o[k] = any(m != n and abs(float(dirs[n][k] @ dirs[m][q])) < .85
                       for di in (-1, 0, 1) for dj in (-1, 0, 1) for m, q in under.get((i + di, j + dj), ()))
        over.append(o)
    print(f"  {sum(int(o.sum()) for o in over)} bridge points over a road or track")

    # cells within 10 m of a railway on the ground: footways laid in alongside leave them to the track
    railside = np.zeros(land.shape, bool)
    for (grade, rank, half, P, ds), sp in zip(dense, spans):
        if rank != RANK["rail"]:
            continue
        for k in np.flatnonzero(~sp):
            ci, cj = int(round((P[k, 0] - x0) / step)), int(round((P[k, 1] - z0) / step))
            railside[max(0, cj - 1):cj + 2, max(0, ci - 1):ci + 2] = True

    ker = np.array([1, 2, 3, 4, 3, 2, 1], np.float32)
    changed = 0
    for _ in range(passes):
        best = np.zeros(land.shape, np.float32)   # rank * weight of the line that owns the cell
        tgt = np.zeros(land.shape, np.float32)
        wt = np.zeros(land.shape, np.float32)
        raws, base, prof = [], [], []
        for (grade, rank, half, P, ds), (arc, pa, pb), sp in zip(dense, ends, spans):
            raw = sample(land, P[:, 0], P[:, 1])
            v = raw.copy()
            if sp.any():  # across a bridge: straight from one end to the other, whatever is underneath
                gnd = np.flatnonzero(~sp)
                if len(gnd) == 0:
                    v = np.interp(arc, [arc[0], arc[-1]], [raw[0], raw[-1]])
                else:
                    v = np.interp(arc, arc[gnd], raw[gnd])
                # but never below the ground under it: OSM often maps a bridge longer than its span, over the
                # embankment that carries the ramp up to it
                v = np.where(sp, np.maximum(v, raw), v)
            if pa:  # at a tunnel portal hold the height 25 m in (TileBuilder.LineHeights does the same)
                q = min(int(np.searchsorted(arc, 25)), len(v) - 1); v[:q] = v[q]
            if pb:
                q = max(int(np.searchsorted(arc, arc[-1] - 25)) - 1, 0); v[q + 1:] = v[q]
            v = run_filter(run_filter(v, 3, np.minimum), 3, np.maximum)  # opening: drop narrow bumps
            v = np.convolve(np.pad(v, 3, mode="edge"), ker / ker.sum(), mode="valid")
            v = np.where(over[len(raws)], np.maximum(v, raw + 4.7), v)  # after the smoothing, which would drop it
            raws.append(raw)
            base.append(v.astype(np.float64).tolist())
            prof.append(envelope(list(base[-1]), (grade * ds).tolist(), ()))
        # lines meeting at a junction must agree on its height: the most important line sets it (equal ranks share
        # the mean), then every line is re-graded with its junctions pinned. Repeat so the heights settle.
        for _it in range(4):
            if twins:
                want = [list(b) for b in base]
                for n, tw in twins.items():
                    for k, m, q in tw:
                        want[n][k] = .5 * (base[n][k] + prof[m][q])
                for n in twins:
                    prof[n] = envelope(list(want[n]), (dense[n][0] * dense[n][4]).tolist(), ())
            pins = defaultdict(dict)
            for v in nodes:
                top = max(dense[n][1] for n, _ in v)
                hs = [prof[n][k] for n, k in v if dense[n][1] == top]
                hv = sum(hs) / len(hs)
                for n, k in v:
                    pins[n][k] = hv
            for n, pn in pins.items():
                h = list(want[n]) if twins else list(base[n])
                for k, hv in pn.items():
                    h[k] = hv
                prof[n] = envelope(h, (dense[n][0] * dense[n][4]).tolist(), pn)
        for (grade, rank, half, P, ds), (arc, pa, pb), raw, h, sp in zip(dense, ends, raws, prof, spans):
            h = np.array(h, np.float32)
            diff = np.abs(h - raw)
            diff[sp] = 0  # a bridge leaves the ground under it alone
            # the 25 m of ground before a bridge is its abutment: it holds against whatever the bridge passes over
            # (a motorway in a cutting would otherwise dig away the ground the ramp runs up on)
            boost = np.zeros(len(P), np.float32)
            if sp.any() and rank >= 1:  # not for footbridges: their ramps would win over a railway alongside
                sa = arc[sp]
                for k in np.flatnonzero(~sp):
                    if np.min(np.abs(sa - arc[k])) < 25:
                        boost[k] = 20
            # leave the last 12 m before a portal to what passes over it
            if pa:
                diff[arc < 12] = 0
            if pb:
                diff[arc > arc[-1] - 12] = 0
            # stamp every other point (8 m) plus every point that moves more than 2 m
            for k in range(0, len(P)):
                if diff[k] < .25 or (k % 2 and diff[k] < 2):
                    continue
                core = half + 4
                reach = core + min(30, 6 + 1.5 * diff[k])
                ci, cj = (P[k, 0] - x0) / step, (P[k, 1] - z0) / step
                r = int(reach / step) + 1
                a0, a1 = max(0, int(ci) - r), min(nx, int(ci) + r + 2)
                b0, b1 = max(0, int(cj) - r), min(nz, int(cj) + r + 2)
                if a0 >= a1 or b0 >= b1:
                    continue
                X, Z = np.meshgrid(gx[a0:a1], gz[b0:b1])
                d = np.hypot(X - P[k, 0], Z - P[k, 1])
                w = np.clip(1 - (d - core) / (reach - core), 0, 1).astype(np.float32)
                sc = np.where(w >= .999, 10 + rank + boost[k] - .005 * d, w * rank)  # a line's own corridor beats any other line's blend zone; between twins the nearer line
                own = sc > best[b0:b1, a0:a1]
                if rank < 1:  # a footway laid in must not tilt the ground under a railway next to it
                    own &= ~railside[b0:b1, a0:a1]
                best[b0:b1, a0:a1] = np.where(own, sc, best[b0:b1, a0:a1])
                tgt[b0:b1, a0:a1] = np.where(own, h[k], tgt[b0:b1, a0:a1])
                wt[b0:b1, a0:a1] = np.where(own, w, wt[b0:b1, a0:a1])
        new = np.where(water, land, land + (tgt - land) * wt)
        changed = int((np.abs(new - land) > 1).sum())
        land = new
    print(f"roads and tracks laid in: {len(lines)} lines, {changed} cells moved over 1 m in the last pass")
    line_h = {}
    for (grade, rank, half, P, ds), h in zip(dense, prof):
        for k in range(len(P)):
            kk = (round(float(P[k, 0]) * 2), round(float(P[k, 1]) * 2))
            line_h[kk] = max(line_h.get(kk, -1e9), float(h[k]))
    return land, line_h


MAX_PIT_CELLS = 1200  # 8 m cells: about 7.7 ha
MAX_PIT_DEPTH = 9.0   # metres


def fill_pits(land, water, level):
    """Fill hollows that have no outlet to water or the edge of the grid (priority flood).

    The 2022 laser scan caught building sites that are back at street level now. The worst is the Västlänken
    station pit at Korsvägen, about 6 m deep, which tram tracks dipped into. Real ground in Göteborg drains to the
    sea or a lake (lakes are water cells), so a closed hollow on land is almost always a hole that has since been
    built over.
    """
    import heapq
    nz, nx = land.shape
    out = land.copy()
    seen = np.zeros(land.shape, bool)
    heap = []
    for z in range(nz):
        for x in range(nx):
            if water[z, x] or z in (0, nz - 1) or x in (0, nx - 1):
                seen[z, x] = True
                heapq.heappush(heap, (float(level[z, x] if water[z, x] else land[z, x]), z, x))
    while heap:
        hcur, z, x = heapq.heappop(heap)
        for dz in (-1, 0, 1):
            for dx in (-1, 0, 1):
                a, b = z + dz, x + dx
                if (dz or dx) and 0 <= a < nz and 0 <= b < nx and not seen[a, b]:
                    seen[a, b] = True
                    v = max(float(out[a, b]), hcur)
                    out[a, b] = v
                    heapq.heappush(heap, (v, a, b))
    # keep only small, shallow hollows (building pits). Large or deep ones are real valleys that drain
    # through culverts under an embankment, which an 8 m grid can't see.
    raised = out - land
    lab = np.zeros(land.shape, np.int32)
    kept = reverted = 0
    for z0 in range(nz):
        for x0 in range(nx):
            if raised[z0, x0] <= .3 or lab[z0, x0]:
                continue
            lab[z0, x0] = 1
            stack, cells = [(z0, x0)], []
            while stack:
                z, x = stack.pop()
                cells.append((z, x))
                for a, b in ((z + 1, x), (z - 1, x), (z, x + 1), (z, x - 1)):
                    if 0 <= a < nz and 0 <= b < nx and not lab[a, b] and raised[a, b] > .3:
                        lab[a, b] = 1
                        stack.append((a, b))
            zs, xs = zip(*cells)
            if len(cells) > MAX_PIT_CELLS or raised[zs, xs].max() > MAX_PIT_DEPTH:
                out[zs, xs] = land[zs, xs]
                reverted += 1
            else:
                kept += 1
    raised = out - land
    print(f"filled hollows: {kept} filled ({(raised > 1).sum()} cells over 1 m, deepest {raised.max():.1f} m), {reverted} left as valleys")
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--probe", action="store_true")
    a = ap.parse_args()
    if not a.probe:
        fetch()
        return
    from tile import xz
    d = Dem()
    for name, lat, lon in [("Brunnsparken", 57.70716, 11.96868), ("Skansen Kronan", 57.69563, 11.95316),
                           ("Ramberget", 57.71877, 11.93780), ("Göta älv mid-river", 57.7095, 11.9550),
                           ("Delsjön", 57.6880, 12.0400), ("Vinga sea", 57.632, 11.60), ("Guldheden", 57.6880, 11.9780)]:
        x, z = xz(lat, lon)
        print(f"{name:20s} {float(d.sample(np.array([x]), np.array([z]))[0]):7.1f} m")


if __name__ == "__main__":
    main()
