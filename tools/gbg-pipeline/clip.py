"""Clip the Geofabrik Sweden extract to the Goeteborg kommun bounding box.

Writes data/raw/goteborg.osm.pbf with complete ways and relations (referenced
nodes/ways are added back), so later steps never touch the 1 GB national file.

Usage: python clip.py [--src data/raw/sweden-latest.osm.pbf] [--bbox S,W,N,E]
"""
import argparse
import os
import time

import osmium

from config import KOMMUN_BBOX, RAW_DIR


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--src", default=os.path.join(RAW_DIR, "sweden-latest.osm.pbf"))
    ap.add_argument("--out", default=os.path.join(RAW_DIR, "goteborg.osm.pbf"))
    ap.add_argument("--bbox", default=",".join(map(str, KOMMUN_BBOX)))
    a = ap.parse_args()
    s, w, n, e = (float(v) for v in a.bbox.split(","))

    def inside(loc):
        return loc.valid() and s <= loc.lat <= n and w <= loc.lon <= e

    t0 = time.time()
    keep_nodes, keep_ways = set(), set()
    counts = [0, 0, 0]
    with osmium.BackReferenceWriter(a.out, ref_src=a.src, overwrite=True) as out:
        # untagged ways stay in: canal and lake multipolygons are built from untagged outline ways,
        # and dropping them silently loses the relation (Stora Hamnkanalen, Vallgraven)
        fp = osmium.FileProcessor(a.src).with_locations("flex_mem")
        for o in fp:
            if o.is_node():
                if len(o.tags) and inside(o.location):
                    out.add(o)
                    keep_nodes.add(o.id)
                    counts[0] += 1
            elif o.is_way():
                if any(inside(nd.location) for nd in o.nodes):
                    out.add(o)
                    keep_ways.add(o.id)
                    counts[1] += 1
            elif o.is_relation():
                for m in o.members:
                    if (m.type == "w" and m.ref in keep_ways) or (m.type == "n" and m.ref in keep_nodes):
                        out.add(o)
                        counts[2] += 1
                        break
    print(f"kept {counts[0]} tagged nodes, {counts[1]} ways, {counts[2]} relations "
          f"-> {a.out} ({os.path.getsize(a.out) / 1e6:.1f} MB) in {time.time() - t0:.0f}s")


if __name__ == "__main__":
    main()
