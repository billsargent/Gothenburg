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
- **Next, milestone 2:** trams running to the Västtrafik timetable. This needs a Trafiklab API key.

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
| 1–8 | Jump to a landmark |

## Layout
| Path | What |
|---|---|
| `Assets/Scripts/GbgWorld.cs` | Boot, lighting, tile streaming, HUD |
| `Assets/Scripts/TileBuilder.cs` | Terrain, roads, rails, buildings, signs for one tile |
| `Assets/Scripts/GbgTile.cs` | Tile reader (mirrors `tools/gbg-pipeline/gbgtile.py`) |
| `Assets/Scripts/Geo.cs` | SWEREF 99 TM projection, triangulation, raster fill |
| `Assets/Editor/GbgSetup.cs` | Materials, terrain layers, scene, player build |
| `tools/gbg-pipeline/` | Python data pipeline (see its README) |

Ground is flat (y = 0) until the Lantmäteriet elevation model is added. `TileBuilder.Ground()` is the single place where that changes.
