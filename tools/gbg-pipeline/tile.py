"""Turn the clipped OSM extract into 512 m binary tiles for Unity.

Usage: python tile.py [--src data/raw/goteborg.osm.pbf] [--bbox S,W,N,E] [--out <StreamingAssets/gbg>]
"""
import argparse
import json
import math
import os
import re
import time
from collections import defaultdict

import osmium

import gbgtile as G
from config import CENTER_BBOX, CORRIDORS, ORIGIN_LATLON, OUT_DIR, RAW_DIR, TILE
from sweref import to_sweref

N0, E0 = to_sweref(*ORIGIN_LATLON)


def xz(lat, lon):
    n, e = to_sweref(lat, lon)
    return (e - E0, n - N0)


# ---------------------------------------------------------------- tag helpers
ROAD_WIDTH = dict(motorway=12, trunk=10, primary=9, secondary=8, tertiary=7, unclassified=6, residential=6,
                  living_street=5, service=4, pedestrian=6, footway=2.5, cycleway=2.5, path=2, steps=2.5,
                  track=3, other=4)
ROAD_ALIAS = {"motorway_link": "motorway", "trunk_link": "trunk", "primary_link": "primary",
              "secondary_link": "secondary", "tertiary_link": "tertiary", "road": "unclassified",
              "bridleway": "path", "corridor": "footway", "busway": "service"}
SKIP_HIGHWAY = {"proposed", "construction", "abandoned", "razed", "platform", "elevator", "raceway", "via_ferrata"}


def num(v, default=None):
    if v is None:
        return default
    m = re.match(r"\s*(-?\d+(?:[.,]\d+)?)", v)
    return float(m.group(1).replace(",", ".")) if m else default


def layer(tags):
    return int(max(-5, min(5, num(tags.get("layer"), 0))))


def road_of(tags):
    hw = tags.get("highway")
    if not hw or hw in SKIP_HIGHWAY or tags.get("area") == "yes":
        return None
    kind = ROAD_ALIAS.get(hw, hw)
    if kind not in G.ROAD_KINDS:
        kind = "other"
    lanes = int(num(tags.get("lanes"), 0) or 0)
    width = num(tags.get("width")) or (lanes * 3.25 if lanes and kind not in ("footway", "cycleway", "path") else None) \
        or ROAD_WIDTH[kind]
    flags = (G.F_BRIDGE if tags.get("bridge", "no") != "no" else 0) \
        | (G.F_TUNNEL if tags.get("tunnel", "no") not in ("no", "building_passage") else 0) \
        | (G.F_ONEWAY if tags.get("oneway") in ("yes", "1", "-1") or hw in ("motorway", "motorway_link") else 0)
    return dict(kind=G.ROAD_KINDS.index(kind), flags=flags, layer=layer(tags), lanes=min(lanes, 255),
                width=float(width), name=tags.get("name") or tags.get("ref"))


def rail_of(tags):
    rw = tags.get("railway")
    if rw not in ("tram", "rail", "light_rail", "subway", "narrow_gauge"):
        return None
    if tags.get("service") in ("yard", "siding") and rw == "rail":
        pass  # keep: harbour and depot tracks are visible scenery
    flags = (G.F_BRIDGE if tags.get("bridge", "no") != "no" else 0) \
        | (G.F_TUNNEL if tags.get("tunnel", "no") != "no" else 0)
    return dict(kind=G.RAIL_KINDS.index(rw), flags=flags, layer=layer(tags), name=tags.get("name"))


def area_kind(tags):
    nat, lu, le = tags.get("natural"), tags.get("landuse"), tags.get("leisure")
    if nat == "water" or tags.get("waterway") in ("riverbank", "dock") or lu in ("basin", "reservoir") \
            or tags.get("water"):
        return "water"
    if le in ("park", "garden", "playground", "dog_park"):
        return "park"
    if le in ("pitch", "sports_centre", "stadium", "track", "golf_course"):
        return "sports"
    if lu in ("grass", "meadow", "village_green", "recreation_ground", "flowerbed", "allotments") \
            or nat in ("grassland", "scrub", "heath"):
        return "grass"
    if lu == "forest" or nat == "wood":
        return "wood"
    if nat in ("bare_rock", "scree"):
        return "rock"
    if nat in ("beach", "sand"):
        return "beach"
    if lu in ("residential",):
        return "residential"
    if lu in ("commercial", "retail"):
        return "commercial"
    if lu in ("industrial", "port", "construction", "brownfield"):
        return "industrial"
    if lu == "railway":
        return "railway"
    if lu == "cemetery" or tags.get("amenity") == "grave_yard":
        return "cemetery"
    if tags.get("amenity") == "parking":
        return "parking"
    if tags.get("place") == "square" or tags.get("area:highway") or \
            (tags.get("highway") in ("pedestrian", "footway") and tags.get("area") == "yes"):
        return "plaza"
    return None


