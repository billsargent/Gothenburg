"""Heights for the tiles along the long-distance rail line (tile.py --rail).

The city tiles share one height grid (heights.tile_heights); a strip 480 km long cannot, so each strip tile is
worked out on its own, from samples at world positions so neighbours agree along their shared edge:

- the ground from the AWS Terrain Tiles (zoom 13, ~10 m), downloaded as needed and lightly blurred;
- the track: a profile along the whole line, smoothed and held to MAX_GRADE, burned into the ground within
  BED metres of the line and faded out over an embankment or cutting slope;
- water areas at one level each (from the shore of the whole, unclipped area), with the land kept above it;
- along an edge shared with a city tile already on disk, the strip tile takes the city tile's heights and
  blends into its own over BLEND metres, so the two meet without a step.
"""
import math, os, time, urllib.error, urllib.request

import numpy as np
from PIL import Image, ImageDraw

from config import RAW_DIR
from heights import Z, URL, N0, E0
from sweref import to_wgs84

MAX_GRADE = 0.012   # rise per metre: main-line railways keep to about 1 %
BED = 9.0           # metres either side of the line held at the track profile
BLEND = 96.0        # metres over which a strip tile fades into a city tile beside it
DIR = os.path.join(RAW_DIR, "terrain", str(Z))


class LazyDem:
    """Terrain Tiles fetched and decoded on demand; sample() takes world x, z arrays."""

    def __init__(self):
        self.cache = {}

    def tile(self, x, y):
        a = self.cache.get((x, y))
        if a is None:
            p = os.path.join(DIR, str(x), f"{y}.png")
            if not os.path.exists(p):
                os.makedirs(os.path.dirname(p), exist_ok=True)
                for attempt in range(5):
                    try:
                        urllib.request.urlretrieve(URL.format(z=Z, x=x, y=y), p + ".part")
                        os.replace(p + ".part", p)
                        break
                    except (urllib.error.URLError, TimeoutError, ConnectionError):
                        if attempt == 4:
                            raise
                        time.sleep(3 * (attempt + 1))
            rgb = np.asarray(Image.open(p).convert("RGB"), np.float32)
            a = rgb[..., 0] * 256 + rgb[..., 1] + rgb[..., 2] / 256 - 32768
            if len(self.cache) > 400:
                self.cache.clear()
            self.cache[(x, y)] = a
        return a

    def sample(self, x, z):
        x, z = np.asarray(x, np.float64), np.asarray(z, np.float64)
        lat, lon = to_wgs84(z + N0, x + E0)
        n = 2 ** Z
        px = (lon + 180) / 360 * n * 256 - .5
        py = (1 - np.arcsinh(np.tan(np.radians(lat))) / np.pi) / 2 * n * 256 - .5
        ix, iy = np.floor(px).astype(np.int64), np.floor(py).astype(np.int64)
        fx, fy = px - ix, py - iy

        def at(cx, cy):
            out = np.empty(cx.shape, np.float32)
            tx, ty = cx // 256, cy // 256
            for key in set(zip(tx.ravel().tolist(), ty.ravel().tolist())):
                m = (tx == key[0]) & (ty == key[1])
                out[m] = self.tile(*key)[cy[m] - key[1] * 256, cx[m] - key[0] * 256]
            return out
        return (at(ix, iy) * (1 - fx) * (1 - fy) + at(ix + 1, iy) * fx * (1 - fy)
                + at(ix, iy + 1) * (1 - fx) * fy + at(ix + 1, iy + 1) * fx * fy)


def blur(a, passes=2):
    k = np.array([1, 2, 1], np.float32) / 4
    for _ in range(passes):
        for ax in (0, 1):
            p = np.pad(a, [(1, 1) if q == ax else (0, 0) for q in (0, 1)], mode="edge")
            a = sum(np.take(p, range(o, o + a.shape[ax]), axis=ax) * k[o] for o in range(3))
    return a


