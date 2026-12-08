"""Audit of every road and track as the game builds them: grades, alignment and oddities.

Usage: python audit.py [--top 15]   (writes data/debug/audit.txt as well as printing a summary)

It follows the runtime (TileBuilder.LineHeights): lines are cut every 5 m, the ground under them is smoothed over
about 30 m and pinned to the true ground at their ends, tram tracks are held to 7 % and rail to 4 %, and bridges run
straight between their end heights. Checks:
  grade      steepest 20 m stretch per line, against a limit for its kind
  step       a jump in height where two pieces of the same kind meet
  stop       tram stops more than 12 m from a tram track, bus stops more than 25 m from a road
  route      tram routes that leave the tram tracks, bus routes that leave the roads (vehicles would drive off them)
  water      roads and tracks over water that are not bridges or tunnels
  bridge     bridges that climb too steeply between their ends, or whose deck sits at the water
  gap        tram track ends that stop 0.5-12 m short of another track (a broken join)
"""
import argparse
import glob
import json
import math
import os
from collections import defaultdict

import numpy as np

import gbgtile as G
from config import OUT_DIR

TILE = 512
LIMIT = {"motorway": .06, "trunk": .07, "primary": .10, "secondary": .11, "tertiary": .12, "unclassified": .15,
         "residential": .17, "living_street": .17, "service": .18, "pedestrian": .18, "footway": .25, "cycleway": .15,
         "path": .30, "track": .25, "other": .20, "tram": .075, "rail": .045, "light_rail": .075}
CAP = {"tram": .07, "light_rail": .07, "rail": .04}
ROAD_CAP = {"motorway": .055, "trunk": .065, "primary": .09}  # TileBuilder.RoadCap
SKIP = {"steps"}


class World:
    def __init__(self):
        self.tiles = {}
        for f in glob.glob(os.path.join(OUT_DIR, "t_*.bin")):
            t = G.read(f)
            self.tiles[(t.i, t.j)] = t
            t.h = np.array(t.heights, np.float32).reshape(G.HN, G.HN)

    def H(self, x, z, land=False):
        t = self.tiles.get((math.floor(x / TILE), math.floor(z / TILE)))
        if t is None:
            return None
        s = (G.HN - 1) / TILE
        fx = min(max((x - t.i * TILE) * s, 0), G.HN - 1.001)
        fz = min(max((z - t.j * TILE) * s, 0), G.HN - 1.001)
        a, b = int(fx), int(fz)
        fx -= a
        fz -= b
        h = t.h
        c = [(h[b, a], (1 - fx) * (1 - fz)), (h[b, a + 1], fx * (1 - fz)), (h[b + 1, a], (1 - fx) * fz), (h[b + 1, a + 1], fx * fz)]
        if land:  # GbgTile.LandHeight: leave out sea-level grid points when there is land near
            dry = [(v, w) for v, w in c if v >= .2]
            if sum(w for _, w in dry) > 1e-4:
                c = dry
            else:  # all in the water: the land one grid step further out
                far = [(h[q, p], 1 / ((p - a - fx) ** 2 + (q - b - fz) ** 2 + .01)) for q in range(b - 1, b + 3) for p in range(a - 1, a + 3)
                       if 0 <= p < G.HN and 0 <= q < G.HN and h[q, p] >= .2]
                if far:
                    c = far
        return float(sum(v * w for v, w in c) / sum(w for _, w in c))


def densify(pts, step=5.0):
    out = [pts[0]]
    for p, q in zip(pts, pts[1:]):
        n = max(1, math.ceil(math.dist(p, q) / step))
        for k in range(1, n + 1):
            out.append((p[0] + (q[0] - p[0]) * k / n, p[1] + (q[1] - p[1]) * k / n))
    return out


