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
from config import LONG_RAIL, CENTER_BBOX, CORRIDORS, KOMMUN_BBOX, KOMMUN_RELATION, ORIGIN_LATLON, OUT_DIR, RAW_DIR, TILE
from sweref import to_sweref

N0, E0 = to_sweref(*ORIGIN_LATLON)


def xz(lat, lon):
    n, e = to_sweref(lat, lon)
    return (e - E0, n - N0)


# ---------------------------------------------------------------- tag helpers
ROAD_WIDTH = dict(motorway=12, trunk=10, primary=9, secondary=8, tertiary=7, unclassified=6, residential=6,
                  living_street=5, service=4, pedestrian=6, footway=2.5, cycleway=2.5, path=2, steps=2.5,
                  track=3, other=4)
# least width of two-way streets that cars and buses use, and of one-way ones (#30)
MIN_WIDTH = dict(primary=9, secondary=8, tertiary=7.5, unclassified=6.5, residential=6.5, living_street=5.5)
MIN_ONEWAY = 3.6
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
    # roads being rebuilt keep their kind: buses and trams are already routed over them in OSM, and around
    # Hisingsbron and Bergslagsgatan the new streets are in use or open this winter
    if hw == "construction" and ROAD_ALIAS.get(tags.get("construction"), tags.get("construction")) in G.ROAD_KINDS[1:10]:
        hw = tags.get("construction")
    if not hw or hw in SKIP_HIGHWAY or tags.get("area") == "yes":
        return None
    kind = ROAD_ALIAS.get(hw, hw)
    if kind not in G.ROAD_KINDS:
        kind = "other"
    lanes = int(num(tags.get("lanes"), 0) or 0)
    width = num(tags.get("width")) or (lanes * 3.25 if lanes and kind not in ("footway", "cycleway", "path") else None) \
        or ROAD_WIDTH[kind]
    # roundabouts are one-way even where the way carries no oneway tag
    ring = tags.get("junction") in ("roundabout", "circular") and tags.get("oneway") != "no"
    # a little room for vehicles to pass: two-way streets get at least two lanes they fit in, one-way at least one
    oneway = tags.get("oneway") in ("yes", "1", "-1") or hw in ("motorway", "motorway_link") or ring
    if kind in MIN_WIDTH:
        width = max(width, MIN_ONEWAY if oneway else MIN_WIDTH[kind])
    flags = (G.F_BRIDGE if tags.get("bridge", "no") != "no" else 0) \
        | (G.F_TUNNEL if tags.get("tunnel", "no") not in ("no", "building_passage") else 0) \
        | (G.F_ONEWAY if tags.get("oneway") in ("yes", "1", "-1") or hw in ("motorway", "motorway_link") or ring else 0) \
        | (G.F_ROUNDABOUT if ring else 0) \
        | (G.F_INDOOR if hw == "corridor" or tags.get("indoor", "no") != "no" or tags.get("covered") == "yes" else 0)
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


def train_platform(tags):
    """A railway platform for trains (not a tram or bus stop's platform, which stays at street level)."""
    if tags.get("highway") == "platform" or tags.get("disused:railway") or tags.get("abandoned:railway"):
        return False
    if tags.get("train") != "yes" and ("yes" in (tags.get("tram"), tags.get("bus"), tags.get("light_rail"))):
        return False
    return tags.get("railway") == "platform" or (tags.get("public_transport") == "platform" and tags.get("train") == "yes")


def buffer_line(pts, half):
    """A polyline widened to a closed ring, half a width either side (mitred, capped square)."""
    if len(pts) < 2:
        return []
    left, right = [], []
    for k, (x, z) in enumerate(pts):
        dirs = []
        if k > 0:
            dirs.append((x - pts[k - 1][0], z - pts[k - 1][1]))
        if k + 1 < len(pts):
            dirs.append((pts[k + 1][0] - x, pts[k + 1][1] - z))
        nx = nz = 0.0
        for dx, dz in dirs:
            l = math.hypot(dx, dz) or 1
            nx, nz = nx - dz / l, nz + dx / l
        l = math.hypot(nx, nz) or 1
        nx, nz = nx / l, nz / l
        # mitre: keep the edge half a width from both segments, up to twice that at sharp bends
        if len(dirs) == 2:
            dx, dz = dirs[0]; l0 = math.hypot(dx, dz) or 1
            cos = max(0.5, abs(nx * -dz / l0 + nz * dx / l0))
            nx, nz = nx / cos, nz / cos
        left.append((x + nx * half, z + nz * half))
        right.append((x - nx * half, z - nz * half))
    return left + right[::-1]


