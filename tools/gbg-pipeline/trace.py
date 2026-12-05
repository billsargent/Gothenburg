"""Rides every tram and bus route as the game runs it and lists what a passenger would notice.

Usage: python trace.py [--top 40]   (writes data/debug/trace.txt)

Along each route (2 m steps, bridges left out) it looks for:
  bump       the ground jumps up or down by more than 0.35 m against the points 4 m either side
  steep      more than 12 % (bus) or 8 % (tram) over 10 m
  kink       the shape turns more than 110 degrees within 6 m (a U-turn or a broken join), away from the ends
  building   the route runs through a building footprint (something standing in the road)
  water      the route runs over water off a bridge
Places are grouped into 30 m cells, so one spot shows once with the lines that pass it.
"""
import argparse
import json
import math
import os
from collections import defaultdict

from audit import World, densify, TILE
from config import OUT_DIR


def inside(ring, p):
    x, z = p
    c = False
    for (x0, z0), (x1, z1) in zip(ring, ring[1:] + ring[:1]):
        if (z0 > z) != (z1 > z) and x < x0 + (z - z0) * (x1 - x0) / (z1 - z0):
            c = not c
    return c


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--top", type=int, default=40)
    a = ap.parse_args()
    w = World()
    routes = json.load(open(os.path.join(OUT_DIR, "routes.json"), encoding="utf-8"))["routes"]
    # building footprints by 50 m cell (no roofs over the street, parts or carports)
    bgrid = defaultdict(list)
    import gbgtile as G
    for t in w.tiles.values():
        for b in t.buildings:
            if b["type"] in ("roof", "carport", "part", "shelter", "fountain") or not b["rings"] or b.get("min_height", 0) > 3:
                continue
            ring = b["rings"][0]
            xs, zs = [p[0] for p in ring], [p[1] for p in ring]
            for i in range(int(min(xs) // 50), int(max(xs) // 50) + 1):
                for j in range(int(min(zs) // 50), int(max(zs) // 50) + 1):
                    bgrid[(i, j)].append((ring, b.get("name") or b["type"]))
    found = defaultdict(lambda: defaultdict(set))  # kind -> cell -> lines
    where = {}
    for r in routes:
        if r["mode"] not in ("bus", "tram"):
            continue
        line = f'{r["mode"]} {r["ref"]}'
        pts = list(zip(r["x"], r["z"]))
        br = r["bridge"]
        # densify keeping the bridge flag of each segment
        P, B = [pts[0]], [br[0]]
        for k, (p, q) in enumerate(zip(pts, pts[1:])):
            n = max(1, math.ceil(math.dist(p, q) / 2))
            for s in range(1, n + 1):
                P.append((p[0] + (q[0] - p[0]) * s / n, p[1] + (q[1] - p[1]) * s / n))
                B.append(br[k + 1] == 2 or bool(br[k] and br[k + 1]))  # in a tunnel when the piece ends in one
        h = [w.H(x, z, land=True) for x, z in P]
        lim = .12 if r["mode"] == "bus" else .08
        for k in range(len(P)):
            if h[k] is None or B[k]:
                continue
            cell = (int(P[k][0] // 30), int(P[k][1] // 30))
            where.setdefault(cell, P[k])
            if 2 <= k < len(P) - 2 and all(h[q] is not None and not B[q] for q in (k - 2, k + 2)):
                d = h[k] - (h[k - 2] + h[k + 2]) / 2
                if abs(d) > .35:
                    found["bump"][cell].add(line)
            if k + 5 < len(P) and h[k + 5] is not None and not any(B[k:k + 6]):
                if abs(h[k + 5] - h[k]) / max(math.dist(P[k], P[k + 5]), 1) > lim:
                    found["steep"][cell].add(line)
            if 15 <= k < len(P) - 15 and k % 2 == 0:
                a0, a1, a2 = P[k - 3], P[k], P[k + 3]
                v0, v1 = (a1[0] - a0[0], a1[1] - a0[1]), (a2[0] - a1[0], a2[1] - a1[1])
                n0, n1 = math.hypot(*v0), math.hypot(*v1)
                if n0 > .5 and n1 > .5 and (v0[0] * v1[0] + v0[1] * v1[1]) / (n0 * n1) < math.cos(math.radians(110)):
                    found["kink"][cell].add(line)
            if k % 2 == 0:
                for ring, nm in bgrid.get((int(P[k][0] // 50), int(P[k][1] // 50)), ()):
                    if inside(ring, P[k]):
                        found["building"][cell].add(f"{line} ({nm})")
                        break
    out = []
    for kind in ("building", "bump", "kink", "steep", "water"):
        cells = found.get(kind, {})
        out.append(f"{kind}: {len(cells)} places")
        for cell, lines in sorted(cells.items(), key=lambda kv: -len(kv[1]))[:a.top]:
            x, z = where[cell]
            out.append(f"  ({x:.0f}, {z:.0f})  {', '.join(sorted(lines)[:6])}{' ...' if len(lines) > 6 else ''}")
    os.makedirs(os.path.join("data", "debug"), exist_ok=True)
    open(os.path.join("data", "debug", "trace.txt"), "w", encoding="utf-8").write("\n".join(out) + "\n")
    print("\n".join(out))


if __name__ == "__main__":
    main()
