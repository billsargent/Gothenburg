"""Tram, bus and ferry lines from OSM route relations, for the vehicles in Unity.

Usage: python routes.py [--src data/raw/goteborg.osm.pbf] [--out <StreamingAssets/gbg>/routes.json]

Each route (one direction of one line) becomes:
  {"mode": "tram"|"bus"|"ferry", "ref": "6", "name": ..., "colour": "#rrggbb" or "",
   "x": [...], "z": [...],          shape in world metres (way members chained in order)
   "bridge": [0/1 per point],        1 where the way is a bridge: Unity runs the deck straight over it
   "stops": [{"name":..., "d": metres along the shape}]}

The timetable is synthetic for now (a fixed headway per mode); GTFS from Trafiklab replaces it later.
"""
import argparse
import json
import math
import os
import re
import time

import osmium

from config import OUT_DIR, RAW_DIR
from tile import xz

MODES = {"tram": "tram", "light_rail": "tram", "bus": "bus", "trolleybus": "bus", "ferry": "ferry"}


def chain(ways):
    """Join ordered way geometries into one polyline, flipping ways to match their neighbours."""
    out, flags = [], []
    for k, (pts, br) in enumerate(ways):
        if len(pts) < 2:
            continue
        if not out:
            # orient the first way towards the second
            if k + 1 < len(ways) and ways[k + 1][0]:
                nxt = ways[k + 1][0]
                if min(math.dist(pts[0], nxt[0]), math.dist(pts[0], nxt[-1])) < \
                        min(math.dist(pts[-1], nxt[0]), math.dist(pts[-1], nxt[-1])):
                    pts = pts[::-1]
            out, flags = list(pts), [br] * len(pts)
            continue
        last = out[-1]
        if math.dist(last, pts[-1]) < math.dist(last, pts[0]):
            pts = pts[::-1]
        start = 1 if math.dist(last, pts[0]) < 0.5 else 0
        out += pts[start:]
        flags += [br] * (len(pts) - start)
    return out, flags


def project(shape, cum, p, from_d):
    """Distance along the shape of the point nearest to p, searching forward from from_d."""
    best, bd = from_d, float("inf")
    for k in range(len(shape) - 1):
        if cum[k + 1] < from_d - 1:
            continue
        (x0, z0), (x1, z1) = shape[k], shape[k + 1]
        dx, dz = x1 - x0, z1 - z0
        l2 = dx * dx + dz * dz
        t = 0 if l2 == 0 else max(0.0, min(1.0, ((p[0] - x0) * dx + (p[1] - z0) * dz) / l2))
        d = math.hypot(x0 + dx * t - p[0], z0 + dz * t - p[1])
        if d < bd - 1e-6:
            bd, best = d, cum[k] + t * math.sqrt(l2)
        if bd < 3 and cum[k] > best + 400:
            break  # found a close match; do not jump to a later pass of the same street
    return best, bd


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--src", default=os.path.join(RAW_DIR, "goteborg.osm.pbf"))
    ap.add_argument("--out", default=os.path.join(OUT_DIR, "routes.json"))
    a = ap.parse_args()
    t0 = time.time()

    rels, need_w, need_n = [], set(), set()
    for o in osmium.FileProcessor(a.src, osmium.osm.RELATION):
        tags = dict(o.tags)
        mode = MODES.get(tags.get("route"))
        if tags.get("type") != "route" or not mode:
            continue
        ways = [m.ref for m in o.members if m.type == "w" and m.role in ("", "forward", "backward", "route")]
        stops = [m.ref for m in o.members if m.type == "n" and m.role.startswith("stop")]
        # platforms carry the names when the stop positions do not; they are listed in the same order
        plats = [(m.type, m.ref) for m in o.members if m.role.startswith("platform")]
        if len(ways) < 2:
            continue
        rels.append(dict(id=o.id, mode=mode, ref=tags.get("ref", ""), name=tags.get("name", ""),
                         colour=tags.get("colour", ""), ways=ways, stops=stops, plats=plats,
                         interval=tags.get("interval", ""), to=tags.get("to", "")))
        need_w.update(ways)
        need_w.update(r for t, r in plats if t == "w")
        need_n.update(stops)
        need_n.update(r for t, r in plats if t == "n")

    geo, nodes, wname = {}, {}, {}
    fp = osmium.FileProcessor(a.src, osmium.osm.NODE | osmium.osm.WAY).with_locations("flex_mem")
    for o in fp:
        if o.is_node() and o.id in need_n and o.location.valid():
            nodes[o.id] = (xz(o.location.lat, o.location.lon), o.tags.get("name", ""))
        elif o.is_way() and o.id in need_w:
            try:
                geo[o.id] = ([xz(nd.lat, nd.lon) for nd in o.nodes], 1 if o.tags.get("bridge", "no") != "no" else 0)
            except osmium.InvalidLocationError:
                pass
            if o.tags.get("name"):
                wname[o.id] = o.tags.get("name")

    out = []
    for r in rels:
        ways = [geo[w] for w in r["ways"] if w in geo]
        if len(ways) < 2:
            continue
        shape, br = chain(ways)
        if len(shape) < 2:
            continue
        cum = [0.0]
        for p, q in zip(shape, shape[1:]):
            cum.append(cum[-1] + math.dist(p, q))
        stops, d = [], 0.0
        pnames = [(nodes[i][1] if t == "n" and i in nodes else wname.get(i, "")) for t, i in r["plats"]]
        for si, nid in enumerate(r["stops"]):
            if nid not in nodes:
                continue
            p, name = nodes[nid]
            if not name and si < len(pnames):
                name = pnames[si]
            dd, off = project(shape, cum, p, d)
            if off > 60:
                continue  # stop not on this shape (bad relation); skip it
            d = dd
            stops.append(dict(name=name, d=round(dd, 1)))
        if len(stops) < 2:
            continue
        iv = re.match(r"\s*(\d+)", r["interval"] or "")
        out.append(dict(mode=r["mode"], ref=r["ref"], name=r["name"], colour=r["colour"], to=r["to"],
                        interval=int(iv.group(1)) if iv else 0,
                        x=[round(p[0], 1) for p in shape], z=[round(p[1], 1) for p in shape], bridge=br,
                        length=round(cum[-1], 1), stops=stops))
    out.sort(key=lambda r: (r["mode"], r["ref"].zfill(4), r["name"]))
    with open(a.out, "w", encoding="utf-8") as f:
        json.dump(dict(routes=out), f, ensure_ascii=False, separators=(",", ":"))
    by = {}
    for r in out:
        by[r["mode"]] = by.get(r["mode"], 0) + 1
    print(f"{len(out)} routes ({by}) -> {a.out} ({os.path.getsize(a.out) / 1e6:.1f} MB) in {time.time() - t0:.0f}s")


if __name__ == "__main__":
    main()
