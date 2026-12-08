"""Tram, bus and ferry lines from OSM route relations, for the vehicles in Unity.

Usage: python routes.py [--src data/raw/goteborg.osm.pbf] [--out <StreamingAssets/gbg>/routes.json]

Each route (one direction of one line) becomes:
  {"mode": "tram"|"bus"|"ferry", "ref": "6", "name": ..., "colour": "#rrggbb" or "",
   "x": [...], "z": [...],          shape in world metres (way members chained in order)
   "bridge": [0/1/2 per point],      1 where the way is a bridge (Unity runs the deck straight over it), 2 in a tunnel
   "off": [metres per point],        where the vehicle's centre runs, to the right of the shape (buses keep to the
                                     right-hand lane of two-way roads; 0 on one-way roads and tracks)
   "stops": [{"name":..., "d": metres along the shape, "bay": road half-width where the bus pulls into a bay}]}

The timetable is synthetic for now (a fixed headway per mode); GTFS from Trafiklab replaces it later.
"""
import argparse
import json
import math
import os
import re
import time

import osmium

from config import OUT_DIR, RAW_DIR, TILE
from tile import xz, road_of
import gbgtile as G

MODES = {"tram": "tram", "light_rail": "tram", "bus": "bus", "trolleybus": "bus", "ferry": "ferry"}