ROOF_ALIAS = {"gable": "gabled", "hip": "hipped", "half-hipped": "hipped", "round": "dome", "onion": "dome",
              "saltbox": "gabled", "pyramid": "pyramidal"}


def building_of(tags):
    b = tags.get("building") or (tags.get("building:part") and "part")
    if not b or b == "no":
        return None
    levels = num(tags.get("building:levels"))
    h = num(tags.get("height"))
    roof_levels = num(tags.get("roof:levels"), 0)
    if h is None:
        if levels is None:
            levels = {"house": 2, "detached": 2, "garage": 1, "garages": 1, "shed": 1, "hut": 1, "kiosk": 1,
                      "church": 4, "industrial": 2, "warehouse": 2, "retail": 2, "roof": 1}.get(b, 4)
        h = levels * 3.1 + roof_levels * 2.5 + (1.0 if levels > 1 else 0.5)
    mh = num(tags.get("min_height")) or (num(tags.get("building:min_level"), 0) * 3.1)
    roof = tags.get("roof:shape", "flat")
    roof = ROOF_ALIAS.get(roof, roof)
    year = num(tags.get("start_date") or tags.get("building:year") or tags.get("construction_date"))
    return dict(type=b, height=float(h), min_height=float(mh or 0), levels=int(min(levels or round(h / 3.1), 255)),
                roof=G.ROOF_KINDS.index(roof) if roof in G.ROOF_KINDS else G.ROOF_KINDS.index("other"),
                year=int(year) if year and 1000 < year < 2100 else 0,
                street=tags.get("addr:street"), housenumber=tags.get("addr:housenumber"), name=tags.get("name"))


def stop_kind(tags):
    if tags.get("railway") == "tram_stop" or tags.get("tram") == "yes":
        return "tram"
    if tags.get("highway") == "bus_stop" or tags.get("bus") == "yes":
        return "bus"
    if tags.get("ferry") == "yes" or tags.get("amenity") == "ferry_terminal":
        return "ferry"
    if tags.get("railway") in ("station", "halt") or tags.get("train") == "yes":
        return "rail"
    return None


# ---------------------------------------------------------------- geometry
def tile_of(x, z):
    return (math.floor(x / TILE), math.floor(z / TILE))


def split_line(pts):
    """Cut a polyline at tile borders. Yields ((i, j), [pts]) runs."""
    runs = []
    cur_key, cur = None, []
    for a, b in zip(pts, pts[1:]):
        ts = [0.0, 1.0]
        for d in (0, 1):
            lo, hi = sorted((a[d], b[d]))
            k = math.floor(lo / TILE) + 1
            while k * TILE < hi:
                ts.append((k * TILE - a[d]) / (b[d] - a[d]))
                k += 1
        ts.sort()
        for t0, t1 in zip(ts, ts[1:]):
            if t1 - t0 < 1e-9:
                continue
            p0 = (a[0] + (b[0] - a[0]) * t0, a[1] + (b[1] - a[1]) * t0)
            p1 = (a[0] + (b[0] - a[0]) * t1, a[1] + (b[1] - a[1]) * t1)
            tm = (t0 + t1) / 2
            key = tile_of(a[0] + (b[0] - a[0]) * tm, a[1] + (b[1] - a[1]) * tm)
            if key != cur_key:
                if len(cur) > 1:
                    runs.append((cur_key, cur))
                cur_key, cur = key, [p0]
            cur.append(p1)
    if len(cur) > 1:
        runs.append((cur_key, cur))
    return runs


