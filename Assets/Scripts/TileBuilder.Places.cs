using System.Collections.Generic;
using UnityEngine;

/// Businesses: shop fronts with name signs and a door you can go in through, and shopping centres (Nordstan) built hollow,
/// with their indoor streets open to walk through under a glass roof and the shops lining them.
public static partial class TileBuilder {
    /// A door into a business. pos is on the pavement just outside it, n points out of the building.
    public class Door { public Vector3 pos; public Vector2 n; public string name, kind; }

    // ================================================================ shopping centres
    const float MC = .5f; // raster cell, metres

    /// Builds a mall with its indoor streets cut out. Returns false when no indoor street crosses it (then it is an ordinary building).
    static bool Mall(Transform parent, MeshBuf bld, MeshBuf win, MeshBuf shop, GbgTile t, GbgTile.Building b, List<GbgTile.Building> inner, Result res, HashSet<GbgTile.Poi> placed) {
        var outer = Geo.Oriented(b.rings[0], true);
        int bi = 0; float bl = 0;
        for (int k = 0; k < outer.Length; k++) { float l = (outer[(k + 1) % outer.Length] - outer[k]).sqrMagnitude; if (l > bl) { bl = l; bi = k; } }
        var ax = (outer[(bi + 1) % outer.Length] - outer[bi]).normalized; var ay = new Vector2(-ax.y, ax.x); var o = outer[bi];
        float u0 = float.MaxValue, u1 = float.MinValue, v0 = float.MaxValue, v1 = float.MinValue;
        foreach (var p in outer) { float u = Vector2.Dot(p - o, ax), v = Vector2.Dot(p - o, ay); u0 = Mathf.Min(u0, u); u1 = Mathf.Max(u1, u); v0 = Mathf.Min(v0, v); v1 = Mathf.Max(v1, v); }
        u0 -= MC; v0 -= MC;
        int nu = Mathf.CeilToInt((u1 - u0) / MC) + 2, nv = Mathf.CeilToInt((v1 - v0) / MC) + 2;
        Vector2 W(float i, float j) => o + ax * (u0 + i * MC) + ay * (v0 + j * MC); // cell corner (i, j) in world
        Vector2 UV(Vector2 p) => new((Vector2.Dot(p - o, ax) - u0) / MC, (Vector2.Dot(p - o, ay) - v0) / MC);

        // heights: building parts inside the mall give each block its own height
        float baseH = Mathf.Clamp(b.height * .5f, 9, 16);
        var h = new float[nu * nv]; var corr = new bool[nu * nv];
        // scanline fills of the outline and of each part (cell centres), not a polygon test per cell: Nordstan is ~300k cells
        Vector2[] ToUV(Vector2[] r) { var o2 = new Vector2[r.Length]; for (int k = 0; k < r.Length; k++) o2[k] = UV(r[k]); return o2; }
        var partH = new float[nu * nv]; System.Array.Fill(partH, -1f);
        foreach (var p in inner) { float ph = Mathf.Max(p.height, 0); ScanCells(ToUV(p.rings[0]), nu, nv, q => partH[q] = Mathf.Max(partH[q], ph)); }
        ScanCells(ToUV(outer), nu, nv, q => h[q] = Mathf.Max(partH[q] >= 0 ? partH[q] : baseH, 6));
        // indoor streets: pedestrian streets and indoor footways through the outline
        int carved = 0;
        foreach (var r in t.roads) {
            bool ped = r.Kind == "pedestrian", indoor = (r.flags & GbgTile.FIndoor) != 0;
            if (!(ped || indoor && r.Kind is "footway" or "corridor" or "other") || r.pts.Length < 2) continue;
            bool touches = false; foreach (var p in r.pts) if (Geo.Inside(outer, p)) { touches = true; break; }
            if (!touches) continue;
            float half = ped ? 4.5f : 3.0f;
            for (int k = 0; k + 1 < r.pts.Length; k++) {
                Vector2 a = UV(r.pts[k]), c = UV(r.pts[k + 1]); float hc = half / MC;
                int i0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, c.x) - hc)), i1 = Mathf.Min(nu - 1, Mathf.CeilToInt(Mathf.Max(a.x, c.x) + hc));
                int j0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, c.y) - hc)), j1 = Mathf.Min(nv - 1, Mathf.CeilToInt(Mathf.Max(a.y, c.y) + hc));
                for (int j = j0; j <= j1; j++) for (int i = i0; i <= i1; i++) {
                    int q = j * nu + i; if (h[q] <= 0) continue;
                    if (Geo.SegDist(new Vector2(i + .5f, j + .5f), a, c) <= hc) { h[q] = 0; corr[q] = true; carved++; }
                }
            }
        }
        if (carved < 200) return false;

        float gy = float.MaxValue; foreach (var p in outer) gy = Mathf.Min(gy, Gl(p));
        bld.yOff = win.yOff = shop.yOff = gy;
        var st = new Style { wall = "facade", tint = Color.white, window = "win", spacing = 2.6f, ww = 1.8f, wh = 1.8f, sill = .8f, shops = true };
        uint hs = Geo.Hash(o.x, o.y);
        float H(int i, int j) => i < 0 || j < 0 || i >= nu || j >= nv ? 0 : h[j * nu + i];
        bool Corr(int i, int j) => i >= 0 && j >= 0 && i < nu && j < nv && corr[j * nu + i];
        var slots = new List<(Vector2 p, Vector2 n)>();

        // walls where a block meets a lower block, the street outside or an indoor street; runs of equal faces are merged
        void Face(Vector2 a, Vector2 c, Vector2 n, float lo, float hi, bool toCorr) {
            var d = c - a; if (Vector2.Dot(new Vector2(d.y, -d.x), n) < 0) (a, c) = (c, a);
            float y0 = lo > 0 ? lo : -.8f; bld.Wall(st.wall, a, c, y0, hi, 0, toCorr ? new Color32(236, 232, 224, 255) : Color.white);
            if (hi - Mathf.Max(lo, 0) > 2.6f) Windows(win, st, a, c, Mathf.Max(lo, 0), hi, hs + (uint)Mathf.RoundToInt(a.x * 7 + a.y * 13));
            float l = Vector2.Distance(a, c);
            if (toCorr && lo <= 0 && l >= 3.4f) { var dd = (c - a) / l; for (float s = 1.7f; s <= l - 1.7f; s += 3.6f) slots.Add((a + dd * s, n)); }
        }
        for (int dir = 0; dir < 2; dir++) {
            // dir 0: faces between (i, j) and (i, j + 1), along u; dir 1: between (i, j) and (i + 1, j), along v
            int outerN = dir == 0 ? nv : nu, innerN = dir == 0 ? nu : nv;
            for (int a = -1; a < outerN; a++) {
                int runStart = -1; float rLo = 0, rHi = 0; bool rCorr = false; int rSide = 0;
                for (int k = 0; k <= innerN; k++) {
                    int side = 0; float lo = 0, hi = 0; bool cr = false;
                    if (k < innerN) {
                        float A = dir == 0 ? H(k, a) : H(a, k), B = dir == 0 ? H(k, a + 1) : H(a + 1, k);
                        if (A > B + .01f) { side = 1; lo = B; hi = A; cr = dir == 0 ? Corr(k, a + 1) : Corr(a + 1, k); }
                        else if (B > A + .01f) { side = -1; lo = A; hi = B; cr = dir == 0 ? Corr(k, a) : Corr(a, k); }
                    }
                    if (runStart >= 0 && (side != rSide || lo != rLo || hi != rHi || cr != rCorr)) {
                        Vector2 p0 = dir == 0 ? W(runStart, a + 1) : W(a + 1, runStart), p1 = dir == 0 ? W(k, a + 1) : W(a + 1, k);
                        Vector2 n = (dir == 0 ? ay : ax) * rSide;
                        Face(p0, p1, n, rLo, rHi, rCorr); runStart = -1;
                    }
                    if (side != 0 && runStart < 0) { runStart = k; rSide = side; rLo = lo; rHi = hi; rCorr = cr; }
                }
            }
        }
        // roofs over blocks, the floor and the glass roof over the indoor streets: greedy rectangles of equal cells
        var glass = new MeshBuf { yOff = gy };
        void Rects(System.Func<int, int, float> val, System.Action<int, int, int, int, float> emit) {
            var open = new Dictionary<(int, int, float), int>(); // (i0, i1, value) -> j0
            for (int j = 0; j <= nv; j++) {
                var now = new HashSet<(int, int, float)>();
                if (j < nv) for (int i = 0; i < nu;) {
                    float v = val(i, j); if (v <= 0) { i++; continue; }
                    int e = i; while (e + 1 < nu && Mathf.Abs(val(e + 1, j) - v) < .01f) e++;
                    now.Add((i, e, v)); if (!open.ContainsKey((i, e, v))) open[(i, e, v)] = j; i = e + 1;
                }
                var done = new List<(int, int, float)>(); foreach (var kv in open) if (!now.Contains(kv.Key)) done.Add(kv.Key);
                foreach (var key in done) { emit(key.Item1, open[key], key.Item2 + 1, j, key.Item3); open.Remove(key); }
            }
        }
        void Up(MeshBuf m, string mat, int i0, int j0, int i1, int j1, float y, Color32 col) {
            Vector2 a = W(i0, j0), bb = W(i0, j1), c = W(i1, j1), d = W(i1, j0);
            m.Quad(mat, new(a.x, y, a.y), new(bb.x, y, bb.y), new(c.x, y, c.y), new(d.x, y, d.y), a, bb, c, d, col);
        }
        Rects(H, (i0, j0, i1, j1, y) => Up(bld, "roofflat", i0, j0, i1, j1, y, Color.white));
        Rects((i, j) => Corr(i, j) ? 1 : 0, (i0, j0, i1, j1, _) => {
            float fy = Mathf.Max(Mathf.Max(Gl(W(i0, j0)), Gl(W(i1, j1))), Mathf.Max(Gl(W(i0, j1)), Gl(W(i1, j0)))) - gy + .05f;
            Up(bld, "floortile", i0, j0, i1, j1, fy, Color.white);
            Up(glass, "glassroof", i0, j0, i1, j1, 8.5f, Color.white);
            Up(glass, "glassroof", i1, j0, i0, j1, 8.5f, Color.white); // underside, seen from the street
        });
        glass.Build(parent, "mall glass", false);

        // the shops inside: each indoor business gets the free slot on an indoor street nearest to where it is mapped
        var used = new bool[slots.Count];
        foreach (var q in t.pois) {
            if (!q.Indoor || !Geo.Inside(outer, q.p)) continue;
            int best = -1; float bd = float.MaxValue;
            for (int s = 0; s < slots.Count; s++) if (!used[s]) { float dd = (slots[s].p - q.p).sqrMagnitude; if (dd < bd) { bd = dd; best = s; } }
            if (best < 0) break;
            used[best] = true; placed.Add(q);
            var (sp, sn) = slots[best];
            StoreFront(shop, sp, sn, q.name, q.kind);
            res.doors.Add(new Door { pos = new Vector3(sp.x + sn.x * .9f, gy, sp.y + sn.y * .9f), n = sn, name = q.name, kind = q.kind });
        }
        bld.yOff = win.yOff = shop.yOff = 0;
        return true;
    }

    /// Calls cell(j * nu + i) for every cell whose centre (i + .5, j + .5) is inside ring r (even-odd), r in cell units.
    static void ScanCells(Vector2[] r, int nu, int nv, System.Action<int> cell) {
        float y0 = float.MaxValue, y1 = float.MinValue; foreach (var p in r) { y0 = Mathf.Min(y0, p.y); y1 = Mathf.Max(y1, p.y); }
        var xs = new List<float>();
        for (int j = Mathf.Max(0, Mathf.FloorToInt(y0)); j <= Mathf.Min(nv - 1, Mathf.CeilToInt(y1)); j++) {
            float y = j + .5f; xs.Clear();
            for (int k = 0, m = r.Length - 1; k < r.Length; m = k++) { Vector2 a = r[m], c = r[k]; if ((a.y > y) != (c.y > y)) xs.Add(a.x + (y - a.y) * (c.x - a.x) / (c.y - a.y)); }
            xs.Sort();
            for (int k = 0; k + 1 < xs.Count; k += 2) {
                int i0 = Mathf.Max(0, Mathf.CeilToInt(xs[k] - .5f)), i1 = Mathf.Min(nu - 1, Mathf.FloorToInt(xs[k + 1] - .5f));
                for (int i = i0; i <= i1; i++) cell(j * nu + i);
            }
        }
    }

    // ================================================================ shop fronts on ordinary buildings
    static void Businesses(MeshBuf b, GbgTile t, Result res, HashSet<GbgTile.Poi> placed) {
        var bs = new List<(Vector2[] ring, Rect box)>();
        foreach (var bd in t.buildings) {
            if (bd.type is "part" or "roof" or "carport" or "bridge" or "construction" or "garage" or "garages" or "shed" or "shelter" or "fountain" || bd.minHeight > 0 || bd.rings.Count == 0 || bd.rings[0].Length < 3) continue;
            var r = Geo.Oriented(bd.rings[0], true); float x0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, z1 = float.MinValue;
            foreach (var p in r) { x0 = Mathf.Min(x0, p.x); z0 = Mathf.Min(z0, p.y); x1 = Mathf.Max(x1, p.x); z1 = Mathf.Max(z1, p.y); }
            bs.Add((r, Rect.MinMaxRect(x0, z0, x1, z1)));
        }
        bool InAny(Vector2 p) { foreach (var (r, box) in bs) if (box.Contains(p) && Geo.Inside(r, p)) return true; return false; }
        var doors = new List<Vector2>(); var cand = new List<(float d, Vector2 p, Vector2 n, Vector2 a, Vector2 c)>();
        foreach (var q in t.pois) {
            if (placed.Contains(q) || q.name == null || q.kind.StartsWith("artwork=") || q.kind.StartsWith("tree")) continue;
            cand.Clear();
            foreach (var (r, box) in bs) {
                if (q.p.x < box.xMin - 25 || q.p.x > box.xMax + 25 || q.p.y < box.yMin - 25 || q.p.y > box.yMax + 25) continue;
                for (int k = 0; k < r.Length; k++) {
                    Vector2 a = r[k], c = r[(k + 1) % r.Length]; float l = Vector2.Distance(a, c); if (l < 2.8f) continue;
                    var dd = (c - a) / l; float s = Mathf.Clamp(Vector2.Dot(q.p - a, dd), 1.4f, l - 1.4f);
                    var p = a + dd * s; float d = Vector2.Distance(p, q.p); if (d < 25) cand.Add((d, p, new Vector2(dd.y, -dd.x), a, c));
                }
            }
            cand.Sort((x, y) => x.d.CompareTo(y.d));
            foreach (var (_, p0, n, ea, ec) in cand) {
                var p = p0; var along = new Vector2(-n.y, n.x); bool ok = false;
                for (int tries = 0; tries < 5 && !ok; tries++) {
                    p = p0 + along * (tries == 0 ? 0 : (tries % 2 == 1 ? 1 : -1) * 3.2f * ((tries + 1) / 2));
                    // stay on this wall: sliding past its corner would leave the door standing in the street
                    float el = Vector2.Distance(ea, ec), sp = Vector2.Dot(p - ea, (ec - ea) / el);
                    if (sp < 1.4f || sp > el - 1.4f) continue;
                    ok = !InAny(p + n * 1.2f); // a party wall: another building stands right in front
                    if (ok) foreach (var dp in doors) if ((dp - p).sqrMagnitude < 3.0f * 3.0f) { ok = false; break; }
                }
                if (!ok) continue;
                b.yOff = Gl(p); StoreFront(b, p, n, q.name, q.kind); b.yOff = 0;
                doors.Add(p); placed.Add(q);
                res.doors.Add(new Door { pos = new Vector3(p.x + n.x * .9f, Gl(p + n * .9f), p.y + n.y * .9f), n = n, name = q.name, kind = q.kind });
                break;
            }
        }
    }

    /// Door, and a name board above it, on a wall at p facing n.
    static void StoreFront(MeshBuf b, Vector2 p, Vector2 n, string name, string kind) {
        var (plate, ink) = SignColours(name, kind);
        Vector3 At(float out_, float y) => new(p.x + n.x * out_, y, p.y + n.y * out_);
        Box(b, "frameshop", At(.06f, 1.2f), new Vector3(1.5f, 2.4f, .12f), n);
        Box(b, "vglass", At(.13f, 1.12f), new Vector3(1.12f, 2.1f, .04f), n);
        Box(b, "pole", At(.17f, 1.05f), new Vector3(.04f, .5f, .04f), n); // handle
        float letter = .3f, w = TextWidth(name, letter);
        if (w > 7.5f) { letter *= 7.5f / w; w = 7.5f; }
        Box(b, "paint", At(.08f, 3.05f), new Vector3(w + .5f, Mathf.Max(.5f, letter * 1.9f), .1f), n, plate);
        Text(b, At(.11f, 3.05f), n, name, letter, ink, false);
    }

    static (Color32 plate, Color32 ink) SignColours(string name, string kind) {
        Color32 white = new(250, 248, 240, 255), dark = new(28, 30, 34, 255);
        string v = kind[(kind.IndexOf('=') + 1)..];
        switch (v) {
            case "restaurant": case "fast_food": case "food_court": return (new Color32(128, 28, 32, 255), white);
            case "cafe": case "bakery": case "confectionery": case "ice_cream": return (new Color32(84, 56, 38, 255), new Color32(246, 230, 200, 255));
            case "pub": case "bar": case "nightclub": case "biergarten": return (new Color32(22, 62, 44, 255), new Color32(236, 210, 140, 255));
            case "supermarket": case "convenience": case "kiosk": return (new Color32(196, 32, 36, 255), white);
            case "pharmacy": case "chemist": return (new Color32(40, 120, 70, 255), white);
            case "hotel": case "hostel": case "guest_house": return (new Color32(24, 34, 64, 255), new Color32(230, 200, 120, 255));
        }
        var pal = new[] { (dark, white), (new Color32(20, 40, 90, 255), white), (new Color32(236, 232, 222, 255), dark), (new Color32(60, 64, 70, 255), white), (new Color32(110, 30, 60, 255), white) };
        return pal[(int)(Geo.Rand(Geo.Hash(name.Length * 31, name[0]), 7) * pal.Length) % pal.Length];
    }
}
