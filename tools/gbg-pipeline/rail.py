"""Long-distance rail line from an OSM route relation: the track as one ordered polyline plus its stops.

    python rail.py                       # config.LONG_RAIL (Göteborg C -> Stockholm C)
    python rail.py --rel 21493220

Writes data/rail/<rel>.json: {name, pts: [[lat, lon], ...], stops: [{name, lat, lon, d}], length}.
tile.py reads it to tile a strip along the track, routes.py to run trains on it.
"""
import argparse, json, math, os, sys

import osmium

from config import LONG_RAIL, RAW_DIR, HERE

OUT = os.path.join(HERE, "data", "rail")


def dist(a, b):
    """Metres between two (lat, lon) points (equirectangular: fine at these spans)."""
    la = math.radians((a[0] + b[0]) * .5)
    return math.hypot((b[0] - a[0]) * 111320.0, (b[1] - a[1]) * 111320.0 * math.cos(la))


def read(src, rel_id):
    rel = {}

    class R(osmium.SimpleHandler):
        def relation(self, r):
            if r.id == rel_id:
                rel["tags"] = dict(r.tags)
                rel["members"] = [(m.type, m.ref, m.role) for m in r.members]
    R().apply_file(src)
    if not rel:
        sys.exit(f"relation {rel_id} not found")
    way_ids = [ref for typ, ref, role in rel["members"] if typ == "w" and role in ("", "route", "forward", "backward")]
    stop_ids = [ref for typ, ref, role in rel["members"] if typ == "n" and role.startswith("stop")]
    wanted = set(way_ids)
    ways, flags = {}, {}

    class W(osmium.SimpleHandler):
        def way(self, w):
            if w.id in wanted:
                ways[w.id] = [n.ref for n in w.nodes]
                flags[w.id] = 1 if w.tags.get("bridge", "no") != "no" else 2 if w.tags.get("tunnel", "no") not in ("no", "building_passage") else 0
    W().apply_file(src)
    need = {n for w in ways.values() for n in w} | set(stop_ids)
    nodes = {}

    class N(osmium.SimpleHandler):
        def node(self, n):
            if n.id in need:
                nodes[n.id] = (n.location.lat, n.location.lon, n.tags.get("name"))
    N().apply_file(src)
    return rel, way_ids, ways, flags, stop_ids, nodes


def chain(way_ids, ways, loc):
    """Join the member ways in order, flipping each to continue from the last node."""
    line = []
    for wid in way_ids:
        w = ways.get(wid)
        if not w:
            continue
        if not line:
            line = list(w)
            continue
        if w[0] == line[-1]:
            line += w[1:]
        elif w[-1] == line[-1]:
            line += w[-2::-1]
        elif len(line) == len(ways.get(way_ids[0], [])) and (w[0] == line[0] or w[-1] == line[0]):
            line.reverse()  # the first way was stored backwards
            line += w[1:] if w[0] == line[-1] else w[-2::-1]
        else:
            # a gap in the relation: carry on from the nearer end of the next way
            end = loc(line[-1])
            line += w if dist(end, loc(w[0])) <= dist(end, loc(w[-1])) else w[::-1]
    return line


STRIP = 250.0     # metres either side of the track
STATION = 600.0   # around every stop
TERMINUS = 1500.0  # around the far end, so the train arrives in a city


def load(rel=LONG_RAIL):
    with open(os.path.join(OUT, f"{rel}.json"), encoding="utf-8") as f:
        return json.load(f)


def strip_tiles(rel=LONG_RAIL):
    """Tile keys within STRIP of the track, STATION of a stop and TERMINUS of the last stop."""
    from tile import xz, seg_dist
    from config import TILE
    d = load(rel)
    pts = [xz(*p) for p in d["pts"]]
    out = set()

    def add_seg(p, q, buf):
        reach = buf + TILE * 0.71  # tile centre to corner
        for i in range(int((min(p[0], q[0]) - reach) // TILE), int((max(p[0], q[0]) + reach) // TILE) + 1):
            for j in range(int((min(p[1], q[1]) - reach) // TILE), int((max(p[1], q[1]) + reach) // TILE) + 1):
                if seg_dist(((i + .5) * TILE, (j + .5) * TILE), p, q) < reach:
                    out.add((i, j))
    for p, q in zip(pts, pts[1:]):
        add_seg(p, q, STRIP)
    for k, s in enumerate(d["stops"]):
        c = xz(s["lat"], s["lon"])
        add_seg(c, c, TERMINUS if k == len(d["stops"]) - 1 else STATION)
    return out


def main():
    ap = argparse.ArgumentParser()
    # the strip extract (extract.py) when there is one: it holds every relation along the line, both directions
    strip = os.path.join(RAW_DIR, f"rail-{LONG_RAIL}.osm.pbf")
    ap.add_argument("--src", default=strip if os.path.exists(strip) else os.path.join(RAW_DIR, "sweden-latest.osm.pbf"))
    ap.add_argument("--rel", type=int, default=LONG_RAIL)
    a = ap.parse_args()
    rel, way_ids, ways, flags, stop_ids, nodes = read(a.src, a.rel)
    ids = chain(way_ids, ways, lambda n: nodes[n][:2])
    # bridge (1) or tunnel (2) per point: a node takes the flag of a way it is inside (not just an end of)
    inner = {}
    for wid, w in ways.items():
        if flags.get(wid):
            for n in w[1:-1]:
                inner[n] = flags[wid]
    ends = {}
    for wid, w in ways.items():
        if flags.get(wid):
            for n in (w[0], w[-1]):
                ends[n] = ends.get(n, 0) | (1 << flags[wid])
    ids = [n for n in ids if n in nodes]
    pts = [nodes[n][:2] for n in ids]
    # a bridge or tunnel end is flagged when both neighbours along the line are, or the way runs on past it
    fl = [inner.get(n, 0) for n in ids]
    for k, n in enumerate(ids):
        if not fl[k] and n in ends:
            for f in (1, 2):
                if ends[n] & (1 << f) and ((k > 0 and fl[k - 1] == f) or (k + 1 < len(ids) and inner.get(ids[k + 1]) == f)):
                    fl[k] = f
    cum = [0.0]
    gaps = 0
    for p, q in zip(pts, pts[1:]):
        d = dist(p, q)
        gaps += d > 1000
        cum.append(cum[-1] + d)
    stops = []
    for sid in stop_ids:
        if sid not in nodes:
            continue
        la, lo, name = nodes[sid]
        k = min(range(len(pts)), key=lambda i: dist(pts[i], (la, lo)))
        stops.append(dict(name=name or "", lat=la, lon=lo, d=round(cum[k], 1), off=round(dist(pts[k], (la, lo)), 1)))
    os.makedirs(OUT, exist_ok=True)
    out = os.path.join(OUT, f"{a.rel}.json")
    with open(out, "w", encoding="utf-8") as f:
        json.dump(dict(name=rel["tags"].get("name", ""), pts=[[round(la, 6), round(lo, 6)] for la, lo in pts],
                       flags=fl, stops=stops, length=round(cum[-1], 1)), f, ensure_ascii=False)
    print(f"bridges {sum(f == 1 for f in fl)} points, tunnels {sum(f == 2 for f in fl)} points")
    print(f"{rel['tags'].get('name')}: {len(pts)} points, {cum[-1] / 1000:.1f} km, {gaps} jumps over 1 km, "
          f"{len(stops)} stops -> {out}")
    for s in stops:
        print(f"  {s['d'] / 1000:7.1f} km  {s['name']}  (off track {s['off']} m)")


if __name__ == "__main__":
    main()
