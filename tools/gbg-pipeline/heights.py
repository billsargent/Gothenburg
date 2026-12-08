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
    out = np.where(water, level, land)

    for (i, j), t in tiles.items():
        if t is None:
            continue
        a0, b0 = (i - i0) * (hn - 1), (j - j0) * (hn - 1)
        t.heights = [float(v) for v in out[b0:b0 + hn, a0:a0 + hn].ravel()]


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
