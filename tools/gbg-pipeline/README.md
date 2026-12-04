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
| 3b. City laser elevation (fetched by step 4 when needed, cached) | from Göteborgs Stad's open WCS `opengeodata.goteborg.se/services/hojdmodell/wcs/v2` | `data/raw/citydem/t_i_j.tif` |
| 4. Tile: the centre box plus `config.CORRIDORS` (route 40 to Mölnlycke) | `python tile.py` (`--bbox S,W,N,E` for another box, `--no-corridors`) | `Assets/StreamingAssets/gbg/*.bin`, `index.json` |
| 5. Tram and bus routes | `python routes.py` | `Assets/StreamingAssets/gbg/routes.json` |
| 6. Debug render | `python render.py [--per-tile]` | `data/debug/overview.png` |
| 7. Sanity checks | `python check.py` | pass/fail lines |
| 8. Route audit: steep grades, bridge decks, roads over water, stops and routes off their tracks | `python audit.py [--top N]` | `data/debug/audit.txt` |

`fetch.py` (Overpass) is an alternative to steps 1–2 for small boxes when the public server isn't overloaded.

## Coordinates
- CRS: SWEREF 99 TM (EPSG:3006). It is computed in `sweref.py`, so pyproj isn't needed.
- Unity world: x = east and z = north, in metres from Brunnsparken (`config.ORIGIN_LATLON`).
- Tile `(i, j)` covers `x ∈ [512i, 512(i+1))`, `z ∈ [512j, 512(j+1))`.

The binary layout is documented at the top of `gbgtile.py`. Version 2 adds a 65 × 65 height grid per tile, and version 3 adds businesses (`pois`: kind, name, position, level, and an indoor flag for shops inside a mall).

## Elevation
`heights.py` samples onto one shared 8 m grid, so tile edges match. Inside the kommun it uses Göteborgs Stad's 2022 laser ground model (0.5 m, CC0, read at about 4 m through the city's WCS), which is accurate enough to keep the canal banks at quay height. Outside it, it uses the Terrain Tiles mosaic, which reads several metres high in dense areas, so land there is capped by its distance `d` from water to `1.5 + 0.02 d + 0.0004 d²` metres above the water level. Both are blurred lightly and the relief is softened to 70 % so streets don't roll.

## Attribution
Map data © OpenStreetMap contributors, ODbL. The credits in any build must say so.