def area_kind(tags):
    if train_platform(tags):
        return "platform"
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
    if (not b or b == "no") and tags.get("amenity") == "fountain":
        # fountain basins (Poseidonbrunnen): Unity builds a stone rim around water
        return dict(type="fountain", height=0.5, min_height=0.0, levels=0, roof=G.ROOF_KINDS.index("flat"), year=0,
                    street=None, housenumber=None, name=tags.get("name"))
    if not b or b == "no":
        return None
    if tags.get("shop") == "mall":
        b = "mall"  # shopping centres get an indoor mall in Unity
    if tags.get("amenity") == "shelter" or b == "shelter":
        # bus and tram shelters are mapped as buildings; Unity builds them as glass and steel, not as a house
        b = "shelter"
        return dict(type=b, height=2.6, min_height=0.0, levels=1, roof=G.ROOF_KINDS.index("flat"), year=0,
                    street=None, housenumber=None, name=tags.get("name"))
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


POI_KEYS = ("shop", "amenity", "tourism", "leisure", "craft", "office")
POI_SKIP = {"parking", "bench", "waste_basket", "bicycle_parking", "recycling", "post_box", "vending_machine", "toilets",
            "parking_entrance", "telephone", "atm", "charging_station", "taxi", "drinking_water", "clock", "fountain",
            "shelter", "loading_dock", "motorcycle_parking", "grit_bin", "waste_disposal", "parcel_locker", "bicycle_rental",
            "artwork", "information", "picnic_table", "viewpoint", "playground", "pitch", "park", "garden", "yes", "mall"}


def control_of(tags):
    """Traffic lights and pedestrian crossings, for the cars in Unity: "highway=traffic_signals" (a signal for cars,
    at a junction or a crossing), "crossing=traffic_signals" (a pedestrian crossing with lights) and
    "crossing=zebra" (a marked crossing where cars give way to people on foot; Swedish övergångsställe)."""
    hw, cr = tags.get("highway"), tags.get("crossing")
    kind = None
    if hw == "traffic_signals":
        kind = "highway=traffic_signals"
    elif hw == "crossing" or tags.get("footway") == "crossing":
        if cr == "traffic_signals":
            kind = "crossing=traffic_signals"
        elif cr in ("zebra", "marked", "uncontrolled") or tags.get("crossing_ref") == "zebra" or                 tags.get("crossing:markings") in ("zebra", "yes", "ladder"):
            kind = "crossing=zebra"
    return dict(kind=kind, name="", level=0) if kind else None


def poi_of(tags):
    """Named businesses and places you can go into: 'shop=clothes', 'amenity=cafe', ..."""
    if not tags.get("name") or tags.get("disused") or tags.get("building") and not any(k in tags for k in POI_KEYS):
        return None
    for k in POI_KEYS:
        v = tags.get(k)
        if v and v not in POI_SKIP:
            lv = num((tags.get("level") or "0").split(";")[0], 0)
            return dict(kind=f"{k}={v}", name=tags["name"], level=int(max(-9, min(9, lv))))
    return None


def tree_kind(tags):
    """'tree' or 'tree=needle' (pines and spruces)."""
    lt = tags.get("leaf_type", "")
    return "tree=needle" if lt == "needleleaved" or "Pinus" in tags.get("genus", "") or "Picea" in tags.get("genus", "") else "tree"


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
    t = 0 if l2 == 0 else max(0.0, min(1.0, ((p[0] - a[0]) * dx + (p[1] - a[1]) * dz) / l2))
    return math.hypot(a[0] + dx * t - p[0], a[1] + dz * t - p[1])


def r2(pts):
    return [(round(x, 2), round(z, 2)) for x, z in pts]


# ---------------------------------------------------------------- main
def kommun_rings(src, rel_id):
    """Outer rings (x, z) of the municipality boundary relation, chained from its member ways."""
    ways = []
    for o in osmium.FileProcessor(src, osmium.osm.RELATION):
        if o.id == rel_id:
            ways = [m.ref for m in o.members if m.type == "w" and m.role in ("outer", "")]
            break
    need, geo = set(ways), {}
    for o in osmium.FileProcessor(src, osmium.osm.NODE | osmium.osm.WAY).with_locations("flex_mem"):
        if o.is_way() and o.id in need:
            geo[o.id] = [xz(nd.lat, nd.lon) for nd in o.nodes if nd.location.valid()]
    parts = [geo[w] for w in ways if geo.get(w)]
    rings = []
    while parts:
        ring = parts.pop(0)
        while math.dist(ring[0], ring[-1]) > 1 and parts:
            k = min(range(len(parts)), key=lambda q: min(math.dist(ring[-1], parts[q][0]), math.dist(ring[-1], parts[q][-1])))
            nxt = parts.pop(k)
            if math.dist(ring[-1], nxt[-1]) < math.dist(ring[-1], nxt[0]):
                nxt = nxt[::-1]
            ring += nxt[1:]
        rings.append(ring)
    return rings


