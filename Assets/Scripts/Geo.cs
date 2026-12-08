using System.Collections.Generic;
using UnityEngine;

/// Geometry helpers: SWEREF 99 TM projection, polygon tests, triangulation and rasterising.
public static class Geo {
    // ---------------------------------------------------------------- projection (same formulas as sweref.py)
    const double A = 6378137.0, F = 1 / 298.257222101, Lon0 = 15.0 * System.Math.PI / 180, K0 = 0.9996, FE = 500000;
    static readonly double E2 = F * (2 - F), N = F / (2 - F), AR = A / (1 + N) * (1 + N * N / 4 + N * N * N * N / 64);
    static readonly double Aa = E2, Bb = (5 * E2 * E2 - E2 * E2 * E2) / 6, Cc = (104 * E2 * E2 * E2 - 45 * E2 * E2 * E2 * E2) / 120, Dd = 1237 * E2 * E2 * E2 * E2 / 1260;
    static readonly double B1 = N / 2 - 2 * N * N / 3 + 5 * N * N * N / 16 + 41 * N * N * N * N / 180, B2 = 13 * N * N / 48 - 3 * N * N * N / 5 + 557 * N * N * N * N / 1440,
        B3 = 61 * N * N * N / 240 - 103 * N * N * N * N / 140, B4 = 49561 * N * N * N * N / 161280;

    public static (double n, double e) ToSweref(double lat, double lon) {
        double phi = lat * System.Math.PI / 180, dl = lon * System.Math.PI / 180 - Lon0, s = System.Math.Sin(phi);
        double phis = phi - s * System.Math.Cos(phi) * (Aa + Bb * s * s + Cc * s * s * s * s + Dd * s * s * s * s * s * s);
        double xi = System.Math.Atan2(System.Math.Tan(phis), System.Math.Cos(dl)), eta = Atanh(System.Math.Cos(phis) * System.Math.Sin(dl));
        double x = K0 * AR * (xi + B1 * System.Math.Sin(2 * xi) * System.Math.Cosh(2 * eta) + B2 * System.Math.Sin(4 * xi) * System.Math.Cosh(4 * eta) + B3 * System.Math.Sin(6 * xi) * System.Math.Cosh(6 * eta) + B4 * System.Math.Sin(8 * xi) * System.Math.Cosh(8 * eta));
        double y = K0 * AR * (eta + B1 * System.Math.Cos(2 * xi) * System.Math.Sinh(2 * eta) + B2 * System.Math.Cos(4 * xi) * System.Math.Sinh(4 * eta) + B3 * System.Math.Cos(6 * xi) * System.Math.Sinh(6 * eta) + B4 * System.Math.Cos(8 * xi) * System.Math.Sinh(8 * eta)) + FE;
        return (x, y);
    }
    static double Atanh(double x) => 0.5 * System.Math.Log((1 + x) / (1 - x));

    static double n0, e0; static bool originSet;
    public static void SetOrigin(double lat, double lon) { (n0, e0) = ToSweref(lat, lon); originSet = true; }
    /// WGS84 to Unity position (y = 0), relative to the floating origin (Origin).
    public static Vector3 World(double lat, double lon) {
        if (!originSet) SetOrigin(57.70716, 11.96868);
        var (n, e) = ToSweref(lat, lon); return new Vector3((float)(e - e0 - Origin.Offset.x), 0, (float)(n - n0 - Origin.Offset.y));
    }

    // ---------------------------------------------------------------- small helpers
    /// Hash of a place, from world (not Unity) coordinates so a tile looks the same whichever origin it is built under.
    public static uint Hash(float x, float z) { x += Origin.Offset.x; z += Origin.Offset.y; unchecked { uint h = (uint)Mathf.RoundToInt(x * 10) * 73856093u ^ (uint)Mathf.RoundToInt(z * 10) * 19349663u; h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15; return h; } }
    public static float Rand(uint h, int salt) { unchecked { uint x = h + (uint)salt * 0x9E3779B9u; x ^= x >> 16; x *= 0x7feb352d; x ^= x >> 15; x *= 0x846ca68b; x ^= x >> 16; return (x & 0xFFFFFF) / (float)0x1000000; } }

    public static float SignedArea(Vector2[] r) { float a = 0; for (int k = 0, m = r.Length - 1; k < r.Length; m = k++) a += r[m].x * r[k].y - r[k].x * r[m].y; return a * .5f; }
    public static Vector2[] Oriented(Vector2[] r, bool ccw) { if ((SignedArea(r) > 0) == ccw) return r; var c = (Vector2[])r.Clone(); System.Array.Reverse(c); return c; }
    public static Vector2 Centroid(Vector2[] r) { Vector2 s = Vector2.zero; foreach (var p in r) s += p; return s / Mathf.Max(1, r.Length); }

