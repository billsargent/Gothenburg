using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

/// Reader for the binary tiles written by tools/gbg-pipeline (layout documented in gbgtile.py).
/// Coordinates are metres from Brunnsparken: x = east, z = north.
public class GbgTile {
    public const int Version = 4;
    public static readonly string[] RoadKinds = { "other", "motorway", "trunk", "primary", "secondary", "tertiary", "unclassified", "residential", "living_street", "service", "pedestrian", "footway", "cycleway", "path", "steps", "track" };
    public static readonly string[] RailKinds = { "other", "tram", "rail", "light_rail", "subway", "narrow_gauge" };
    public static readonly string[] AreaKinds = { "other", "water", "park", "grass", "wood", "residential", "commercial", "industrial", "railway", "plaza", "beach", "cemetery", "parking", "sports", "rock", "platform" };
    public static readonly string[] RoofKinds = { "flat", "gabled", "hipped", "pyramidal", "skillion", "dome", "mansard", "gambrel", "other" };
    public static readonly string[] StopKinds = { "other", "tram", "bus", "ferry", "rail" };
    public const int FBridge = 1, FTunnel = 2, FOneway = 4, FIndoor = 16, FRoundabout = 32, PIndoor = 1;

    public class Road { public int kind, flags, layer, lanes; public float width; public string name; public float h0 = float.NaN, h1 = float.NaN; public Vector2[] pts; public string Kind => RoadKinds[kind]; }
    public class Rail { public int kind, flags, layer; public string name; public float h0 = float.NaN, h1 = float.NaN; public Vector2[] pts; public string Kind => RailKinds[kind]; }
    public class Building { public string type, street, number, name; public float height, minHeight; public int levels, roof, year; public List<Vector2[]> rings; public string Roof => RoofKinds[roof]; }
    public class Area { public int kind; public string name; public List<Vector2[]> rings; public string Kind => AreaKinds[kind]; }
    public class Poi { public string kind, name; public Vector2 p; public int level, flags; public bool Indoor => (flags & PIndoor) != 0; }
    public class Stop { public int kind; public string name, @ref; public Vector2 p; public long osmId; public string Kind => StopKinds[kind]; }

    public int i, j;
    public readonly List<Road> roads = new();
    public readonly List<Rail> rails = new();
    public readonly List<Building> buildings = new();
    public readonly List<Area> areas = new();
    public readonly List<Stop> stops = new();
    public readonly List<Poi> pois = new();
    /// Ground heights in metres on an hn x hn grid over the tile (row-major from the south-west corner).
    public int hn; public float[] heights;

    /// Bilinear ground height at world x, z (clamped to this tile).
    public float Height(float x, float z) {
        if (heights == null) return 0;
        float s = (hn - 1) / 512f;
        float fx = Mathf.Clamp((x - i * 512f) * s, 0, hn - 1.001f), fz = Mathf.Clamp((z - j * 512f) * s, 0, hn - 1.001f);
        int a = (int)fx, b = (int)fz; fx -= a; fz -= b;
        float h00 = heights[b * hn + a], h10 = heights[b * hn + a + 1], h01 = heights[(b + 1) * hn + a], h11 = heights[(b + 1) * hn + a + 1];
        return Mathf.Lerp(Mathf.Lerp(h00, h10, fx), Mathf.Lerp(h01, h11, fx), fz);
    }

    /// Like Height, but grid points in sea-level water (0; dry land is never below 0.3) are left out when any land
    /// point is near, so the street along a quay stays at street level instead of sloping down to the water.
    public float LandHeight(float x, float z) {
        if (heights == null) return 0;
        float s = (hn - 1) / 512f;
        float fx = Mathf.Clamp((x - i * 512f) * s, 0, hn - 1.001f), fz = Mathf.Clamp((z - j * 512f) * s, 0, hn - 1.001f);
        int a = (int)fx, b = (int)fz; fx -= a; fz -= b;
        float h00 = heights[b * hn + a], h10 = heights[b * hn + a + 1], h01 = heights[(b + 1) * hn + a], h11 = heights[(b + 1) * hn + a + 1];
        float w00 = (1 - fx) * (1 - fz), w10 = fx * (1 - fz), w01 = (1 - fx) * fz, w11 = fx * fz;
        if (h00 < .2f) w00 = 0; if (h10 < .2f) w10 = 0; if (h01 < .2f) w01 = 0; if (h11 < .2f) w11 = 0;
        float ws = w00 + w10 + w01 + w11;
        if (ws > 1e-4f) return (h00 * w00 + h10 * w10 + h01 * w01 + h11 * w11) / ws;
        // all four in the water (a bridge end on the bank, say): the land one grid step further out, if any
        float sum = 0, wsum = 0;
        for (int q = b - 1; q <= b + 2; q++) for (int p = a - 1; p <= a + 2; p++) {
            if (p < 0 || q < 0 || p >= hn || q >= hn) continue;
            float v = heights[q * hn + p]; if (v < .2f) continue;
            float dx = p - (a + fx), dz = q - (b + fz), w = 1 / (dx * dx + dz * dz + .01f);
            sum += v * w; wsum += w;
        }
        return wsum > 0 ? sum / wsum : Mathf.Lerp(Mathf.Lerp(h00, h10, fx), Mathf.Lerp(h01, h11, fx), fz);
    }

