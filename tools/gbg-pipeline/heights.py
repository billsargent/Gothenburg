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
    if not os.path.exists(p):
        m = 16  # margin so samples on the tile edge have neighbours
        e0, n0 = E0 + i * tile_size - m, N0 + j * tile_size - m
        url = CITY_WCS.format(e0=e0, e1=e0 + tile_size + 2 * m, n0=n0, n1=n0 + tile_size + 2 * m)
        data = urllib.request.urlopen(url, timeout=120).read()
        if data[:2] not in (b"MM", b"II"):
            raise SystemExit(f"city WCS did not return a TIFF for tile {i},{j}: {data[:200]!r}")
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
    water = (np.asarray(img) > 0) | (h < -0.5)  # OSM water, plus open sea from the model's bathymetry
    # canals in the centre read up to ~10 m in the model; real lakes in the kommun sit higher than that
    level = np.where(h < 12, 0.0, h).astype(np.float32)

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
        a, tr = city_tile(i, j, tile_size)
        a0, b0 = (i - i0) * (hn - 1), (j - j0) * (hn - 1)
        X, Z = np.meshgrid(gx[a0:a0 + hn], gz[b0:b0 + hn])
        v = city_sample(a, tr, X, Z)
        city[b0:b0 + hn, a0:a0 + hn] = v
        got += int(np.isfinite(v).any())
    valid = np.isfinite(city) & ~water
    w = np.clip(blur(valid.astype(np.float32)) * 1.5 - .25, 0, 1) * valid
    land = np.where(valid, w * np.nan_to_num(city) + (1 - w) * land, land)
    land = np.maximum(land, 0.3)
    print(f"city elevation model: {got} tiles with data")
    land = fill_pits(land, water, level)
    out = np.where(water, level, land)

    for (i, j), t in tiles.items():
        if t is None:
            continue
        a0, b0 = (i - i0) * (hn - 1), (j - j0) * (hn - 1)
        t.heights = [float(v) for v in out[b0:b0 + hn, a0:a0 + hn].ravel()]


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