class Profile:
    """Track height along the line: the ground every STEP m, smoothed over ~1 km and held to MAX_GRADE."""
    STEP = 10.0

    def __init__(self, pts, dem):
        pts = np.asarray(pts, np.float64)
        seg = np.hypot(*np.diff(pts, axis=0).T)
        cum = np.concatenate([[0], np.cumsum(seg)])
        self.s = np.arange(0, cum[-1], self.STEP)
        x, z = np.interp(self.s, cum, pts[:, 0]), np.interp(self.s, cum, pts[:, 1])
        h = np.concatenate([dem.sample(x[k:k + 4096], z[k:k + 4096]) for k in range(0, len(x), 4096)]).astype(np.float64)
        # a running median first (a lone hill or dip under the line is a cutting or a bridge, not a hump), then a mean
        w = 31
        pad = np.pad(h, w // 2, mode="edge")
        h = np.median(np.lib.stride_tricks.sliding_window_view(pad, w), axis=1)
        w = 81
        c = np.cumsum(np.pad(h, w // 2, mode="edge"))
        h = (c[w - 1:] - np.concatenate([[0], c[:-w]])) / w
        g = MAX_GRADE * self.STEP
        for _ in range(3):
            for k in range(1, len(h)):
                h[k] = min(max(h[k], h[k - 1] - g), h[k - 1] + g)
            for k in range(len(h) - 2, -1, -1):
                h[k] = min(max(h[k], h[k + 1] - g), h[k + 1] + g)
        self.h = np.maximum(h, 0.5)
        self.pts, self.cum = pts, cum

    def near(self, x0, z0, x1, z1, reach):
        """Segments of the line within reach of the box, as arrays a, b, s_a."""
        p, q = self.pts[:-1], self.pts[1:]
        m = ((np.maximum(p[:, 0], q[:, 0]) > x0 - reach) & (np.minimum(p[:, 0], q[:, 0]) < x1 + reach)
             & (np.maximum(p[:, 1], q[:, 1]) > z0 - reach) & (np.minimum(p[:, 1], q[:, 1]) < z1 + reach))
        return p[m], q[m], self.cum[:-1][m]

    def burn(self, X, Z, H, reach=90.0):
        """Ground H (at X, Z) pulled to the track profile near the line."""
        a, b, sa = self.near(X.min(), Z.min(), X.max(), Z.max(), reach)
        if len(a) == 0:
            return H
        best = np.full(X.shape, np.inf)
        prof = np.zeros(X.shape)
        for k in range(len(a)):
            d = b[k] - a[k]
            l2 = max(d @ d, 1e-9)
            t = np.clip(((X - a[k][0]) * d[0] + (Z - a[k][1]) * d[1]) / l2, 0, 1)
            dist = np.hypot(X - a[k][0] - t * d[0], Z - a[k][1] - t * d[1])
            m = dist < best
            best[m] = dist[m]
            prof[m] = np.interp(sa[k] + t[m] * math.sqrt(l2), self.s, self.h)
        diff = prof - H
        # 1 : 1.5 slopes down an embankment or up out of a cutting, at least 6 m wide, at most 70
        slope = np.clip(1.5 * np.abs(diff), 6, 70)
        w = np.clip(1 - (best - BED) / slope, 0, 1)
        return H + w * diff


def heights(tiles, tile_size, hn, water_kind, line_pts, out_dir, skip=()):
    """Fill t.heights for every strip tile. skip: keys of tiles already on disk (city tiles) to blend into."""
    dem = LazyDem()
    t0 = time.time()
    prof = Profile(line_pts, dem)
    print(f"strip: track profile over {prof.cum[-1] / 1000:.0f} km, {prof.h.min():.0f} to {prof.h.max():.0f} m "
          f"({time.time() - t0:.0f}s)")
    step = tile_size / (hn - 1)
    m = 2  # margin cells for the blur
    from gbgtile import read
    edge_cache = {}

    def neighbour(key):
        if key not in edge_cache:
            p = os.path.join(out_dir, f"t_{key[0]}_{key[1]}.bin")
            edge_cache[key] = np.asarray(read(p).heights, np.float32).reshape(hn, hn) if key in skip and os.path.exists(p) else None
        return edge_cache[key]

    done = 0
    for (i, j), t in tiles.items():
        if t is None:
            continue
        gx = i * tile_size + (np.arange(-m, hn + m)) * step
        gz = j * tile_size + (np.arange(-m, hn + m)) * step
        X, Z = np.meshgrid(gx, gz)
        H = blur(dem.sample(X, Z))[m:-m, m:-m].astype(np.float64)
        X, Z = X[m:-m, m:-m], Z[m:-m, m:-m]
        H = prof.burn(X, Z, H)
        # water: each area at its own level, the land beside it kept above that
        level = np.full(H.shape, np.nan)
        img = Image.new("F", (hn, hn), float("nan"))
        dr = ImageDraw.Draw(img)
        for a in t.areas:
            if a["kind"] != water_kind or not a.get("shore"):
                continue
            sh = np.asarray(a["shore"])
            lv = float(np.percentile(dem.sample(sh[:, 0], sh[:, 1]), 10))
            lv = 0.0 if lv < 2 else lv
            a["level"] = lv
            for k, ring in enumerate(a["rings"]):
                poly = [((x - i * tile_size) / step, (z - j * tile_size) / step) for x, z in ring]
                if len(poly) >= 3:
                    dr.polygon(poly, fill=lv if k == 0 else float("nan"))
        level = np.asarray(img, np.float64)
        wet = np.isfinite(level)
        if wet.any():
            near = np.where(wet, level, -np.inf)
            for _ in range(5):  # land within 40 m of water stays 0.4 m above it
                p = np.pad(near, 1, mode="edge")
                near = np.maximum.reduce([near, p[1:-1, :-2], p[1:-1, 2:], p[:-2, 1:-1], p[2:, 1:-1]])
            H = np.where(wet, level, np.maximum(H, np.where(np.isfinite(near), near + 0.4, -np.inf)))
        H = np.where(wet, H, np.maximum(H, 0.5))
        # meet the city tiles: their shared edge exactly, blending in over BLEND metres
        idx = np.arange(hn) * step
        for (di, dj), (row, col) in {(-1, 0): (None, 0), (1, 0): (None, hn - 1), (0, -1): (0, None), (0, 1): (hn - 1, None)}.items():
            nb = neighbour((i + di, j + dj))
            if nb is None:
                continue
            if col is not None:
                edge = nb[:, hn - 1 - col]               # their opposite column
                d = idx if col == 0 else idx[::-1]
                w = np.clip(1 - d / BLEND, 0, 1)[None, :]
                H = H * (1 - w) + edge[:, None] * w
            else:
                edge = nb[hn - 1 - row, :]
                d = idx if row == 0 else idx[::-1]
                w = np.clip(1 - d / BLEND, 0, 1)[:, None]
                H = H * (1 - w) + edge[None, :] * w
        t.heights = H.astype(np.float32).ravel().tolist()
        done += 1
        if done % 200 == 0:
            print(f"strip: {done} tiles ({time.time() - t0:.0f}s)")
    print(f"strip: {done} tiles in {time.time() - t0:.0f}s, {len(dem.cache)} terrain images in memory")