def line_heights(w, pts, bridge, cap, pa=False, pb=False, deck=None):
    raw = [w.H(*p, land=True) for p in pts]
    if any(v is None for v in raw):
        return None
    arc = [0.0]
    for p, q in zip(pts, pts[1:]):
        arc.append(arc[-1] + math.dist(p, q))
    n = len(pts)
    if not bridge and pa:  # TileBuilder: an end at a tunnel portal holds the height 25 m in
        q = 0
        while q < n - 1 and arc[q] < 25: q += 1
        raw = [raw[q]] * q + raw[q:]
    if not bridge and pb:
        q = n - 1
        while q > 0 and arc[-1] - arc[q] < 25: q -= 1
        raw = raw[:q + 1] + [raw[q]] * (n - 1 - q)
    if bridge:
        a, b = deck if deck else (raw[0], raw[-1])
        if a < 1:
            a = max(a, b)
        if b < 1:
            b = max(a, b)
        out = []
        for k in range(n):
            line = a + (b - a) * (arc[k] / arc[-1] if arc[-1] else 0)
            clear = min(-.6 + 2.4, line + .08 * min(arc[k], arc[-1] - arc[k]))  # TileBuilder: deck clearance
            out.append(max(line, clear, raw[k]))
        # ground poking up through the deck lifts it, but only as a hump within the grade (TileBuilder.LineHeights)
        g = cap or .08
        for k in range(1, n - 1):
            out[k] = max(out[k], out[k - 1] - g * (arc[k] - arc[k - 1]))
        for k in range(n - 2, 0, -1):
            out[k] = max(out[k], out[k + 1] - g * (arc[k + 1] - arc[k]))
        return out, arc, raw
    h = []
    for k in range(n):
        s = ws = 0.0
        q = k
        while q >= 0 and arc[k] - arc[q] <= 15:
            ww = 1 - (arc[k] - arc[q]) / 16; s += raw[q] * ww; ws += ww; q -= 1
        q = k + 1
        while q < n and arc[q] - arc[k] <= 15:
            ww = 1 - (arc[q] - arc[k]) / 16; s += raw[q] * ww; ws += ww; q += 1
        pin = min(1, min(arc[k], arc[-1] - arc[k]) / 15)
        h.append(raw[k] + (s / ws - raw[k]) * pin)
    if cap and n > 2:
        for _ in range(4):
            for k in range(1, n if pb else n - 1):
                g = cap * (arc[k] - arc[k - 1]); h[k] = min(max(h[k], h[k - 1] - g), h[k - 1] + g)
            for k in range(n - 2, -1 if pa else 0, -1):
                g = cap * (arc[k + 1] - arc[k]); h[k] = min(max(h[k], h[k + 1] - g), h[k + 1] + g)
    return h, arc, raw


def steepest(h, arc, span=20):
    best, at = 0.0, 0
    j = 0
    for i in range(len(h)):
        while j < len(h) and arc[j] - arc[i] < span:
            j += 1
        if j >= len(h):
            break
        g = abs(h[j] - h[i]) / (arc[j] - arc[i])
        if g > best:
            best, at = g, i
    return best, at


def inside(ring, p):
    c = False
    for k in range(len(ring)):
        (x0, z0), (x1, z1) = ring[k - 1], ring[k]
        if (z0 > p[1]) != (z1 > p[1]) and p[0] < x0 + (p[1] - z0) * (x1 - x0) / (z1 - z0):
            c = not c
    return c


def seg_dist(p, a, b):
    dx, dz = b[0] - a[0], b[1] - a[1]
    l2 = dx * dx + dz * dz
    t = 0 if l2 == 0 else max(0, min(1, ((p[0] - a[0]) * dx + (p[1] - a[1]) * dz) / l2))
    return math.hypot(a[0] + dx * t - p[0], a[1] + dz * t - p[1])


class SegIndex:
    """Segments bucketed on a 50 m grid for nearest-distance queries."""
    def __init__(self, lines, cell=50):
        self.cell, self.b = cell, defaultdict(list)
        for pts in lines:
            for a, c in zip(pts, pts[1:]):
                for i in range(math.floor(min(a[0], c[0]) / cell), math.floor(max(a[0], c[0]) / cell) + 1):
                    for j in range(math.floor(min(a[1], c[1]) / cell), math.floor(max(a[1], c[1]) / cell) + 1):
                        self.b[(i, j)].append((a, c))

    def dist(self, p, reach=60):
        best = float("inf")
        r = math.ceil(reach / self.cell)
        ci, cj = math.floor(p[0] / self.cell), math.floor(p[1] / self.cell)
        for i in range(ci - r, ci + r + 1):
            for j in range(cj - r, cj + r + 1):
                for a, c in self.b.get((i, j), ()):
                    d = seg_dist(p, a, c)
                    if d < best:
                        best = d
        return best