    public static bool Inside(Vector2[] r, Vector2 p) {
        bool c = false;
        for (int k = 0, m = r.Length - 1; k < r.Length; m = k++)
            if ((r[k].y > p.y) != (r[m].y > p.y) && p.x < (r[m].x - r[k].x) * (p.y - r[k].y) / (r[m].y - r[k].y) + r[k].x) c = !c;
        return c;
    }

    /// Distance from p to the nearest edge of a closed ring.
    /// Whether segments ab and cd cross, and where.
    public static bool SegIntersect(Vector2 a, Vector2 b, Vector2 c, Vector2 d, out Vector2 x) {
        x = default; var r = b - a; var s = d - c; float den = r.x * s.y - r.y * s.x;
        if (Mathf.Abs(den) < 1e-6f) return false;
        var q = c - a; float t = (q.x * s.y - q.y * s.x) / den, u = (q.x * r.y - q.y * r.x) / den;
        if (t < 0 || t > 1 || u < 0 || u > 1) return false;
        x = a + r * t; return true;
    }
    public static float SegDistRing(Vector2[] r, Vector2 p) { float d = float.MaxValue; for (int k = 0, m = r.Length - 1; k < r.Length; m = k++) d = Mathf.Min(d, SegDist(p, r[m], r[k])); return d; }
    public static float SegDist(Vector2 p, Vector2 a, Vector2 b) {
        var ab = b - a; float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(1e-6f, ab.sqrMagnitude)); return Vector2.Distance(p, a + ab * t);
    }

    static float Cross(Vector2 a, Vector2 b, Vector2 c) => (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);

    // ---------------------------------------------------------------- triangulation
    /// Ear clipping for a polygon with holes (ring 0 outer). Returns triangles as indices into verts (CCW seen from +y... i.e. x right, z up).
    public static void Triangulate(List<Vector2[]> rings, List<Vector2> verts, List<int> tris) {
        if (rings.Count == 0 || rings[0].Length < 3) return;
        var poly = new List<Vector2>(Clean(Oriented(rings[0], true)));
        // merge holes, rightmost first
        var holes = new List<Vector2[]>();
        for (int h = 1; h < rings.Count; h++) if (rings[h].Length >= 3) holes.Add(Clean(Oriented(rings[h], false)));
        holes.Sort((a, b) => MaxX(b).CompareTo(MaxX(a)));
        foreach (var hole in holes) MergeHole(poly, hole);
        EarClip(poly, verts, tris);
    }
    static float MaxX(Vector2[] r) { float m = float.MinValue; foreach (var p in r) m = Mathf.Max(m, p.x); return m; }
    static Vector2[] Clean(Vector2[] r) {
        var l = new List<Vector2>(r.Length);
        foreach (var p in r) if (l.Count == 0 || (l[^1] - p).sqrMagnitude > 1e-6f) l.Add(p);
        if (l.Count > 1 && (l[0] - l[^1]).sqrMagnitude < 1e-6f) l.RemoveAt(l.Count - 1);
        return l.ToArray();
    }
    static void MergeHole(List<Vector2> poly, Vector2[] hole) {
        int mi = 0; for (int k = 1; k < hole.Length; k++) if (hole[k].x > hole[mi].x) mi = k;
        var m = hole[mi];
        // ray to +x: nearest edge hit
        float best = float.MaxValue; int bi = -1;
        for (int k = 0; k < poly.Count; k++) {
            var a = poly[k]; var b = poly[(k + 1) % poly.Count];
            if ((a.y > m.y) == (b.y > m.y)) continue;
            float x = a.x + (m.y - a.y) * (b.x - a.x) / (b.y - a.y);
            if (x >= m.x && x - m.x < best) { best = x - m.x; bi = a.x > b.x ? k : (k + 1) % poly.Count; }
        }
        if (bi < 0) { bi = 0; float d = float.MaxValue; for (int k = 0; k < poly.Count; k++) { float dd = (poly[k] - m).sqrMagnitude; if (dd < d) { d = dd; bi = k; } } }
        // prefer a vertex inside the triangle (m, hit, candidate) with the smallest angle, so the bridge does not cross the outline
        var hit = new Vector2(m.x + best, m.y); var cand = poly[bi]; float bestAng = float.MaxValue;
        for (int k = 0; k < poly.Count; k++) {
            var p = poly[k]; if (p.x < m.x || k == bi) continue;
            if (PointInTri(p, m, hit, cand) || PointInTri(p, m, cand, hit)) {
                float ang = Mathf.Abs(Mathf.Atan2(p.y - m.y, p.x - m.x));
                if (ang < bestAng) { bestAng = ang; bi = k; }
            }
        }
        var ins = new List<Vector2>(hole.Length + 2);
        for (int k = 0; k <= hole.Length; k++) ins.Add(hole[(mi + k) % hole.Length]);
        ins.Add(poly[bi]);
        poly.InsertRange(bi + 1, ins);
    }
    static bool PointInTri(Vector2 p, Vector2 a, Vector2 b, Vector2 c) => Cross(a, b, p) >= 0 && Cross(b, c, p) >= 0 && Cross(c, a, p) >= 0;

    static void EarClip(List<Vector2> poly, List<Vector2> verts, List<int> tris) {
        int baseIdx = verts.Count; verts.AddRange(poly);
        var idx = new List<int>(poly.Count); for (int k = 0; k < poly.Count; k++) idx.Add(k);
        int guard = 0, i = 0;
        while (idx.Count > 3 && guard < idx.Count * 3) {
            int n = idx.Count; int a = idx[(i + n - 1) % n], b = idx[i % n], c = idx[(i + 1) % n];
            Vector2 pa = poly[a], pb = poly[b], pc = poly[c];
            bool ear = Cross(pa, pb, pc) > 1e-7f;
            if (ear) for (int k = 0; k < n; k++) {
                int q = idx[k]; if (q == a || q == b || q == c) continue;
                var p = poly[q]; if (p == pa || p == pb || p == pc) continue;
                if (PointInTri(p, pa, pb, pc)) { ear = false; break; }
            }
            if (ear) { tris.Add(baseIdx + a); tris.Add(baseIdx + c); tris.Add(baseIdx + b); idx.RemoveAt(i % n); guard = 0; if (i >= idx.Count) i = 0; }
            else { i = (i + 1) % n; guard++; }
        }
        if (idx.Count == 3) { tris.Add(baseIdx + idx[0]); tris.Add(baseIdx + idx[2]); tris.Add(baseIdx + idx[1]); }
        else if (idx.Count > 3) for (int k = 1; k + 1 < idx.Count; k++) { tris.Add(baseIdx + idx[0]); tris.Add(baseIdx + idx[k + 1]); tris.Add(baseIdx + idx[k]); } // degenerate leftovers: fan
    }

    /// Inset a CCW ring by d metres. Null if the result folds over (narrow wings, tiny buildings).
    public static Vector2[] Inset(Vector2[] r, float d) {
        int n = r.Length; var o = new Vector2[n];
        for (int k = 0; k < n; k++) {
            Vector2 p = r[(k + n - 1) % n], c = r[k], q = r[(k + 1) % n];
            Vector2 e0 = (c - p).normalized, e1 = (q - c).normalized;
            Vector2 n0 = new(-e0.y, e0.x), n1 = new(-e1.y, e1.x); // left = inside for CCW
            var bis = n0 + n1; float l = bis.magnitude; if (l < 1e-3f) return null;
            bis /= l; float cos = Vector2.Dot(bis, n1); if (cos < .35f) return null; // very sharp corner
            o[k] = c + bis * (d / cos);
        }
        for (int k = 0; k < n; k++) {
            var e = r[(k + 1) % n] - r[k]; var f = o[(k + 1) % n] - o[k];
            if (Vector2.Dot(e, f) <= 0) return null;
            if (!Inside(r, o[k])) return null;
        }
        if (SignedArea(o) < SignedArea(r) * .15f) return null;
        return o;
    }

    // ---------------------------------------------------------------- raster
    /// Even-odd scanline fill of rings into grid (res x res, cell metres, grid origin at org). Cell centres are tested.
    public static void Fill(byte[] grid, int res, float cell, Vector2 org, List<Vector2[]> rings, byte value) {
        var xs = new List<float>();
        for (int row = 0; row < res; row++) {
            float y = org.y + (row + .5f) * cell; xs.Clear();
            foreach (var r in rings)
                for (int k = 0, m = r.Length - 1; k < r.Length; m = k++) {
                    var a = r[m]; var b = r[k];
                    if ((a.y > y) != (b.y > y)) xs.Add(a.x + (y - a.y) * (b.x - a.x) / (b.y - a.y));
                }
            if (xs.Count < 2) continue;
            xs.Sort();
            for (int k = 0; k + 1 < xs.Count; k += 2) {
                int c0 = Mathf.Max(0, Mathf.CeilToInt((xs[k] - org.x) / cell - .5f)), c1 = Mathf.Min(res - 1, Mathf.FloorToInt((xs[k + 1] - org.x) / cell - .5f));
                for (int c = c0; c <= c1; c++) grid[row * res + c] = value;
            }
        }
    }
}
