"""Cut the OSM data along the long-distance rail line out of the Sweden extract, so tile.py can read a small file.

    python extract.py                    # data/raw/sweden-latest.osm.pbf -> data/raw/rail-<rel>.osm.pbf

Keeps every node within the strip tiles (rail.strip_tiles), every way with a node there, and every relation
with such a way. The ways and relations are kept whole (all their nodes and member ways), so lakes and forests
that only touch the strip still close.
"""
import argparse, os, time

import osmium

from config import LONG_RAIL, RAW_DIR, TILE
import rail


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--src", default=os.path.join(RAW_DIR, "sweden-latest.osm.pbf"))
    ap.add_argument("--rel", type=int, default=LONG_RAIL)
    a = ap.parse_args()
    out = os.path.join(RAW_DIR, f"rail-{a.rel}.osm.pbf")
    wanted = rail.strip_tiles(a.rel)
    t0 = time.time()
    from tile import xz

    # 1: nodes inside the strip
    inside = set()

    class P1(osmium.SimpleHandler):
        def node(self, n):
            x, z = xz(n.location.lat, n.location.lon)
            if (int(x // TILE), int(z // TILE)) in wanted:
                inside.add(n.id)
    P1().apply_file(a.src)
    print(f"{len(inside)} nodes in {len(wanted)} strip tiles ({time.time() - t0:.0f}s)")

    # 2: ways touching the strip, relations holding them; 3: the other member ways of those relations
    ways, rels = set(), set()

    class P2(osmium.SimpleHandler):
        def way(self, w):
            if any(n.ref in inside for n in w.nodes):
                ways.add(w.id)

        def relation(self, r):
            if any(m.type == "w" and m.ref in ways for m in r.members):
                rels.add(r.id)
    P2().apply_file(a.src)
    more = set()

    class P3(osmium.SimpleHandler):
        def relation(self, r):
            if r.id in rels:
                more.update(m.ref for m in r.members if m.type == "w")
    P3().apply_file(a.src)
    ways |= more
    print(f"{len(ways)} ways, {len(rels)} relations ({time.time() - t0:.0f}s)")

    # 4: the nodes of all kept ways
    need = set(inside)

    class P4(osmium.SimpleHandler):
        def way(self, w):
            if w.id in ways:
                need.update(n.ref for n in w.nodes)
    P4().apply_file(a.src)

    # 5: write them out in file order (nodes, ways, relations)
    if os.path.exists(out):
        os.remove(out)
    wr = osmium.SimpleWriter(out)

    class P5(osmium.SimpleHandler):
        def node(self, n):
            if n.id in need:
                wr.add_node(n)

        def way(self, w):
            if w.id in ways:
                wr.add_way(w)

        def relation(self, r):
            if r.id in rels:
                wr.add_relation(r)
    P5().apply_file(a.src)
    wr.close()
    print(f"{len(need)} nodes -> {out} ({os.path.getsize(out) / 1e6:.0f} MB, {time.time() - t0:.0f}s)")


if __name__ == "__main__":
    main()