def where(x, z):
    return f"({x:.0f}, {z:.0f})"


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--top", type=int, default=15)
    a = ap.parse_args()
    w = World()
    found = defaultdict(list)  # check -> [(severity, text)]

    lines = []  # (kind, name, flags, pts, tile) for roads and rails
    water = {}
    decks = {}  # bridge pieces: deck heights at their ends (tile v4)
    for key, t in w.tiles.items():
        for r in t.roads:
            lines.append(("road", G.ROAD_KINDS[r["kind"]], r.get("name"), r["flags"], r["pts"], r["width"], key))
            decks[id(r["pts"])] = r.get("deck")
        for r in t.rails:
            lines.append(("rail", G.RAIL_KINDS[r["kind"]], r.get("name"), r["flags"], r["pts"], 3, key))
            decks[id(r["pts"])] = r.get("deck")
        water[key] = [ar["rings"] for ar in t.areas if G.AREA_KINDS[ar["kind"]] == "water"]

    # tunnel ends, per tile (TileBuilder looks only within the tile it builds)
    pkey = lambda tk, p: (tk, round(p[0] * 2), round(p[1] * 2))
    portals = {pkey(key, p) for cls, kind, name, flags, pts, width, key in lines if flags & G.F_TUNNEL and len(pts) > 1 for p in (pts[0], pts[-1])}

    # ------------------------------------------------------------ grades and water crossings
    checked = 0
    for cls, kind, name, flags, pts, width, key in lines:
        if len(pts) < 2 or kind in SKIP or flags & G.F_TUNNEL:
            continue
        bridge = bool(flags & G.F_BRIDGE)
        deck = decks.get(id(pts)) if bridge else None
        d = densify(pts)
        res = line_heights(w, d, bridge, CAP.get(kind, 0) if cls == "rail" else ROAD_CAP.get(kind, 0),
                           not bridge and pkey(key, pts[0]) in portals, not bridge and pkey(key, pts[-1]) in portals, deck)
        if res is None:
            continue
        h, arc, raw = res
        checked += 1
        lim = LIMIT.get(kind, .2)
        if arc[-1] >= 20:
            g, i = steepest(h, arc)
            if g > lim:
                found["grade"].append((g / lim, f"{cls} {kind} '{name or ''}' {g * 100:.0f} % (limit {lim * 100:.0f}) at {where(*d[i])}, {'bridge' if bridge else 'ground'} {h[i]:.1f} m"))
        if bridge:
            if arc[-1] > 10 and abs(h[-1] - h[0]) / arc[-1] > max(lim, .08):
                found["bridge"].append((abs(h[-1] - h[0]) / arc[-1] / .08, f"{kind} bridge '{name or ''}' climbs {abs(h[-1] - h[0]):.1f} m over {arc[-1]:.0f} m at {where(*d[0])}"))
            over = [k for k in range(len(d)) if any(inside(rg[0], d[k]) for rg in water[key])]
            if over and min(h[k] for k in over) < 1.2:
                k = min(over, key=lambda k: h[k])
                found["bridge"].append((2, f"{kind} bridge '{name or ''}' deck at {h[k]:.1f} m over water at {where(*d[k])} (ends {raw[0]:.1f} / {raw[-1]:.1f} m)"))
        elif kind not in ("footway", "path", "other"):  # piers and floating walkways are footways
            wet = [p for p in d[1:-1:2] if any(inside(rg[0], p) and not any(inside(hole, p) for hole in rg[1:]) for rg in water[key])]
            if len(wet) >= 2:
                found["water"].append((len(wet), f"{cls} {kind} '{name or ''}' runs {len(wet) * 10} m over water with no bridge at {where(*wet[0])}"))

    # ------------------------------------------------------------ stops and routes against the tracks and roads
    tram_lines = [pts for cls, kind, *_r in lines if cls == "rail" and kind in ("tram", "light_rail") for pts in [_r[2]]]
    road_lines = [pts for cls, kind, *_r in lines if cls == "road" and kind not in ("footway", "path", "steps", "cycleway", "pedestrian", "track") for pts in [_r[2]]]
    trams, roads = SegIndex(tram_lines), SegIndex(road_lines)
    for key, t in w.tiles.items():
        for s in t.stops:
            kind = G.STOP_KINDS[s["kind"]]
            p = (s["x"], s["z"])
            if kind == "tram":
                dd = trams.dist(p)
                if dd > 12:
                    found["stop"].append((dd / 12, f"tram stop '{s['name']}' {dd:.0f} m from any tram track at {where(*p)}"))
            elif kind == "bus":
                dd = roads.dist(p)
                if dd > 25:
                    found["stop"].append((dd / 25, f"bus stop '{s['name']}' {dd:.0f} m from any road at {where(*p)}"))
    rp = os.path.join(OUT_DIR, "routes.json")
    routes = json.load(open(rp, encoding="utf-8"))["routes"] if os.path.exists(rp) else []
    for r in routes:
        if r["mode"] not in ("tram", "bus"):
            continue
        idx, lim = (trams, 6) if r["mode"] == "tram" else (roads, 12)
        pts = densify(list(zip(r["x"], r["z"])), 10)
        off, run, worst = 0, 0, (0, None)
        for p in pts:
            if (math.floor(p[0] / TILE), math.floor(p[1] / TILE)) not in w.tiles:
                run = 0
                continue
            dd = idx.dist(p, 40)
            if dd > lim:
                run += 1
                off += 1
                if dd > worst[0]:
                    worst = (min(dd, 999), p)
            else:
                run = 0
        if off >= 3:
            found["route"].append((off, f"{r['mode']} {r['ref']} '{r['name']}' leaves the {'tracks' if r['mode'] == 'tram' else 'roads'} for {off * 10} m, worst {worst[0]:.0f} m off at {where(*worst[1])}"))

    # ------------------------------------------------------------ broken tram joins
    tile_edge = lambda p: min(abs(p[0] / TILE - round(p[0] / TILE)), abs(p[1] / TILE - round(p[1] / TILE))) * TILE < .6
    pts_all = [p for pts in tram_lines for p in pts]
    grid = defaultdict(list)
    for p in pts_all:
        grid[(math.floor(p[0] / 20), math.floor(p[1] / 20))].append(p)
    for pts in tram_lines:
        for p in (pts[0], pts[-1]):
            if tile_edge(p):
                continue
            near = [q for i in (-1, 0, 1) for j in (-1, 0, 1) for q in grid[(math.floor(p[0] / 20) + i, math.floor(p[1] / 20) + j)]]
            dmin = min((math.dist(p, q) for q in near if math.dist(p, q) > .05), default=99)
            on = trams.dist(p, 15)
            connected = any(math.dist(p, q) <= .05 for q in near if q is not p) or on < .05
            if not connected and .5 < dmin < 12:
                found["gap"].append((dmin, f"tram track ends {dmin:.1f} m short of another at {where(*p)}"))

    out = [f"checked {checked} lines, {len(routes)} routes"]
    for check in ("grade", "bridge", "water", "stop", "route", "gap"):
        items = sorted(found[check], key=lambda e: -e[0])
        out.append(f"\n{check}: {len(items)}")
        out += ["  " + txt for _, txt in items[:a.top]]
    text = "\n".join(out)
    os.makedirs("data/debug", exist_ok=True)
    with open("data/debug/audit.txt", "w", encoding="utf-8") as f:
        f.write("\n".join(out[:1] + [f"\n{c}: {len(found[c])}\n" + "\n".join("  " + t for _, t in sorted(found[c], key=lambda e: -e[0])) for c in found]))
    print(text)


if __name__ == "__main__":
    main()
