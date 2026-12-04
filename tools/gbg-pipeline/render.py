"""Render debug PNGs from the binary tiles (also proves the format reads back).

Writes data/debug/overview.png (all tiles) and data/debug/t_i_j.png per tile.
Usage: python render.py [--tiles <StreamingAssets/gbg>] [--scale 0.5] [--per-tile]
"""
import argparse
import json
import os

from PIL import Image, ImageDraw, ImageFont

import gbgtile as G
from config import DEBUG_DIR, OUT_DIR, TILE

AREA_COL = dict(water=(150, 190, 230), park=(190, 225, 170), grass=(205, 230, 185), wood=(160, 200, 150),
                residential=(236, 232, 226), commercial=(240, 226, 226), industrial=(228, 222, 236),
                railway=(225, 220, 215), plaza=(245, 240, 225), beach=(245, 235, 190), cemetery=(200, 220, 195),
                parking=(232, 232, 232), sports=(180, 220, 190), rock=(215, 210, 205), other=(238, 238, 238))
ROAD_COL = dict(motorway=(225, 120, 90), trunk=(235, 150, 100), primary=(245, 190, 120),
                secondary=(250, 215, 140), tertiary=(255, 245, 190))
STOP_COL = dict(tram=(0, 110, 200), bus=(30, 160, 60), ferry=(0, 160, 170), rail=(120, 60, 160), other=(90, 90, 90))


def draw_tiles(tiles, x0, z1, scale, img, label=True):
    d = ImageDraw.Draw(img)
    P = lambda p: ((p[0] - x0) * scale, (z1 - p[1]) * scale)  # noqa: E731
    try:
        font = ImageFont.truetype("arial.ttf", max(9, int(22 * scale)))
    except OSError:
        font = ImageFont.load_default()
    for t in tiles:
        for a in t.areas:
            k = G.AREA_KINDS[a["kind"]]
            for n, r in enumerate(a["rings"]):
                d.polygon([P(p) for p in r], fill=AREA_COL[k] if n == 0 else (250, 250, 250))
    for t in tiles:
        for b in t.buildings:
            h = b["height"]
            g = int(max(90, 200 - h * 3))
            for n, r in enumerate(b["rings"]):
                d.polygon([P(p) for p in r], fill=(g, g - 8, g - 16) if n == 0 else (245, 245, 245),
                          outline=(70, 60, 50))
    for t in tiles:
        roads = sorted(t.roads, key=lambda r: -r["kind"])
        for r in roads:
            k = G.ROAD_KINDS[r["kind"]]
            col = ROAD_COL.get(k, (255, 255, 255))
            if k in ("footway", "cycleway", "path", "steps", "track"):
                col = (200, 120, 110) if k != "cycleway" else (90, 120, 220)
            wd = max(1, int(r["width"] * scale))
            if r["flags"] & G.F_TUNNEL:
                col = tuple(min(255, c + 40) for c in col)
            d.line([P(p) for p in r["pts"]], fill=(110, 110, 110), width=wd + 2)
            d.line([P(p) for p in r["pts"]], fill=col, width=wd)
        for r in t.rails:
            k = G.RAIL_KINDS[r["kind"]]
            col = (220, 30, 40) if k == "tram" else (60, 60, 60)
            d.line([P(p) for p in r["pts"]], fill=col, width=max(1, int(2 * scale + 1)))
    for t in tiles:
        for s in t.stops:
            x, y = P((s["x"], s["z"]))
            rr = max(3, 5 * scale)
            d.ellipse([x - rr, y - rr, x + rr, y + rr], fill=STOP_COL[G.STOP_KINDS[s["kind"]]], outline="white")
    if label:
        seen = set()
        for t in tiles:
            for s in t.stops:
                if s["name"] and s["name"] not in seen and G.STOP_KINDS[s["kind"]] == "tram":
                    seen.add(s["name"])
                    x, y = P((s["x"], s["z"]))
                    d.text((x + 6, y - 6), s["name"], fill=(0, 60, 130), font=font,
                           stroke_width=2, stroke_fill="white")
            for r in t.roads:
                k = G.ROAD_KINDS[r["kind"]]
                if r["name"] and k not in ("footway", "cycleway", "path", "service", "steps") and \
                        (r["name"], t.i, t.j) not in seen and len(r["pts"]) >= 2:
                    seen.add((r["name"], t.i, t.j))
                    m = r["pts"][len(r["pts"]) // 2]
                    d.text(P(m), r["name"], fill=(40, 40, 40), font=font, anchor="mm",
                           stroke_width=2, stroke_fill="white")
    # tile grid + origin
    for t in tiles:
        a, b = P((t.i * TILE, (t.j + 1) * TILE)), P(((t.i + 1) * TILE, t.j * TILE))
        d.rectangle([a, b], outline=(255, 0, 255))
        d.text((a[0] + 4, a[1] + 4), f"{t.i},{t.j}", fill=(200, 0, 200), font=font)
    ox, oy = P((0, 0))
    d.line([ox - 12, oy, ox + 12, oy], fill="black", width=2)
    d.line([ox, oy - 12, ox, oy + 12], fill="black", width=2)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--tiles", default=OUT_DIR)
    ap.add_argument("--scale", type=float, default=0.5, help="pixels per metre for the overview")
    ap.add_argument("--per-tile", action="store_true")
    a = ap.parse_args()
    with open(os.path.join(a.tiles, "index.json"), encoding="utf-8") as f:
        idx = json.load(f)
    tiles = [G.read(os.path.join(a.tiles, e["file"])) for e in idx["tiles"]]
    os.makedirs(DEBUG_DIR, exist_ok=True)

    i0, i1 = min(t.i for t in tiles), max(t.i for t in tiles) + 1
    j0, j1 = min(t.j for t in tiles), max(t.j for t in tiles) + 1
    W, H = int((i1 - i0) * TILE * a.scale), int((j1 - j0) * TILE * a.scale)
    img = Image.new("RGB", (W, H), (248, 246, 242))
    draw_tiles(tiles, i0 * TILE, j1 * TILE, a.scale, img)
    out = os.path.join(DEBUG_DIR, "overview.png")
    img.save(out)
    print(f"read {len(tiles)} tiles OK; overview {W}x{H} -> {out}")

    if a.per_tile:
        for t in tiles:
            im = Image.new("RGB", (1024, 1024), (248, 246, 242))
            draw_tiles([t], t.i * TILE, (t.j + 1) * TILE, 1024 / TILE, im)
            im.save(os.path.join(DEBUG_DIR, f"t_{t.i}_{t.j}.png"))
        print(f"wrote {len(tiles)} per-tile PNGs")


if __name__ == "__main__":
    main()
