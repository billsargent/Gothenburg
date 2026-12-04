# Göteborg

A walkable reconstruction of Göteborg built from open data. Unity 6000.6, URP.

The city is generated at runtime from binary tiles. The pipeline in `tools/gbg-pipeline` writes them to `Assets/StreamingAssets/gbg`, and there's no hand-placed geometry.

## Status
- **Milestone 0, data pipeline:** done. OSM → 512 m tiles, with a debug render and checks.
- **Milestone 1, walkable centre:** done.
  - Ground is terrain, with water dug in and stone quays.
  - Parks, squares and paving come from OSM land use.
  - Roads, footways and cycleways, plus centre-line markings and tram and rail tracks.
  - Buildings use style rules: stenstaden blocks, landshövdingehus, villas, modern offices, industry and churches. Windows are lit rooms with frames, and roofs are pitched or flat.
  - Street name signs stand at junctions, and stops have name plates.
  - Tiles stream around the player.
- **Elevation:** terrain, roads, buildings and signs follow the ground (Terrain Tiles on AWS, about 10–30 m detail). Land near the canals and the river is held down to quay height.
- **Area:** the centre, Korsvägen, and the route 40 corridor past Delsjön to Mölnlycke (149 tiles).
- **Vehicles:**
  - Trams and buses run every OSM tram and bus line in the area, to a synthetic timetable: every 10 min for trams and 15 min for buses, with stops and dwell times.
  - Press E at a stop to board, and E again at a stop to get off.
  - Cars drive the road graph around you.
- **Next:** the real Västtrafik timetable (GTFS, needs a Trafiklab API key) and a far view of tiles beyond the load radius.

## Run
1. Open the project. Run **Gbg > Build Materials**, then **Gbg > Setup Scene**. Both only need to run once, or again after material changes.
2. Press Play in `Assets/Scenes/Goteborg.unity`, or run **Gbg > Build Player** (output goes to `Builds/Goteborg`).

### Controls
| Key | Action |
|---|---|
| WASD | Move |
| Shift | Run |
| Space | Jump |
| Mouse | Look (click to capture the mouse, Esc to free it) |
| V | Toggle flying (Space up, Ctrl down) |
| E | Board or leave a tram or bus at a stop |
| 1–9, 0 | Jump to a landmark (0 is Mölnlycke) |

## Layout
| Path | What |
|---|---|
| `Assets/Scripts/GbgWorld.cs` | Boot, lighting, tile streaming, HUD |
| `Assets/Scripts/TileBuilder.cs` | Terrain, roads, rails, buildings, signs for one tile |
| `Assets/Scripts/GbgTile.cs` | Tile reader (mirrors `tools/gbg-pipeline/gbgtile.py`) |
| `Assets/Scripts/Ground.cs` | Ground height from the loaded tiles |
| `Assets/Scripts/Transit.cs` | Trams and buses on OSM routes, boarding and riding |
| `Assets/Scripts/Traffic.cs` | Cars on the road graph |
| `Assets/Scripts/VehicleMeshes.cs` | Generated tram, bus and car bodies |
| `Assets/Scripts/Geo.cs` | SWEREF 99 TM projection, triangulation, raster fill |
| `Assets/Editor/GbgSetup.cs` | Materials, terrain layers, scene, player build |
| `tools/gbg-pipeline/` | Python data pipeline (see its README) |

Heights come from each tile's 65 × 65 grid (8 m spacing), read through `Ground.At(x, z)`.