def clip_ring(ring, x0, z0, x1, z1):
    """Sutherland-Hodgman clip of one ring to an axis-aligned rectangle."""
    def clip(poly, inside, cut):
        out = []
        for k, p in enumerate(poly):
            q = poly[k - 1]
            if inside(p):
                if not inside(q):
                    out.append(cut(q, p))
                out.append(p)
            elif inside(q):
                out.append(cut(q, p))
        return out

    def cx(v):
        return lambda a, b: (v, a[1] + (b[1] - a[1]) * (v - a[0]) / (b[0] - a[0]))

    def cz(v):
        return lambda a, b: (a[0] + (b[0] - a[0]) * (v - a[1]) / (b[1] - a[1]), v)

    poly = ring
    for inside, cut in ((lambda p: p[0] >= x0, cx(x0)), (lambda p: p[0] <= x1, cx(x1)),
                        (lambda p: p[1] >= z0, cz(z0)), (lambda p: p[1] <= z1, cz(z1))):
        if not poly:
            break
        poly = clip(poly, inside, cut)
    return poly


def ring_xz(ring):
    pts = [xz(nd.lat, nd.lon) for nd in ring]
    if len(pts) > 1 and pts[0] == pts[-1]:
        pts.pop()
    return pts


def centroid(ring):
    a = cx = cz = 0.0
    for (x0, z0), (x1, z1) in zip(ring, ring[1:] + ring[:1]):
        c = x0 * z1 - x1 * z0
        a += c
        cx += (x0 + x1) * c
        cz += (z0 + z1) * c
    if abs(a) < 1e-9:
        return (sum(p[0] for p in ring) / len(ring), sum(p[1] for p in ring) / len(ring))
    return (cx / (3 * a), cz / (3 * a))


def seg_dist(p, a, b):
    dx, dz = b[0] - a[0], b[1] - a[1]
    l2 = dx * dx + dz * dz
    t = 0 if l2 == 0 else max(0.0, min(1.0, ((p[0] - a[0]) * dx + (p[1] - a[1]) * dz) / l2))
    return math.hypot(a[0] + dx * t - p[0], a[1] + dz * t - p[1])


def r2(pts):
    return [(round(x, 2), round(z, 2)) for x, z in pts]


