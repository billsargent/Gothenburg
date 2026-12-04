"""Sanity checks on generated tiles: known places must land where they should.

Usage: python check.py [--tiles <StreamingAssets/gbg>]
"""
import argparse
import json
import math
import os
import sys

import gbgtile as G
from config import OUT_DIR
from sweref import to_sweref, to_wgs84

ok = True


def check(cond, msg):
    global ok
    print(("PASS " if cond else "FAIL ") + msg)
    ok &= bool(cond)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--tiles", default=OUT_DIR)
    a = ap.parse_args()
    idx = json.load(open(os.path.join(a.tiles, "index.json"), encoding="utf-8"))
    tiles = [G.read(os.path.join(a.tiles, e["file"])) for e in idx["tiles"]]

    # projection round trip and a published reference value (60N 15E is on the central meridian)
    n, e = to_sweref(60, 15)
    check(abs(e - 500000) < 1e-6 and abs(n - 6651411.19) < 0.01, f"SWEREF reference point ({n:.2f}, {e:.2f})")
    lat, lon = to_wgs84(*to_sweref(57.7, 11.97))
    check(abs(lat - 57.7) < 1e-9 and abs(lon - 11.97) < 1e-9, "SWEREF round trip")

    stops = [s for t in tiles for s in t.stops]
    roads = [r for t in tiles for r in t.roads]
    names = {r["name"] for r in roads if r["name"]}

    def nearest(name, kind="tram"):
        c = [s for s in stops if s["name"] == name and G.STOP_KINDS[s["kind"]] == kind]
        return min(c, key=lambda s: math.hypot(s["x"], s["z"])) if c else None

    s = nearest("Brunnsparken")
    check(s and math.hypot(s["x"], s["z"]) < 150,
          f"Brunnsparken tram stop near origin ({'%.0f m' % math.hypot(s['x'], s['z']) if s else 'missing'})")
    for stop in ("Järntorget", "Nils Ericsonsplatsen", "Drottningtorget","Domkyrkan", "Kungsportsplatsen", "Hagakyrkan", "Lilla Bommen"):
        check(nearest(stop) is not None, f"tram stop {stop} present")
    for st in ("Kungsportsavenyen", "Östra Hamngatan", "Västra Hamngatan", "Drottninggatan", "Linnégatan",
               "Haga Nygata", "Kungsgatan", "Södra Hamngatan"):
        check(st in names, f"street {st} present")
    tram_len = sum(math.dist(p, q) for t in tiles for r in t.rails if G.RAIL_KINDS[r["kind"]] == "tram"
                   for p, q in zip(r["pts"], r["pts"][1:]))
    check(tram_len > 10000, f"tram track length {tram_len / 1000:.1f} km (expect > 10 km in centre box)")
    nb = sum(len(t.buildings) for t in tiles)
    check(nb > 2000, f"{nb} buildings")
    nbus = sum(1 for s in stops if G.STOP_KINDS[s["kind"]] == "bus")
    check(nbus > 50, f"{nbus} bus stops")
    # elevation: the hills around Skansen Kronan and Masthugget rise well above the river
    def height_at(x, z):
        i, j = math.floor(x / idx["tile"]), math.floor(z / idx["tile"])
        t = next((t for t in tiles if (t.i, t.j) == (i, j)), None)
        if not t:
            return None
        a = round((x - i * idx["tile"]) / idx["tile"] * (G.HN - 1))
        b = round((z - j * idx["tile"]) / idx["tile"] * (G.HN - 1))
        return t.heights[b * G.HN + a]
    hs = [h for t in tiles for h in t.heights]
    check(max(hs) > 40, f"highest point {max(hs):.0f} m (expect > 40 m)")
    from tile import xz
    for place, lat, lon, top in (("Gustaf Adolfs torg (by the canal)", 57.7068, 11.9668, 4),
                                 ("Kungsportsplatsen (by Vallgraven)", 57.7042, 11.9697, 5)):
        h = height_at(*xz(lat, lon))
        check(h is not None and 0 <= h < top, f"{place} at {h if h is None else round(h, 1)} m (expect < {top} m)")
    # canals: water areas must cover Stora Hamnkanalen and Vallgraven (they were lost once by the clip)
    def in_ring(r, p):
        c = False
        for k in range(len(r)):
            (x0, z0), (x1, z1) = r[k - 1], r[k]
            if (z0 > p[1]) != (z1 > p[1]) and p[0] < x0 + (p[1] - z0) * (x1 - x0) / (z1 - z0):
                c = not c
        return c
    for canal, lat, lon in (("Stora Hamnkanalen", 57.7065706, 11.9672161), ("Vallgraven", 57.7051628, 11.9727443)):
        p = xz(lat, lon)
        t = next((t for t in tiles if (t.i, t.j) == (math.floor(p[0] / idx["tile"]), math.floor(p[1] / idx["tile"]))), None)
        check(t and any(G.AREA_KINDS[a["kind"]] == "water" and in_ring(a["rings"][0], p) for a in t.areas), f"{canal} is water")
    # the route 40 corridor reaches Moelnlycke
    p = xz(57.6589, 12.1165)
    check(any((t.i, t.j) == (math.floor(p[0] / idx["tile"]), math.floor(p[1] / idx["tile"])) for t in tiles), "Mölnlycke centre is tiled")
    sys.exit(0 if ok else 1)


if __name__ == "__main__":
    main()
