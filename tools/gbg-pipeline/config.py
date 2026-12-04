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

# Milestone 0 box: Centralen, Inom Vallgraven, Haga, Jaerntorget, Lindholmen.  S, W, N, E
CENTER_BBOX = (57.6960, 11.9300, 57.7160, 11.9860)

TILE = 512.0  # metres; tile (i, j) covers x in [i*TILE, (i+1)*TILE), z likewise