def inside_rings(rings, p):
    inside = False
    for ring in rings:
        for (x0, z0), (x1, z1) in zip(ring, ring[1:] + ring[:1]):
            if (z0 > p[1]) != (z1 > p[1]) and p[0] < x0 + (p[1] - z0) * (x1 - x0) / (z1 - z0):
                inside = not inside
    return inside


def kommun_tiles(src, rel_id, margin=200.0):
    """Tiles that touch the municipality (sampled on a grid reaching 'margin' metres past each tile's edge)."""
    rings = kommun_rings(src, rel_id)
    xs = [x for r in rings for x, _ in r]; zs = [z for r in rings for _, z in r]
    i0, j0 = tile_of(min(xs) - margin, min(zs) - margin)
    i1, j1 = tile_of(max(xs) + margin, max(zs) + margin)
    steps = [-margin + (TILE + 2 * margin) * q / 6 for q in range(7)]
    out = set()
    for i in range(i0, i1 + 1):
        for j in range(j0, j1 + 1):
            if any(inside_rings(rings, (i * TILE + u, j * TILE + v)) for u in steps for v in steps):
                out.add((i, j))
    print(f"municipality: {len(rings)} rings, {len(out)} tiles touch it")
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--src", default=os.path.join(RAW_DIR, "goteborg.osm.pbf"))
    ap.add_argument("--bbox", default=",".join(map(str, CENTER_BBOX)))
    ap.add_argument("--out", default=OUT_DIR)
    ap.add_argument("--no-corridors", action="store_true", help="only the bbox, not config.CORRIDORS")
    ap.add_argument("--kommun", action="store_true", help="every tile touching Göteborg municipality (not --bbox)")
    ap.add_argument("--rail", action="store_true",
                    help="only the strip along config.LONG_RAIL (rail.py, extract.py first): adds those tiles, keeps the rest")
    a = ap.parse_args()
    existing = {}
    if a.rail:
        import rail
        line = rail.load()
        if a.src == ap.get_default("src"):
            a.src = os.path.join(RAW_DIR, f"rail-{LONG_RAIL}.osm.pbf")
        lats, lons = [p[0] for p in line["pts"]], [p[1] for p in line["pts"]]
        a.bbox = f"{min(lats) - .03},{min(lons) - .05},{max(lats) + .03},{max(lons) + .05}"
        a.no_corridors = True
        with open(os.path.join(a.out, "index.json"), encoding="utf-8") as f:
            existing = {(e["i"], e["j"]): e for e in json.load(f)["tiles"]}
    if a.kommun:
        a.bbox = ",".join(map(str, KOMMUN_BBOX))
    s, w, n, e = (float(v) for v in a.bbox.split(","))

    if a.rail:
        wanted = rail.strip_tiles() - set(existing)
        print(f"rail strip: {len(wanted)} new tiles beside {len(existing)} on disk")
    elif a.kommun:
        wanted = kommun_tiles(a.src, KOMMUN_RELATION)
    else:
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
    def add_area(kind, tags, rings):
        """An area cut to the tiles it covers."""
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
                if a.rail and G.AREA_KINDS[kind] == "water":  # the whole shore, for the area's one water level (strip.py)
                    ring = rings[0]
                    t.areas[-1]["shore"] = ring[::max(1, len(ring) // 200)]
                stats["areas"] += 1

    for o in fp:
        tags = dict(o.tags)
        if o.is_node():
            loc = o.location
            if not loc.valid() or not near(loc.lat, loc.lon):
                continue
            q = poi_of(tags)
            if not q and tags.get("tourism") == "artwork" and tags.get("artwork_type") in ("statue", "sculpture", "bust"):
                # statues stand on their own: Unity builds a bronze figure on a plinth, not a shop door
                q = dict(kind="artwork=" + tags["artwork_type"], name=tags.get("name") or "", level=0)
            if not q and tags.get("natural") == "tree":
                q = dict(kind=tree_kind(tags), name="", level=0)
            if not q:
                q = control_of(tags)
            if q:
                x, z = xz(loc.lat, loc.lon)
                t = T(tile_of(x, z))
                if t:
                    t.pois.append(dict(q, x=x, z=z, flags=0))
                    stats["pois"] += 1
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
        elif o.is_way() and tags.get("natural") == "tree_row":
            # a row of street trees: one every 9 m along it
            try:
                pts = [xz(nd.lat, nd.lon) for nd in o.nodes]
            except osmium.InvalidLocationError:
                continue
            kind, carry = tree_kind(tags), 0.0
            for (x0, z0), (x1, z1) in zip(pts, pts[1:]):
                L = math.hypot(x1 - x0, z1 - z0)
                d = carry
                while d < L:
                    x, z = x0 + (x1 - x0) * d / L, z0 + (z1 - z0) * d / L
                    t = T(tile_of(x, z))
                    if t:
                        t.pois.append(dict(kind=kind, name="", level=0, x=x, z=z, flags=0))
                    d += 9
                carry = d - L
        elif o.is_way() and train_platform(tags) and o.nodes[0].ref != o.nodes[-1].ref:
            # a platform mapped as a line (its edge or middle): widened to a slab. Closed ones come as areas.
            try:
                pts = [xz(nd.lat, nd.lon) for nd in o.nodes]
            except osmium.InvalidLocationError:
                continue
            w = num(tags.get("width")) or 6.0
            ring = buffer_line(pts, min(max(w, 2.0), 15.0) / 2)
            if len(ring) >= 4:
                add_area(G.AREA_KINDS.index("platform"), tags, [ring])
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
            if road and road["flags"] & G.F_TUNNEL:
                # short underpasses (a footpath or a culvert road under an embankment) are not drawn as tunnels:
                # the game would stand full tunnel portals on the ground at both ends. Paths need 60 m, roads 25 m.
                ln = sum(math.dist(xz(*p), xz(*q)) for p, q in zip(ll, ll[1:]))
                small = G.ROAD_KINDS[road["kind"]] in ("footway", "path", "cycleway", "steps", "track", "pedestrian", "service")
                if ln < (60 if small else 25):
                    road["flags"] &= ~G.F_TUNNEL
            if road and tags.get("oneway") == "-1":
                pts = pts[::-1]  # one-way against the way's direction: store it in the driving direction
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
            pq = poi_of(tags)  # shops mapped as indoor rooms or as the building itself
            if not b and not ak and not pq:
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
                        if pq and b["type"] != "mall":
                            t.pois.append(dict(pq, x=c[0], z=c[1], flags=0))
                            stats["pois"] += 1
            elif not ak:
                for rings in polys:
                    if rings:
                        c = centroid(rings[0])
                        t = T(tile_of(*c))
                        if t:
                            t.pois.append(dict(pq, x=c[0], z=c[1], flags=0))
                            stats["pois"] += 1
            else:
                kind = G.AREA_KINDS.index(ak)
                for rings in polys:
                    if rings:
                        add_area(kind, tags, rings)

    # businesses inside a mall's outline are indoor shops: Unity puts them along the mall's corridors
    for t in tiles.values():
        if t is None:
            continue
        malls = [b["rings"][0] for b in t.buildings if b["type"] == "mall"]
        for q in t.pois:
            if any(inside(m, (q["x"], q["z"])) for m in malls):
                q["flags"] |= G.P_INDOOR

    # heights: a 65 x 65 grid per tile from the elevation model (heights.py)
    if a.rail:
        import strip
        strip.heights(tiles, TILE, G.HN, G.AREA_KINDS.index("water"), [xz(*p) for p in line["pts"]], a.out, skip=set(existing))
    else:
        from heights import tile_heights
        tile_heights(tiles, TILE, G.HN, G.AREA_KINDS.index("water"))

    os.makedirs(a.out, exist_ok=True)
    keep = {f"t_{k[0]}_{k[1]}.bin" for k, v in tiles.items() if v}
    for old in ([] if a.rail else os.listdir(a.out)):  # --rail adds tiles and keeps the others
        if old.startswith("t_") and old.endswith(".bin"):
            os.remove(os.path.join(a.out, old))
            # a tile written again keeps its .meta (Unity would otherwise give it a new GUID)
            if old not in keep and os.path.exists(os.path.join(a.out, old + ".meta")):
                os.remove(os.path.join(a.out, old + ".meta"))
    index = [e for k, e in sorted(existing.items()) if k not in tiles or not tiles[k]]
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
