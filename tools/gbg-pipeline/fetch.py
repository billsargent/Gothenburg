"""Download raw OpenStreetMap data for a bounding box via the Overpass API.

Milestone 0 uses Overpass for the centre box. The full-city run will switch to a
Geofabrik .osm.pbf extract instead (Overpass is not meant for 450 km2 pulls).

Usage: python fetch.py [--bbox S,W,N,E] [--out data/raw/center.osm.json]
"""
import argparse
import os
import sys
import time

import requests

from config import CENTER_BBOX, RAW_DIR

ENDPOINT = "https://overpass-api.de/api/interpreter"

QUERY = """[out:json][timeout:300][bbox:{s},{w},{n},{e}];
(
  way[highway];
  way[railway];
  way[building];
  relation[building][type=multipolygon];
  way[building:part];
  way[natural=water];
  relation[natural=water];
  way[waterway];
  way[landuse];
  way[leisure];
  way[natural~"^(wood|grassland|scrub|bare_rock|beach)$"];
  way[place=square];
  way[area:highway];
  way[man_made~"^(bridge|pier)$"];
  node[public_transport];
  node[highway=bus_stop];
  node[railway~"^(tram_stop|station|halt)$"];
  relation[route~"^(tram|bus|ferry)$"];
);
out body geom qt;
"""


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--bbox", default=",".join(map(str, CENTER_BBOX)), help="S,W,N,E in degrees")
    ap.add_argument("--out", default=os.path.join(RAW_DIR, "center.osm.json"))
    args = ap.parse_args()
    s, w, n, e = (float(v) for v in args.bbox.split(","))
    os.makedirs(os.path.dirname(args.out), exist_ok=True)

    q = QUERY.format(s=s, w=w, n=n, e=e)
    headers = {"User-Agent": "gbg-pipeline/0.1 (city reconstruction test)"}
    for attempt in range(4):
        r = requests.post(ENDPOINT, data={"data": q}, headers=headers, timeout=360)
        if r.status_code == 200:
            break
        print(f"overpass returned {r.status_code}: {r.text[:400]}", file=sys.stderr)
        if r.status_code == 400:
            sys.exit("query rejected")
        time.sleep(15 * (attempt + 1))
    else:
        sys.exit("overpass failed")
    with open(args.out, "wb") as f:
        f.write(r.content)
    print(f"wrote {args.out} ({len(r.content) / 1e6:.1f} MB)")


if __name__ == "__main__":
    main()