# ---------------------------------------------------------------- main
def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--src", default=os.path.join(RAW_DIR, "goteborg.osm.pbf"))
    ap.add_argument("--bbox", default=",".join(map(str, CENTER_BBOX)))
    ap.add_argument("--out", default=OUT_DIR)
    ap.add_argument("--no-corridors", action="store_true", help="only the bbox, not config.CORRIDORS")
    a = ap.parse_args()
    s, w, n, e = (float(v) for v in a.bbox.split(","))

    corners = [xz(la, lo) for la in (s, n) for lo in (w, e)]
    i0, j0 = tile_of(min(c[0] for c in corners), min(c[1] for c in corners))
    i1, j1 = tile_of(max(c[0] for c in corners), max(c[1] for c in corners))
    wanted = {(i, j) for i in range(i0, i1 + 1) for j in range(j0, j1 + 1)}
    for _, buf, line in ([] if a.no_corridors else CORRIDORS):
        pts = [xz(*p) for p in line]
        reach = buf + TILE * 0.71  # tile centre to corner
        for i in range(tile_of(min(p[0] for p in pts) - reach, 0)[0], tile_of(max(p[0] for p in pts) + reach, 0)[0] + 1):
            for j in range(tile_of(0, min(p[1] for p in pts) - reach)[1], tile_of(0, max(p[1] for p in pts) + reach)[1] + 1):
                c = ((i + .5) * TILE, (j + .5) * TILE)
                if any(seg_dist(c, p, q) < reach for p, q in zip(pts, pts[1:])):
                    wanted.add((i, j))
        for la, lo in line:  # widen the read window to the corridor
            s, w, n, e = min(s, la - .012), min(w, lo - .02), max(n, la + .012), max(e, lo + .02)
    tiles = defaultdict(lambda: None)

    def T(key):
        if key not in wanted:
            return None
        if tiles[key] is None:
            tiles[key] = G.Tile(*key)
        return tiles[key]

    def near(lat, lon):
        return s - 0.005 <= lat <= n + 0.005 and w - 0.01 <= lon <= e + 0.01

    t0 = time.time()
    stats = defaultdict(int)
    fp = osmium.FileProcessor(a.src).with_locations("flex_mem").with_areas() \
        .with_filter(osmium.filter.EmptyTagFilter())
    for o in fp:
        tags = dict(o.tags)
        if o.is_node():
            loc = o.location
            if not loc.valid() or not near(loc.lat, loc.lon):
                continue
            k = stop_kind(tags)
            # Goeteborg maps stops as stop_position nodes (tagged bus_stop / tram_stop) plus platform ways;
            # the nodes are the canonical points. GTFS stops replace these in milestone 2.
            if k and tags.get("public_transport") != "stop_area":
                x, z = xz(loc.lat, loc.lon)
                t = T(tile_of(x, z))
                if t:
                    t.stops.append(dict(kind=G.STOP_KINDS.index(k), name=tags.get("name"),
                                        ref=tags.get("local_ref") or tags.get("ref"), x=x, z=z, osm_id=o.id))
                    stats["stops"] += 1
        elif o.is_way():
            road, rail = road_of(tags), rail_of(tags)
            if not road and not rail:
                continue
            try:
                ll = [(nd.lat, nd.lon) for nd in o.nodes]
            except osmium.InvalidLocationError:
                continue
            if not any(near(*p) for p in ll):
                continue
            pts = [xz(*p) for p in ll]
            for key, run in split_line(pts):
                t = T(key)
                if not t:
                    continue
                if road:
                    t.roads.append(dict(road, pts=r2(run)))
                    stats["roads"] += 1
                if rail:
                    t.rails.append(dict(rail, pts=r2(run)))
                    stats["rails"] += 1
        elif o.is_area():
            b = building_of(tags)
            ak = None if b else area_kind(tags)
            if not b and not ak:
                continue
            try:
                polys = []
                for outer in o.outer_rings():
                    rings = [ring_xz(outer)] + [ring_xz(inner) for inner in o.inner_rings(outer)]
                    polys.append([r for r in rings if len(r) >= 3])
            except osmium.InvalidLocationError:
                continue
            if b:
                for rings in polys:
                    if not rings:
                        continue
                    c = centroid(rings[0])
                    t = T(tile_of(*c))
                    if t:
                        t.buildings.append(dict(b, rings=[r2(r) for r in rings]))
                        stats["buildings"] += 1
            else:
                kind = G.AREA_KINDS.index(ak)
                for rings in polys:
                    if not rings:
                        continue
                    xs = [p[0] for p in rings[0]]
                    zs = [p[1] for p in rings[0]]
                    for i in range(math.floor(min(xs) / TILE), math.floor(max(xs) / TILE) + 1):
                        for j in range(math.floor(min(zs) / TILE), math.floor(max(zs) / TILE) + 1):
                            t = T((i, j))
                            if not t:
                                continue
                            box = (i * TILE, j * TILE, (i + 1) * TILE, (j + 1) * TILE)
                            clipped = [clip_ring(r, *box) for r in rings]
                            if len(clipped[0]) < 3:
                                continue
                            t.areas.append(dict(kind=kind, name=tags.get("name"),
                                                rings=[r2(r) for r in clipped if len(r) >= 3]))
                            stats["areas"] += 1

    # heights: a 65 x 65 grid per tile from the elevation model (heights.py)
    from heights import tile_heights
    tile_heights(tiles, TILE, G.HN, G.AREA_KINDS.index("water"))

    os.makedirs(a.out, exist_ok=True)
    for old in os.listdir(a.out):
        if old.startswith("t_") and old.endswith(".bin"):
            os.remove(os.path.join(a.out, old))
            if os.path.exists(os.path.join(a.out, old + ".meta")):
                os.remove(os.path.join(a.out, old + ".meta"))
    index = []
    for key, t in sorted((k, v) for k, v in tiles.items() if v):
        name = f"t_{key[0]}_{key[1]}.bin"
        G.write(os.path.join(a.out, name), t)
        index.append(dict(i=key[0], j=key[1], file=name, roads=len(t.roads), buildings=len(t.buildings),
                          stops=len(t.stops)))
    with open(os.path.join(a.out, "index.json"), "w", encoding="utf-8") as f:
        json.dump(dict(version=G.VERSION, tile=TILE, origin_latlon=ORIGIN_LATLON, origin_sweref=[N0, E0],
                       crs="EPSG:3006", bbox=[s, w, n, e], tiles=index,
                       attribution="Map data (c) OpenStreetMap contributors, ODbL"), f, indent=1)
    print(f"{len(index)} tiles -> {a.out} in {time.time() - t0:.0f}s; " +
          ", ".join(f"{k} {v}" for k, v in sorted(stats.items())))


if __name__ == "__main__":
    main()