class Net:
    """Road or track network from the tiles, for filling gaps where a route relation is missing a way."""
    CAR = {"motorway", "trunk", "primary", "secondary", "tertiary", "unclassified", "residential",
           "living_street", "service", "other"}

    def __init__(self, tram):
        import glob
        import heapq  # noqa: F401
        import gbgtile as G
        self.adj, self.pos, self.grid, self.bgrid = {}, {}, {}, {}
        key = lambda p: (round(p[0] * 2), round(p[1] * 2))
        for f in glob.glob(os.path.join(OUT_DIR, "t_*.bin")):
            t = G.read(f)
            lines = [r["pts"] for r in t.rails if G.RAIL_KINDS[r["kind"]] in ("tram", "light_rail")] if tram else                 [r["pts"] for r in t.roads if G.ROAD_KINDS[r["kind"]] in self.CAR]
            for pts in lines:
                for p, q in zip(pts, pts[1:]):
                    a, b = key(p), key(q)
                    d = math.dist(p, q)
                    self.adj.setdefault(a, []).append((b, d))
                    self.adj.setdefault(b, []).append((a, d))
                    self.pos[a], self.pos[b] = p, q
            if not tram:
                for b in t.buildings:
                    if b["rings"] and len(b["rings"][0]) > 2 and b["type"] not in ("roof", "shelter", "carport"):
                        ring = b["rings"][0]
                        for c in {(int(x // 50), int(z // 50)) for x, z in ring}:
                            self.bgrid.setdefault(c, []).append(ring)
        for k, p in self.pos.items():
            self.grid.setdefault((int(p[0] // 50), int(p[1] // 50)), []).append(k)

    def built(self, p):
        """Whether p is inside a building outline."""
        for ring in self.bgrid.get((int(p[0] // 50), int(p[1] // 50)), ()):
            inside = False
            for (x0, z0), (x1, z1) in zip(ring, ring[1:] + ring[:1]):
                if (z0 > p[1]) != (z1 > p[1]) and p[0] < x0 + (p[1] - z0) * (x1 - x0) / (z1 - z0):
                    inside = not inside
            if inside:
                return True
        return False

    def nodes_near(self, p, reach):
        for i in range(int(p[0] // 50) - 1, int(p[0] // 50) + 2):
            for j in range(int(p[1] // 50) - 1, int(p[1] // 50) + 2):
                for k in self.grid.get((i, j), ()):
                    if math.dist(p, self.pos[k]) < reach:
                        yield k

    def near(self, p, reach=25):
        best, bk = reach, None
        for i in range(int(p[0] // 50) - 1, int(p[0] // 50) + 2):
            for j in range(int(p[1] // 50) - 1, int(p[1] // 50) + 2):
                for k in self.grid.get((i, j), ()):
                    d = math.dist(p, self.pos[k])
                    if d < best:
                        best, bk = d, k
        return bk

    def path(self, p, q):
        """Shortest path along the network from near p to near q, or None."""
        import heapq
        a, b = self.near(p), self.near(q)
        if a is None or b is None:
            return None
        goal = self.pos[b]
        limit = 3 * math.dist(p, q) + 200
        dist, prev, heap = {a: 0.0}, {}, [(math.dist(self.pos[a], goal), 0.0, a)]
        while heap:
            _, d, k = heapq.heappop(heap)
            if k == b:
                out = [self.pos[k]]
                while k in prev:
                    k = prev[k]
                    out.append(self.pos[k])
                return out[::-1]
            if d > dist.get(k, 1e18) or d > limit:
                continue
            for m, l in self.adj.get(k, ()):
                nd = d + l
                if nd < dist.get(m, 1e18):
                    dist[m], prev[m] = nd, k
                    heapq.heappush(heap, (nd + math.dist(self.pos[m], goal), nd, m))
        return None


NETS = {}


def chain(ways, mode="bus"):
    """Join ordered way geometries into one polyline, flipping ways to match their neighbours. Where the
    relation is missing a way (the next way starts more than 30 m away), the gap is filled along the tiled
    road or track network when that finds a path."""
    out, flags, offs = [], [], []
    for k, (pts, br, off) in enumerate(ways):
        if len(pts) < 2:
            continue
        if not out:
            # orient the first way towards the second
            if k + 1 < len(ways) and ways[k + 1][0]:
                nxt = ways[k + 1][0]
                if min(math.dist(pts[0], nxt[0]), math.dist(pts[0], nxt[-1])) < \
                        min(math.dist(pts[-1], nxt[0]), math.dist(pts[-1], nxt[-1])):
                    pts = pts[::-1]
            out, flags, offs = list(pts), [br] * len(pts), [off] * len(pts)
            continue
        last = out[-1]
        if len(pts) > 3 and math.dist(pts[0], pts[-1]) < .5:
            # a closed way (a roundabout): only the arc from where the route comes in to where it leaves, in the
            # way's own direction (the direction of traffic), not the whole ring
            ring = pts[:-1]
            i = min(range(len(ring)), key=lambda q: math.dist(ring[q], last))
            nxt = ways[k + 1][0] if k + 1 < len(ways) and ways[k + 1][0] else None
            if nxt:
                j = min(range(len(ring)), key=lambda q: min(math.dist(ring[q], nxt[0]), math.dist(ring[q], nxt[-1])))
            else:
                j = (i - 1) % len(ring)
            arc = [ring[i]]
            q = i
            while q != j:
                q = (q + 1) % len(ring)
                arc.append(ring[q])
            pts = arc if len(arc) > 1 else [ring[i], ring[(i + 1) % len(ring)]]
        elif math.dist(last, pts[-1]) < math.dist(last, pts[0]):
            pts = pts[::-1]
        start = 1 if math.dist(last, pts[0]) < 0.5 else 0
        if math.dist(last, pts[0]) > 30 and mode in ("bus", "tram"):
            if mode not in NETS:
                NETS[mode] = Net(mode == "tram")
            fill = NETS[mode].path(last, pts[0])
            fl = sum(math.dist(p, q) for p, q in zip([last] + (fill or []), (fill or []) + [pts[0]]))
            if fill and fl > 1.6 * math.dist(last, pts[0]) + 40:
                fill = None  # a detour, not the missing piece: leave the straight join
            if fill:
                inner = [p for p in fill if math.dist(p, last) > 1 and math.dist(p, pts[0]) > 1]
                out += inner
                flags += [0] * len(inner)
                offs += [off] * len(inner)
                print(f"  gap of {math.dist(last, pts[0]):.0f} m filled along the network ({fl:.0f} m)")
        out += pts[start:]
        flags += [br] * (len(pts) - start)
        offs += [off] * (len(pts) - start)
    return out, flags, offs


def developed(tiles_dir):
    """The built tiles (i, j), from the tile index next to routes.json."""
    with open(os.path.join(tiles_dir, "index.json"), encoding="utf-8") as f:
        return {(e["i"], e["j"]) for e in json.load(f)["tiles"]}


def inside(p, tiles, margin=60.0):
    """Whether p and everything within 'margin' metres of it (on a square) lies on built tiles."""
    return all((math.floor((p[0] + dx) / TILE), math.floor((p[1] + dz) / TILE)) in tiles
               for dx in (-margin, 0, margin) for dz in (-margin, 0, margin))


def clip_to_built(shape, br, lane, stop_pts, tiles):
    """Keep a route on the built map. A route that leaves it is cut to its stretch on the map with the most stops,
    and at each cut end it turns round and runs back over that stretch (the reversal becomes a turning loop),
    so vehicles and riders never drive off the edge. Returns (shape, br, lane, back_start, back_end), or None
    when no stretch is on the map; back_start/back_end say whether the start or end was mirrored."""
    ins = [inside(p, tiles) for p in shape]
    if all(ins):
        return shape, br, lane, False, False
    runs, k = [], 0
    while k < len(shape):
        if not ins[k]:
            k += 1
            continue
        j = k
        while j + 1 < len(shape) and ins[j + 1]:
            j += 1
        runs.append((k, j))
        k = j + 1

    def score(run):
        a, b = run
        pts = shape[a:b + 1]
        n = sum(1 for q in stop_pts if min(math.dist(q, p) for p in pts[::2] or pts) < 40)
        return n, sum(math.dist(p, q) for p, q in zip(pts, pts[1:]))
    if not runs:
        return None
    a, b = max(runs, key=score)
    if score((a, b))[0] < 2:
        return None
    sh, bb, ln = shape[a:b + 1], br[a:b + 1], lane[a:b + 1]
    back_start, back_end = a > 0, b < len(shape) - 1
    if back_end:  # out to the edge and back again (the reversed copy keeps each point's offset: right of travel)
        sh, bb, ln = sh + sh[-2::-1], bb + bb[-2::-1], ln + ln[-2::-1]
    if back_start:
        n = b - a + 1
        first = (sh[:n][::-1], bb[:n][::-1], ln[:n][::-1])
        sh, bb, ln = first[0][:-1] + sh, first[1][:-1] + bb, first[2][:-1] + ln
    return sh, bb, ln, back_start, back_end


def turn_loops(shape, br, lane, R=8.0, L=14.0):
    """Where a bus route doubles back on itself (OSM maps a terminal or a turning place as in and out along the
    same way), the bus would spin on the spot. Replace each such reversal with a turning loop: from its lane
    L metres before the end, round a circle of radius R a little beyond it (turning left), and back into the
    lane the other way. The loop's points carry their own position (no lane offset)."""
    k, n_loops = 1, 0
    while k < len(shape) - 1:
        a = (shape[k][0] - shape[k - 1][0], shape[k][1] - shape[k - 1][1])
        b = (shape[k + 1][0] - shape[k][0], shape[k + 1][1] - shape[k][1])
        la, lb = math.hypot(*a), math.hypot(*b)
        if la < .5 or lb < .5 or (a[0] * b[0] + a[1] * b[1]) / la / lb > -.9:
            k += 1
            continue
        P = shape[k]
        d = (a[0] / la, a[1] / la)
        right = (d[1], -d[0])
        i, acc = k, 0.0
        while i > 0 and acc < L:
            acc += math.dist(shape[i - 1], shape[i])
            i -= 1
        j, acc = k, 0.0
        while j < len(shape) - 1 and acc < L:
            acc += math.dist(shape[j], shape[j + 1])
            j += 1
        oi, oj = lane[i][0], lane[j][0]
        S = (shape[i][0] + right[0] * oi, shape[i][1] + right[1] * oi)
        E = (shape[j][0] - right[0] * oj, shape[j][1] - right[1] * oj)  # going back, its right is our left
        C = (P[0] + d[0] * R * .3, P[1] + d[1] * R * .3)

        def tangent(Q, leaving):
            # the angle on the circle where a left-turning (anticlockwise) path meets the line from or to Q
            best, phi = 1e9, 0.0
            for q in range(3600):
                f = q * math.tau / 3600
                T = (C[0] + R * math.cos(f), C[1] + R * math.sin(f))
                t = (-math.sin(f), math.cos(f))  # direction of travel at T
                v = (Q[0] - T[0], Q[1] - T[1]) if leaving else (T[0] - Q[0], T[1] - Q[1])
                lv = math.hypot(*v)
                if lv < 1e-6 or (v[0] * t[0] + v[1] * t[1]) <= 0:
                    continue
                cr = abs(v[0] * t[1] - v[1] * t[0]) / lv
                if cr < best:
                    best, phi = cr, f
            return phi

        f1, f2 = tangent(S, False), tangent(E, True)
        if f2 <= f1:
            f2 += math.tau
        steps = max(4, int((f2 - f1) * R / 2))
        loop = [(C[0] + R * math.cos(f1 + (f2 - f1) * q / steps), C[1] + R * math.sin(f1 + (f2 - f1) * q / steps))
                for q in range(steps + 1)]
        shape[i + 1:j] = loop
        br[i + 1:j] = [0] * len(loop)
        lane[i + 1:j] = [(0.0, 0.0, lane[i][2])] * len(loop)
        k = i + 1 + len(loop)
        n_loops += 1
    return n_loops


def round_corners(shape, br, lane, R=12.0, min_deg=20.0):
    """Round a bus route's sharp corners (street corners are single points in OSM) with an arc of radius R, or
    a tighter one where the pieces either side are short (each tangent at most 45 % of its piece), so a bus
    turns over a few seconds rather than in an instant. A corner on a bridge or in a tunnel is left alone."""
    k, n = 1, 0
    while k < len(shape) - 1:
        p0, p1, p2 = shape[k - 1], shape[k], shape[k + 1]
        a = (p1[0] - p0[0], p1[1] - p0[1])
        b = (p2[0] - p1[0], p2[1] - p1[1])
        la, lb = math.hypot(*a), math.hypot(*b)
        if la < .3 or lb < .3 or br[k]:
            k += 1
            continue
        ua, ub = (a[0] / la, a[1] / la), (b[0] / lb, b[1] / lb)
        turn = math.acos(max(-1.0, min(1.0, ua[0] * ub[0] + ua[1] * ub[1])))
        if math.degrees(turn) < min_deg or math.degrees(turn) > 170:
            k += 1
            continue
        tl = min(R * math.tan(turn / 2), .45 * la, .45 * lb)
        r = tl / math.tan(turn / 2)
        A = (p1[0] - ua[0] * tl, p1[1] - ua[1] * tl)
        left = ua[0] * ub[1] - ua[1] * ub[0] > 0  # anticlockwise (x east, z north) is a left turn
        nrm = (-ua[1], ua[0]) if left else (ua[1], -ua[0])
        C = (A[0] + nrm[0] * r, A[1] + nrm[1] * r)
        f0 = math.atan2(A[1] - C[1], A[0] - C[0])
        steps = max(2, math.ceil(math.degrees(turn) / 15), int(turn * r / 2) + 1)
        arc = [(C[0] + r * math.cos(f0 + (turn if left else -turn) * q / steps),
                C[1] + r * math.sin(f0 + (turn if left else -turn) * q / steps)) for q in range(steps + 1)]
        shape[k:k + 1] = arc
        br[k:k + 1] = [br[k]] * len(arc)
        lane[k:k + 1] = [lane[k]] * len(arc)
        k += len(arc)
        n += 1
    return n


BAY_FROM = 3000  # metres from Brunnsparken: outside the inner city, buses on two-way main roads pull into a bay
BAY_CORE = 1200  # inside this (Inom Vallgraven, Nordstan, Centralen) no bay is guessed at all
BAY_KINDS = {"trunk", "primary", "secondary", "tertiary", "unclassified"}
BAY_IN, BAY_OUT, BAY_W = -36.0, 18.0, 3.2  # Transit.BayIn/BayOut: 16 m taper, the bus, 14 m taper; 3.2 m wide


def at(shape, cum, d):
    """Point and unit direction of the shape at distance d."""
    import bisect
    d = min(max(d, 0.0), cum[-1])
    k = min(max(bisect.bisect_right(cum, d) - 1, 0), len(shape) - 2)
    (x0, z0), (x1, z1) = shape[k], shape[k + 1]
    l = cum[k + 1] - cum[k] or 1e-6
    t = (d - cum[k]) / l
    return (x0 + (x1 - x0) * t, z0 + (z1 - z0) * t), ((x1 - x0) / l, (z1 - z0) * 1 / l)


def mapped_bay(p, dirn, tagged_nodes, tagged_ways):
    """What OSM says about a bus bay at a stop at p for a bus heading dirn: True, False or None (not mapped).
    bus_bay=right|left on a road is relative to the way's direction; on a stop node any value but no is a bay."""
    for q, v in tagged_nodes.get((int(p[0] // 50), int(p[1] // 50)), ()):
        if math.dist(p, q) < 30:
            return v != "no"
    for pts, v in tagged_ways.get((int(p[0] // 50), int(p[1] // 50)), ()):
        for a, b in zip(pts, pts[1:]):
            l = math.dist(a, b)
            if l < .1:
                continue
            ux, uz = (b[0] - a[0]) / l, (b[1] - a[1]) / l
            t = max(0.0, min(l, (p[0] - a[0]) * ux + (p[1] - a[1]) * uz))
            if math.dist(p, (a[0] + ux * t, a[1] + uz * t)) < 8 and abs(ux * dirn[0] + uz * dirn[1]) > .8:
                same = ux * dirn[0] + uz * dirn[1] > 0
                return v == "both" or (v == "right" and same) or (v == "left" and not same)
    return None


def bay_blocked(net, shape, cum, br, dd, hw, room):
    """Why a bus bay at dd can't be built, or None: it would cross a bridge or tunnel, a side road or driveway
    leaving to the right would cut through it, or (room) a building stands where the bay and its pavement go."""
    k0 = next(k for k in range(len(cum)) if cum[k] >= dd + BAY_IN - 1e-6) if dd + BAY_IN > 0 else 0
    for k in range(max(0, k0 - 1), len(cum)):
        if cum[k] > dd + BAY_OUT + 1:
            break
        if br[k]:
            return "bridge"
    for x in range(int(BAY_IN), int(BAY_OUT) + 1, 3):
        c, (ux, uz) = at(shape, cum, dd + x)
        rx, rz = uz, -ux  # right of the direction of travel
        for key in net.nodes_near(c, hw + 2):
            q = net.pos[key]
            for m, _ in net.adj.get(key, ()):
                v = (net.pos[m][0] - q[0], net.pos[m][1] - q[1])
                l = math.hypot(*v)
                if l > .5 and (v[0] * rx + v[1] * rz) / l > .5:
                    return "junction"
        if room:
            for w in (hw + 1.5, hw + BAY_W, hw + BAY_W + 2.5):
                if net.built((c[0] + rx * w, c[1] + rz * w)):
                    return "no room"
    return None


def lane_of(tags):
    """(offset, bay) for a way: where a bus runs, metres to the right of the way's centre line (the middle of the
    right-hand lane on a two-way road, 0 on a one-way road), and the road's half-width where a stop on it gets a
    bus bay (0 for none)."""
    rd = road_of(tags)
    if not rd:
        return 0.0, 0.0, 0.0
    kind = G.ROAD_KINDS[rd["kind"]]
    oneway = rd["flags"] & G.F_ONEWAY or tags.get("junction") in ("roundabout", "circular")
    w = rd["width"]
    if oneway:
        lanes = rd["lanes"] or max(1, round(w / 3.4))
        return (max(0.0, w * .5 - w / lanes * .5) if lanes > 1 else 0.0), 0.0, w * .5
    lanes = rd["lanes"] if rd["lanes"] >= 2 else 2
    off = max(1.4, min(w * .5 - w / lanes * .5, 3.2))
    return off, (w * .5 if kind in BAY_KINDS else 0.0), w * .5


def project(shape, cum, p, from_d, to_d=float("inf")):
    """Distance along the shape of the point nearest to p, searching forward from from_d (up to to_d)."""
    best, bd = from_d, float("inf")
    for k in range(len(shape) - 1):
        if cum[k + 1] < from_d - 1:
            continue
        if cum[k] > to_d:
            break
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
    tagged_nodes, tagged_ways = {}, {}  # bus_bay=* on stops and on roads, by 50 m cell
    fp = osmium.FileProcessor(a.src, osmium.osm.NODE | osmium.osm.WAY).with_locations("flex_mem")
    for o in fp:
        bb = o.tags.get("bus_bay")
        if bb in ("right", "left", "both", "no", "yes"):
            try:
                if o.is_node() and o.location.valid():
                    q = xz(o.location.lat, o.location.lon)
                    tagged_nodes.setdefault((int(q[0] // 50), int(q[1] // 50)), []).append((q, bb))
                elif o.is_way() and o.tags.get("highway"):
                    pts = [xz(nd.lat, nd.lon) for nd in o.nodes]
                    for c in {(int(x // 50) + i, int(z // 50) + j) for x, z in pts for i in (-1, 0, 1) for j in (-1, 0, 1)}:
                        tagged_ways.setdefault(c, []).append((pts, "both" if bb == "yes" else bb))
            except osmium.InvalidLocationError:
                pass
        if o.is_node() and o.id in need_n and o.location.valid():
            nodes[o.id] = (xz(o.location.lat, o.location.lon), o.tags.get("name", ""))
        elif o.is_way() and o.id in need_w:
            try:
                geo[o.id] = ([xz(nd.lat, nd.lon) for nd in o.nodes],
                             1 if o.tags.get("bridge", "no") != "no" else 2 if o.tags.get("tunnel", "no") not in ("no", "building_passage") else 0,
                             lane_of(dict(o.tags)))
            except osmium.InvalidLocationError:
                pass
            if o.tags.get("name"):
                wname[o.id] = o.tags.get("name")

    if "bus" not in NETS:
        NETS["bus"] = Net(False)
    from collections import Counter
    tally = Counter()
    print(f"bus_bay tags: {sum(map(len, tagged_nodes.values()))} stops")
    out = []
    tiles = developed(os.path.dirname(a.out))
    for r in rels:
        ways = [geo[w] for w in r["ways"] if w in geo]
        if len(ways) < 2:
            continue
        if r["mode"] != "bus":
            ways = [(p, b, (0.0, 0.0, 0.0)) for p, b, _ in ways]
        shape, br, lane = chain(ways, r["mode"])
        seq = [(si, nid, 1, 1) for si, nid in enumerate(r["stops"])]
        cut = clip_to_built(shape, br, lane, [nodes[i][0] for i in r["stops"] if i in nodes], tiles)
        if cut is None:
            tally["off the map"] += 1
            continue
        shape, br, lane, back_start, back_end = cut
        if back_start or back_end:
            tally["turned at the map edge"] += 1
            S = [(si, nid) for si, nid, _, _ in seq]
            legs = [S[:0:-1]] if back_start else []
            legs += [S] + ([S[-2::-1]] if back_end else [])
            seq = [(si, nid, q + 1, len(legs)) for q, leg in enumerate(legs) for si, nid in leg]
            if r["mode"] != "bus":
                turn_loops(shape, br, lane, R=14.0, L=20.0)
        if r["mode"] == "bus":
            tally["turning loops"] += turn_loops(shape, br, lane)
            tally["rounded corners"] += round_corners(shape, br, lane)
        offs = [o for o, _, _ in lane]
        if len(shape) < 2:
            continue
        cum = [0.0]
        for p, q in zip(shape, shape[1:]):
            cum.append(cum[-1] + math.dist(p, q))
        stops, d = [], 0.0
        pnames = [(nodes[i][1] if t == "n" and i in nodes else wname.get(i, "")) for t, i in r["plats"]]
        for si, nid, leg, n_legs in seq:
            if nid not in nodes:
                continue
            p, name = nodes[nid]
            if not name and si < len(pnames):
                name = pnames[si]
            dd, off = project(shape, cum, p, d, cum[-1] * leg / n_legs + 80)  # within its own leg
            if off > 60:
                continue  # stop not on this shape (bad relation); skip it
            if stops and stops[-1]["name"] == name and dd - stops[-1]["d"] < 400:
                continue  # the same stop again round a turnaround at the map edge: it stops there once
            d = dd
            st = dict(name=name, d=round(dd, 1))
            k = min(range(len(shape)), key=lambda q: abs(cum[q] - dd))
            if r["mode"] == "bus" and 40 < dd < cum[-1] - 30 and lane[k][2] > 0:
                c, dirn = at(shape, cum, dd)
                said = mapped_bay(p, dirn, tagged_nodes, tagged_ways)
                if said is None:
                    said = mapped_bay(c, dirn, tagged_nodes, tagged_ways)
                far = math.hypot(*c)
                if said is False:
                    tally["mapped no"] += 1
                elif said:
                    why = bay_blocked(NETS["bus"], shape, cum, br, dd, lane[k][2], False)
                    tally["mapped, " + (why or "built")] += 1
                    if why != "bridge":
                        st["bay"] = round(lane[k][2], 2)
                elif lane[k][1] > 0 and far > BAY_CORE:
                    why = bay_blocked(NETS["bus"], shape, cum, br, dd, lane[k][1], far < BAY_FROM)
                    tally[("inner, " if far < BAY_FROM else "outer, ") + (why or "built")] += 1
                    if not why:
                        st["bay"] = round(lane[k][1], 2)
            stops.append(st)
        if len(stops) < 2:
            continue
        iv = re.match(r"\s*(\d+)", r["interval"] or "")
        out.append(dict(mode=r["mode"], ref=r["ref"], name=r["name"], colour=r["colour"], to=r["to"],
                        interval=int(iv.group(1)) if iv else 0,
                        x=[round(p[0], 1) for p in shape], z=[round(p[1], 1) for p in shape], bridge=br,
                        off=[round(o, 2) for o in offs],
                        length=round(cum[-1], 1), stops=stops))
    out.sort(key=lambda r: (r["mode"], r["ref"].zfill(4), r["name"]))
    with open(a.out, "w", encoding="utf-8") as f:
        json.dump(dict(routes=out), f, ensure_ascii=False, separators=(",", ":"))
    print("bus bays (stop calls): " + ", ".join(f"{k} {v}" for k, v in sorted(tally.items())))
    by = {}
    for r in out:
        by[r["mode"]] = by.get(r["mode"], 0) + 1
    print(f"{len(out)} routes ({by}) -> {a.out} ({os.path.getsize(a.out) / 1e6:.1f} MB) in {time.time() - t0:.0f}s")


if __name__ == "__main__":
    main()