    /// The origin moved by di, dj tiles (Origin.Move): this tile and all its points move with it.
    public void Shift(int di, int dj) {
        i -= di; j -= dj; var d = new Vector2(di * 512f, dj * 512f);
        void L(Vector2[] p) { for (int k = 0; k < p.Length; k++) p[k] -= d; }
        foreach (var x in roads) L(x.pts); foreach (var x in rails) L(x.pts);
        foreach (var x in buildings) foreach (var ring in x.rings) L(ring);
        foreach (var x in areas) foreach (var ring in x.rings) L(ring);
        foreach (var x in stops) x.p -= d; foreach (var x in pois) x.p -= d;
    }

    public static GbgTile Read(byte[] data) {
        using var r = new BinaryReader(new MemoryStream(data));
        if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "GBGT") throw new IOException("not a tile");
        int ver = r.ReadUInt16(); if (ver != Version) throw new IOException("tile version " + ver);
        // into Unity coordinates (Origin): the tile and every point move by the origin's offset
        var t = new GbgTile { i = r.ReadInt16() - Origin.Ti, j = r.ReadInt16() - Origin.Tj };
        float ox = Origin.Offset.x, oz = Origin.Offset.y;
        var strings = new string[r.ReadUInt32()];
        for (int k = 0; k < strings.Length; k++) strings[k] = Encoding.UTF8.GetString(r.ReadBytes(r.ReadUInt16()));
        string S(int k) => k >= 0 ? strings[k] : null;
        Vector2[] Line() { int n = r.ReadUInt16(); var p = new Vector2[n]; for (int k = 0; k < n; k++) p[k] = new Vector2(r.ReadSingle() - ox, r.ReadSingle() - oz); return p; }
        List<Vector2[]> Poly() { int n = r.ReadUInt16(); var l = new List<Vector2[]>(n); for (int k = 0; k < n; k++) l.Add(Line()); return l; }

        uint c = r.ReadUInt32();
        for (int k = 0; k < c; k++) t.roads.Add(new Road { kind = r.ReadByte(), flags = r.ReadByte(), layer = r.ReadSByte(), lanes = r.ReadByte(), width = r.ReadSingle(), name = S(r.ReadInt32()), pts = Line() });
        c = r.ReadUInt32();
        for (int k = 0; k < c; k++) t.rails.Add(new Rail { kind = r.ReadByte(), flags = r.ReadByte(), layer = r.ReadSByte(), name = S(r.ReadInt32()), pts = Line() });
        c = r.ReadUInt32();
        for (int k = 0; k < c; k++) t.buildings.Add(new Building { type = S(r.ReadInt32()), height = r.ReadSingle(), minHeight = r.ReadSingle(), levels = r.ReadByte(), roof = r.ReadByte(), year = r.ReadInt16(), street = S(r.ReadInt32()), number = S(r.ReadInt32()), name = S(r.ReadInt32()), rings = Poly() });
        c = r.ReadUInt32();
        for (int k = 0; k < c; k++) t.areas.Add(new Area { kind = r.ReadByte(), name = S(r.ReadInt32()), rings = Poly() });
        c = r.ReadUInt32();
        for (int k = 0; k < c; k++) t.stops.Add(new Stop { kind = r.ReadByte(), name = S(r.ReadInt32()), @ref = S(r.ReadInt32()), p = new Vector2(r.ReadSingle() - ox, r.ReadSingle() - oz), osmId = r.ReadInt64() });
        t.hn = r.ReadUInt16(); t.heights = new float[t.hn * t.hn];
        for (int k = 0; k < t.heights.Length; k++) t.heights[k] = r.ReadInt16() / 100f;
        c = r.ReadUInt32();
        for (int k = 0; k < c; k++) t.pois.Add(new Poi { kind = S(r.ReadInt32()), name = S(r.ReadInt32()), p = new Vector2(r.ReadSingle() - ox, r.ReadSingle() - oz), level = r.ReadSByte(), flags = r.ReadByte() });
        c = r.ReadUInt32();
        for (int k = 0; k < c; k++) {
            int cls = r.ReadByte(); int idx = (int)r.ReadUInt32(); float h0 = r.ReadSingle(), h1 = r.ReadSingle();
            if (cls == 0) { t.roads[idx].h0 = h0; t.roads[idx].h1 = h1; } else { t.rails[idx].h0 = h0; t.rails[idx].h1 = h1; }
        }
        if (r.BaseStream.Position != data.Length) throw new IOException("trailing bytes in tile");
        return t;
    }
}

/// index.json, read with JsonUtility.
[System.Serializable] public class GbgIndex {
    public int version; public float tile; public float[] origin_latlon; public string attribution;
    public Entry[] tiles;
    [System.Serializable] public class Entry { public int i, j; public string file; public int roads, buildings, stops; }
}
