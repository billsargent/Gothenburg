using System.Collections.Generic;
using UnityEngine;

/// Tunnel tubes. Routes in tunnels run below the ground between the portals (TunnelDepth), down to 40 m under a hill
/// at Hammarkullen, but the tiles draw nothing there: riding through, you saw the underside of the ground and the
/// town above. So each tunnel near the player gets a tube along the route: a floor with ballast and rails, walls,
/// a roof and a lamp every 25 m. Walls and roof stop 0.3 m under the ground, so near a portal, where the line is
/// still shallow, the tube opens into a cutting instead of poking out of the hillside. The tiles at both portals
/// set the depth and those in between the ground above, so all of them are loaded as soon as the tunnel is near,
/// however long it is.
public partial class Transit {
    const float TubeHalf = 6.2f, TubeHigh = 6.4f, TubeStep = 4f;
    readonly Dictionary<(int, int, int, int), (GameObject go, Rect area)> tubes = new();
    float tubeCheck; readonly List<Vector3> asked = new();

    void Tunnels() {
        if (Time.time < tubeCheck || GbgWorld.I == null || !GbgWorld.I.player) return;
        tubeCheck = Time.time + .5f;
        var pp = GbgWorld.I.player.transform.position; var c = new Vector2(pp.x, pp.z);
        foreach (var q in asked) GbgWorld.I.Want(q, false); // asked again below while still needed
        asked.Clear();
        const float near = 900, far = 1400;
        var drop = new List<(int, int, int, int)>();
        foreach (var kv in tubes) if (Dist(kv.Value.area, c) > far) drop.Add(kv.Key);
        foreach (var k in drop) { var g = tubes[k].go; if (g) { var mf = g.GetComponent<MeshFilter>(); if (mf) Destroy(mf.sharedMesh); Destroy(g); } tubes.Remove(k); }
        foreach (var r in routes) {
            if (r.tunnel == null || Dist(r.bounds, c) > near) continue;
            for (int k = 1; k < r.pts.Length; k++) {
                if (!r.tunnel[k]) continue;
                // the run of points in the tunnel: portal a (the last point outside) to portal b
                int a = k - 1, b = k; while (b < r.pts.Length - 1 && r.tunnel[b + 1]) b++;
                k = b;
                var key = Key(r.pts[a], r.pts[b]);
                if (tubes.ContainsKey(key)) continue;
                var area = Rect.MinMaxRect(float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
                for (int q = a; q <= b; q++) area = Rect.MinMaxRect(Mathf.Min(area.xMin, r.pts[q].x), Mathf.Min(area.yMin, r.pts[q].y), Mathf.Max(area.xMax, r.pts[q].x), Mathf.Max(area.yMax, r.pts[q].y));
                if (Dist(area, c) > near) continue;
                // the depth comes from the ground at both portals, and the walls stop under the ground above: wait until
                // every tile along the tunnel is there (asking for them first)
                bool all = true;
                for (float d = r.cum[a]; ; d = Mathf.Min(d + 100, r.cum[b])) {
                    var q = At(r, d); if (!GbgWorld.I.IsLoaded(q)) { all = false; GbgWorld.I.Want(q); asked.Add(q); }
                    if (d >= r.cum[b]) break;
                }
                if (!all) continue;
                tubes[key] = (Tube(r, r.cum[a], r.cum[b]), area);
            }
        }
    }

    /// The origin moved (Origin.Move): the tubes move with the world.
    void ShiftTubes(Vector3 d) {
        var keys = new List<(int, int, int, int)>(tubes.Keys);
        foreach (var k in keys) {
            var (go, area) = tubes[k];
            if (go) go.transform.position -= d;
            area.position -= new Vector2(d.x, d.z); tubes[k] = (go, area);
        }
        for (int k = 0; k < asked.Count; k++) asked[k] -= d;
    }

    static float Dist(Rect r, Vector2 p) {
        float dx = Mathf.Max(0, Mathf.Max(r.xMin - p.x, p.x - r.xMax)), dz = Mathf.Max(0, Mathf.Max(r.yMin - p.y, p.y - r.yMax));
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    /// The same tunnel seen from either direction's route (the two tracks run side by side): one key, from the
    /// portals rounded to 30 m, in either order.
    static (int, int, int, int) Key(Vector2 a, Vector2 b) {
        a += Origin.Offset; b += Origin.Offset; // world metres: the key stays the same when the origin moves
        int ax = Mathf.RoundToInt(a.x / 30), az = Mathf.RoundToInt(a.y / 30), bx = Mathf.RoundToInt(b.x / 30), bz = Mathf.RoundToInt(b.y / 30);
        return (ax < bx || (ax == bx && az <= bz)) ? (ax, az, bx, bz) : (bx, bz, ax, az);
    }

    GameObject Tube(Route r, float d0, float d1) {
        var m = new MeshBuf(); var wall = new Color32(150, 148, 142, 255); var floor = new Color32(255, 255, 255, 255);
        int n = Mathf.Max(1, Mathf.CeilToInt((d1 - d0) / TubeStep));
        Vector3 prevC = default, prevR = default; float prevTop = 0, prevS = 0;
        for (int q = 0; q <= n; q++) {
            float d = Mathf.Lerp(d0, d1, q / (float)n);
            var c = At(r, d); c.y -= .12f; // At lifts the vehicle above the rail head
            var dir = At(r, Mathf.Min(d + 2, d1 + 2)) - At(r, Mathf.Max(d - 2, d0 - 2)); dir.y = 0;
            var rt = dir.sqrMagnitude > 1e-4f ? new Vector3(dir.z, 0, -dir.x).normalized : Vector3.right;
            // walls and roof stay under the ground above
            float ground = Mathf.Min(Ground.Land(c.x + rt.x * TubeHalf, c.z + rt.z * TubeHalf), Ground.Land(c.x - rt.x * TubeHalf, c.z - rt.z * TubeHalf));
            float top = Mathf.Min(c.y + TubeHigh, Mathf.Max(c.y, ground - .3f));
            if (q > 0) {
                Vector3 l0 = prevC - prevR * TubeHalf, r0 = prevC + prevR * TubeHalf, l1 = c - rt * TubeHalf, r1 = c + rt * TubeHalf;
                float s0 = prevS, s1 = prevS + Vector3.Distance(prevC, c);
                // floor (faces up), then the walls and the roof facing in
                m.Quad("ballast", l0, l1, r1, r0, new(0, s0 * .3f), new(0, s1 * .3f), new(1, s1 * .3f), new(1, s0 * .3f), floor);
                if (prevTop > prevC.y + .5f || top > c.y + .5f) {
                    var lt0 = new Vector3(l0.x, Mathf.Max(prevTop, l0.y), l0.z); var lt1 = new Vector3(l1.x, Mathf.Max(top, l1.y), l1.z);
                    var rt0 = new Vector3(r0.x, Mathf.Max(prevTop, r0.y), r0.z); var rt1 = new Vector3(r1.x, Mathf.Max(top, r1.y), r1.z);
                    var down = Vector3.up * .2f; // walls start just under the floor so no seam shows
                    m.Quad("concrete", l0 - down, lt0, lt1, l1 - down, new(s0 * .25f, 0), new(s0 * .25f, 1.6f), new(s1 * .25f, 1.6f), new(s1 * .25f, 0), wall);
                    m.Quad("concrete", r1 - down, rt1, rt0, r0 - down, new(s1 * .25f, 0), new(s1 * .25f, 1.6f), new(s0 * .25f, 1.6f), new(s0 * .25f, 0), wall);
                    if (prevTop > prevC.y + 4 && top > c.y + 4)
                        m.Quad("concrete", lt0, rt0, rt1, lt1, new(0, s0 * .25f), new(3, s0 * .25f), new(3, s1 * .25f), new(0, s1 * .25f), wall);
                }
                // the two rails (the tiles leave tunnel tracks out)
                foreach (float off in new[] { -.7175f, .7175f }) {
                    Vector3 a0 = prevC + prevR * off + Vector3.up * .16f, a1 = c + rt * off + Vector3.up * .16f, w0 = prevR * .04f, w1 = rt * .04f;
                    m.Quad("rail", a0 - w0, a1 - w1, a1 + w1, a0 + w0, Vector2.zero, Vector2.up, Vector2.one, Vector2.right, Color.white);
                }
                // a lamp on the wall every 25 m
                if (Mathf.FloorToInt(s1 / 25) != Mathf.FloorToInt(s0 / 25) && top > c.y + 4) {
                    var lp = c - rt * (TubeHalf - .15f) + Vector3.up * 3.6f;
                    TileBuilder.Box(m, "lamp", lp, new Vector3(.12f, .18f, .6f), new Vector2(rt.x, rt.z), Color.white);
                }
                prevS = s1;
            }
            prevC = c; prevR = rt; prevTop = top;
        }
        var go = m.Build(transform, "tunnel tube", true, false);
        return go;
    }
}
