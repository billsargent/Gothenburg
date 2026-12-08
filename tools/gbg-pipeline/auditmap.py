"""Draw the map audit (#32) on a map of all tiles, so problems can be found without walking the city.

The audit itself runs in the game: bash AgentScripts/bench.sh AgentScripts/MapAudit.cs.txt writes
Builds/Goteborg/AgentScripts/audit.csv (kind, x, z, detail). This script draws each problem as a coloured dot on
the overview (roads, buildings, water) and lists the worst places: data/debug/audit.png and audit.txt.

Usage: python auditmap.py [--csv <audit.csv>] [--scale 0.25]
"""
import argparse
import collections
import csv
import json
import os

from PIL import Image, ImageDraw, ImageFont

import gbgtile as G
from config import DEBUG_DIR, OUT_DIR, TILE
from render import draw_tiles

HERE = os.path.dirname(os.path.abspath(__file__))
DEFAULT_CSV = os.path.join(HERE, "..", "..", "Builds", "Goteborg", "AgentScripts", "audit.csv")
COLOUR = {"intrude": (220, 0, 0), "poke": (255, 140, 0), "hole": (200, 0, 200), "gap": (120, 40, 200),
          "steep": (200, 180, 0), "material": (0, 170, 200)}
LABEL = {"intrude": "something standing in the road", "poke": "ground through the road",
         "hole": "hole under the road", "gap": "road floating over the ground",
         "steep": "steep ground (stretched texture)", "material": "missing material"}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--csv", default=DEFAULT_CSV)
    ap.add_argument("--tiles", default=OUT_DIR)
    ap.add_argument("--scale", type=float, default=0.25, help="pixels per metre")
    a = ap.parse_args()
    with open(a.csv, encoding="utf-8") as f:
        rows = [r for r in csv.DictReader(f)]
    with open(os.path.join(a.tiles, "index.json"), encoding="utf-8") as f:
        idx = json.load(f)
    tiles = [G.read(os.path.join(a.tiles, e["file"])) for e in idx["tiles"]]
    i0, i1 = min(t.i for t in tiles), max(t.i for t in tiles) + 1
    j0, j1 = min(t.j for t in tiles), max(t.j for t in tiles) + 1
    W, H = int((i1 - i0) * TILE * a.scale), int((j1 - j0) * TILE * a.scale)
    img = Image.new("RGB", (W, H), (248, 246, 242))
    draw_tiles(tiles, i0 * TILE, j1 * TILE, a.scale, img, label=False)
    # fade the map so the dots stand out
    img = Image.blend(img, Image.new("RGB", img.size, (255, 255, 255)), .55)
    d = ImageDraw.Draw(img)
    P = lambda x, z: ((x - i0 * TILE) * a.scale, (j1 * TILE - z) * a.scale)  # noqa: E731
    order = ["steep", "gap", "poke", "hole", "material", "intrude"]  # the most important on top
    for kind in order:
        for r in rows:
            if r["kind"] != kind:
                continue
            x, y = P(float(r["x"]), float(r["z"]))
            rad = 1.5 if kind == "steep" else 3
            d.ellipse([x - rad, y - rad, x + rad, y + rad], fill=COLOUR[kind])
    try:
        font = ImageFont.truetype("arial.ttf", 16)
    except OSError:
        font = ImageFont.load_default()
    counts = collections.Counter(r["kind"] for r in rows)
    y = 10
    for kind in order[::-1]:
        d.rectangle([10, y + 3, 22, y + 15], fill=COLOUR[kind])
        d.text((28, y), f"{LABEL[kind]}: {counts.get(kind, 0)}", fill=(0, 0, 0), font=font)
        y += 22
    os.makedirs(DEBUG_DIR, exist_ok=True)
    out = os.path.join(DEBUG_DIR, "audit.png")
    img.save(out)

    # the worst places: problems per 64 m square, and for things in the road, which mesh
    lines = [f"{len(rows)} problems: " + ", ".join(f"{k} {counts[k]}" for k in order[::-1] if counts.get(k))]
    for kind in order[::-1]:
        sq = collections.Counter((round(float(r["x"]) / 64) * 64, round(float(r["z"]) / 64) * 64)
                                 for r in rows if r["kind"] == kind)
        if not sq:
            continue
        lines.append(f"\n{LABEL[kind]} ({counts[kind]}), busiest 64 m squares:")
        lines += [f"  {x:>7},{z:>7}  {n}" for (x, z), n in sq.most_common(10)]
        if kind in ("intrude", "material"):
            by = collections.Counter(" ".join(r["detail"].split()[:2]) for r in rows if r["kind"] == kind)
            lines.append("  by mesh: " + ", ".join(f"{m} {n}" for m, n in by.most_common()))
    txt = os.path.join(DEBUG_DIR, "audit.txt")
    with open(txt, "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")
    print("\n".join(lines[:1]) + f"\n-> {out}, {txt}")


if __name__ == "__main__":
    main()
