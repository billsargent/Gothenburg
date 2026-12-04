# gbg-pipeline

This is the offline data pipeline for the Göteborg Unity project. It turns open map data into 512 m binary tiles in `Assets/StreamingAssets/gbg/`.

## Requirements
Python 3.10+ with `osmium`, `requests` and `Pillow`:

```
python -m pip install osmium requests pillow
```

## Steps
| Step | Command | Output |
|---|---|---|
| 1. Download Sweden from Geofabrik (~1 GB) | `curl -L -o data/raw/sweden-latest.osm.pbf https://download.geofabrik.de/europe/sweden-latest.osm.pbf` | `data/raw/sweden-latest.osm.pbf` |
| 2. Clip to Göteborg kommun | `python clip.py` | `data/raw/goteborg.osm.pbf` |
| 3. Tile (default: centre box) | `python tile.py` (use `--bbox S,W,N,E` for other areas) | `Assets/StreamingAssets/gbg/*.bin`, `index.json` |
| 4. Debug render | `python render.py [--per-tile]` | `data/debug/overview.png` |
| 5. Sanity checks | `python check.py` | pass/fail lines |

`fetch.py` (Overpass) is an alternative to steps 1–2 for small boxes when the public server isn't overloaded.

## Coordinates
- CRS: SWEREF 99 TM (EPSG:3006). It is computed in `sweref.py`, so pyproj isn't needed.
- Unity world: x = east and z = north, in metres from Brunnsparken (`config.ORIGIN_LATLON`).
- Tile `(i, j)` covers `x ∈ [512i, 512(i+1))`, `z ∈ [512j, 512(j+1))`.

The binary layout is documented at the top of `gbgtile.py`.

## Attribution
Map data © OpenStreetMap contributors, ODbL. The credits in any build must say so.
