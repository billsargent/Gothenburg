# gbg-pipeline

This is the offline data pipeline for the Göteborg Unity project. It turns open map data into 512 m binary tiles in `Assets/StreamingAssets/gbg/`.

## Requirements
Python 3.10+ with `osmium`, `requests`, `numpy` and `Pillow`:

```
python -m pip install osmium requests numpy pillow
```

## Steps
| Step | Command | Output |
|---|---|---|
| 1. Download Sweden from Geofabrik (~1 GB) | `curl -L -o data/raw/sweden-latest.osm.pbf https://download.geofabrik.de/europe/sweden-latest.osm.pbf` | `data/raw/sweden-latest.osm.pbf` |
| 2. Clip to Göteborg kommun | `python clip.py` | `data/raw/goteborg.osm.pbf` |
| 3. Download elevation tiles (~20 MB, no account) | `python heights.py` | `data/raw/terrain/13/x/y.png` |
| 4. Tile: the centre box plus `config.CORRIDORS` (route 40 to Mölnlycke) | `python tile.py` (`--bbox S,W,N,E` for another box, `--no-corridors`) | `Assets/StreamingAssets/gbg/*.bin`, `index.json` |
| 5. Tram and bus routes | `python routes.py` | `Assets/StreamingAssets/gbg/routes.json` |
| 6. Debug render | `python render.py [--per-tile]` | `data/debug/overview.png` |
| 7. Sanity checks | `python check.py` | pass/fail lines |

`fetch.py` (Overpass) is an alternative to steps 1–2 for small boxes when the public server isn't overloaded.

## Coordinates
- CRS: SWEREF 99 TM (EPSG:3006). It is computed in `sweref.py`, so pyproj isn't needed.
- Unity world: x = east and z = north, in metres from Brunnsparken (`config.ORIGIN_LATLON`).
- Tile `(i, j)` covers `x ∈ [512i, 512(i+1))`, `z ∈ [512j, 512(j+1))`.

The binary layout is documented at the top of `gbgtile.py`. Version 2 adds a 65 × 65 height grid per tile.

## Elevation
`heights.py` samples the Terrain Tiles mosaic onto one shared 8 m grid, so tile edges match. The source reads several metres high in the dense centre, so land is capped by its distance `d` from water to `1.5 + 0.02 d + 0.0004 d²` metres above the water level. That keeps quays and canal banks low and leaves the hills alone.

## Attribution
Map data © OpenStreetMap contributors, ODbL. The credits in any build must say so.
