"""Shared pipeline settings."""
import os

HERE = os.path.dirname(os.path.abspath(__file__))
RAW_DIR = os.path.join(HERE, "data", "raw")
OUT_DIR = os.path.normpath(os.path.join(HERE, "..", "..", "Assets", "StreamingAssets", "gbg"))
DEBUG_DIR = os.path.join(HERE, "data", "debug")

# World origin: Brunnsparken (WGS84). Unity x = east, z = north, metres from here.
ORIGIN_LATLON = (57.70716, 11.96868)

# Goeteborg kommun incl. southern archipelago and Hisingen (generous).  S, W, N, E
KOMMUN_BBOX = (57.5500, 11.5800, 57.8700, 12.2200)
KOMMUN_RELATION = 935611  # OSM boundary relation "Göteborgs Stad" (admin_level 7)

# Milestone 0 box: Centralen, Inom Vallgraven, Haga, Jaerntorget, Lindholmen.  S, W, N, E
CENTER_BBOX = (57.6960, 11.9300, 57.7160, 11.9860)

# Extra areas tiled along a line: (name, buffer metres, [(lat, lon), ...]). Route 40 runs from
# Korsvaegen past Kallebaeck and Delsjoen to Moelnlycke.
CORRIDORS = [
    ("Korsvägen, route 40 to Mölnlycke", 900, [(57.6967, 11.9870), (57.6935, 12.0010), (57.6845, 12.0165),
                                              (57.6790, 12.0390), (57.6720, 12.0640), (57.6665, 12.0880),
                                              (57.6600, 12.1060), (57.6560, 12.1250)]),
]

TILE = 512.0  # metres; tile (i, j) covers x in [i*TILE, (i+1)*TILE), z likewise

# Long-distance train: OSM route relation "Tåg 1XX: Göteborg C => Stockholm Central" (SJ). rail.py reads it.
LONG_RAIL = 21493220
LONG_RAILS = [21493220, 21493221]  # both directions; the strip is tiled along the first
