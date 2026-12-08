"""Binary tile format shared by the pipeline (writer) and the Unity loader (reader).

All values little-endian. Coordinates are float32 metres from the world origin
(x = east, z = north). A tile file:

  magic  b"GBGT", u16 version, i16 i, i16 j
  strings : u32 n, n * (u16 len, utf8)            # referenced by i32 index, -1 = none
  roads   : u32 n, n * (u8 kind, u8 flags, i8 layer, u8 lanes, f32 width, i32 name, line)
  rails   : u32 n, n * (u8 kind, u8 flags, i8 layer, i32 name, line)
  build   : u32 n, n * (i32 type, f32 height, f32 min_height, u8 levels, u8 roof, i16 year,
                        i32 street, i32 housenumber, i32 name, poly)
  areas   : u32 n, n * (u8 kind, i32 name, poly)
  stops   : u32 n, n * (u8 kind, i32 name, i32 ref, f32 x, f32 z, i64 osm_id)
  heights : u16 n, n*n * i16 centimetres above sea level, row-major from the south-west corner;
            sample (a, b) sits at x = i*TILE + a*TILE/(n-1), z = j*TILE + b*TILE/(n-1)   (version 2+)
  pois    : u32 n, n * (i32 kind, i32 name, f32 x, f32 z, i8 level, u8 flags)   (version 3+)
            kind is "shop=clothes", "amenity=cafe" and so on; flags P_INDOOR = 1 (inside a mall)
  decks   : u32 n, n * (u8 cls, u32 index, f32 h0, f32 h1)   (version 4+)
            deck heights at the two ends of a bridge piece (cls 0 = roads[index], 1 = rails[index]), worked
            out over the whole bridge, so a piece that ends mid-span is not pulled down to the road below
  line = u16 npts, npts * (f32 x, f32 z)
  poly = u16 nrings, nrings * line        # ring 0 is outer, rest are holes (unclosed)
"""
import struct

VERSION = 4
HN = 65  # height samples per side (8 m apart)

ROAD_KINDS = ["other", "motorway", "trunk", "primary", "secondary", "tertiary", "unclassified",
              "residential", "living_street", "service", "pedestrian", "footway", "cycleway",
              "path", "steps", "track"]
RAIL_KINDS = ["other", "tram", "rail", "light_rail", "subway", "narrow_gauge"]
AREA_KINDS = ["other", "water", "park", "grass", "wood", "residential", "commercial", "industrial",
              "railway", "plaza", "beach", "cemetery", "parking", "sports", "rock", "platform"]
ROOF_KINDS = ["flat", "gabled", "hipped", "pyramidal", "skillion", "dome", "mansard", "gambrel", "other"]
STOP_KINDS = ["other", "tram", "bus", "ferry", "rail"]

F_BRIDGE, F_TUNNEL, F_ONEWAY, F_AREA, F_INDOOR, F_ROUNDABOUT = 1, 2, 4, 8, 16, 32
P_INDOOR = 1


class Tile:
    def __init__(self, i, j):
        self.i, self.j = i, j
        self.roads, self.rails, self.buildings, self.areas, self.stops = [], [], [], [], []
        self.heights = None  # HN*HN floats in metres, row-major (b * HN + a)
        self.pois = []


class _W:
    def __init__(self):
        self.parts, self.strings, self.index = [], [], {}

    def s(self, text):
        if not text:
            return -1
        k = self.index.get(text)
        if k is None:
            k = self.index[text] = len(self.strings)
            self.strings.append(text)
        return k

    def p(self, fmt, *v):
        self.parts.append(struct.pack("<" + fmt, *v))

    def line(self, pts):
        pts = pts[:65535]
        self.p("H", len(pts))
        self.parts.append(struct.pack(f"<{2 * len(pts)}f", *(c for xz in pts for c in xz)))

    def poly(self, rings):
        self.p("H", len(rings))
        for r in rings:
            self.line(r)


