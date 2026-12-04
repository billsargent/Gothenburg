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
    sys.exit(0 if ok else 1)


if __name__ == "__main__":
    main()