def write(path, t):
    w = _W()
    w.p("I", len(t.roads))
    for r in t.roads:
        w.p("BBbBfi", r["kind"], r["flags"], r["layer"], r["lanes"], r["width"], w.s(r["name"]))
        w.line(r["pts"])
    w.p("I", len(t.rails))
    for r in t.rails:
        w.p("BBbi", r["kind"], r["flags"], r["layer"], w.s(r["name"]))
        w.line(r["pts"])
    w.p("I", len(t.buildings))
    for b in t.buildings:
        w.p("iffBBhiii", w.s(b["type"]), b["height"], b["min_height"], b["levels"], b["roof"], b["year"],
            w.s(b["street"]), w.s(b["housenumber"]), w.s(b["name"]))
        w.poly(b["rings"])
    w.p("I", len(t.areas))
    for a in t.areas:
        w.p("Bi", a["kind"], w.s(a["name"]))
        w.poly(a["rings"])
    w.p("I", len(t.stops))
    for s in t.stops:
        w.p("Biiffq", s["kind"], w.s(s["name"]), w.s(s["ref"]), s["x"], s["z"], s["osm_id"])
    hs = t.heights if t.heights is not None else [0.0] * (HN * HN)
    w.p("H", HN)
    w.parts.append(struct.pack(f"<{HN * HN}h", *(max(-32768, min(32767, round(h * 100))) for h in hs)))
    w.p("I", len(t.pois))
    for q in t.pois:
        w.p("iiffbB", w.s(q["kind"]), w.s(q["name"]), q["x"], q["z"], q["level"], q["flags"])
    decks = [(c, k, r["deck"]) for c, rs in ((0, t.roads), (1, t.rails)) for k, r in enumerate(rs) if r.get("deck")]
    w.p("I", len(decks))
    for c, k, (h0, h1) in decks:
        w.p("BIff", c, k, h0, h1)

    head = [b"GBGT", struct.pack("<Hhh", VERSION, t.i, t.j), struct.pack("<I", len(w.strings))]
    for text in w.strings:
        b = text.encode("utf-8")
        head.append(struct.pack("<H", len(b)) + b)
    with open(path, "wb") as f:
        f.write(b"".join(head + w.parts))


class _R:
    def __init__(self, data):
        self.d, self.o = data, 0

    def p(self, fmt):
        v = struct.unpack_from("<" + fmt, self.d, self.o)
        self.o += struct.calcsize("<" + fmt)
        return v

    def line(self):
        (n,) = self.p("H")
        v = self.p(f"{2 * n}f")
        return [(v[k], v[k + 1]) for k in range(0, 2 * n, 2)]

    def poly(self):
        (n,) = self.p("H")
        return [self.line() for _ in range(n)]


def read(path):
    with open(path, "rb") as f:
        r = _R(f.read())
    assert r.d[:4] == b"GBGT", "not a tile"
    r.o = 4
    ver, i, j = r.p("Hhh")
    assert ver == VERSION, f"tile version {ver}"
    (ns,) = r.p("I")
    strings = []
    for _ in range(ns):
        (ln,) = r.p("H")
        strings.append(r.d[r.o:r.o + ln].decode("utf-8"))
        r.o += ln
    S = lambda k: strings[k] if k >= 0 else None  # noqa: E731
    t = Tile(i, j)
    for _ in range(r.p("I")[0]):
        k, fl, la, ln, wd, nm = r.p("BBbBfi")
        t.roads.append(dict(kind=k, flags=fl, layer=la, lanes=ln, width=wd, name=S(nm), pts=r.line()))
    for _ in range(r.p("I")[0]):
        k, fl, la, nm = r.p("BBbi")
        t.rails.append(dict(kind=k, flags=fl, layer=la, name=S(nm), pts=r.line()))
    for _ in range(r.p("I")[0]):
        ty, h, mh, lv, rf, yr, st, hn, nm = r.p("iffBBhiii")
        t.buildings.append(dict(type=S(ty), height=h, min_height=mh, levels=lv, roof=rf, year=yr,
                                street=S(st), housenumber=S(hn), name=S(nm), rings=r.poly()))
    for _ in range(r.p("I")[0]):
        k, nm = r.p("Bi")
        t.areas.append(dict(kind=k, name=S(nm), rings=r.poly()))
    for _ in range(r.p("I")[0]):
        k, nm, rf, x, z, oid = r.p("Biiffq")
        t.stops.append(dict(kind=k, name=S(nm), ref=S(rf), x=x, z=z, osm_id=oid))
    (hn,) = r.p("H")
    t.heights = [v / 100 for v in r.p(f"{hn * hn}h")]
    for _ in range(r.p("I")[0]):
        k, nm, x, z, lv, fl = r.p("iiffbB")
        t.pois.append(dict(kind=S(k), name=S(nm), x=x, z=z, level=lv, flags=fl))
    for _ in range(r.p("I")[0]):
        c, k, h0, h1 = r.p("BIff")
        (t.roads if c == 0 else t.rails)[k]["deck"] = (h0, h1)
    assert r.o == len(r.d), "trailing bytes"
    return t
