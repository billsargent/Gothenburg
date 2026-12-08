using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// Collects geometry per material and turns it into one mesh with a submesh per material.
/// UVs are in metres unless given; the materials' tiling says how many metres one texture covers.
public class MeshBuf {
    class Sub { public readonly List<int> i = new(); }
    readonly List<Vector3> v = new(), n = new(); readonly List<Vector2> u = new(); readonly List<Color32> c = new();
    readonly Dictionary<string, Sub> subs = new();
    public int VertexCount => v.Count;
    /// Added to the y of every vertex written while set (used to stand a building or sign on the ground).
    public float yOff;

    Sub S(string mat) { if (!subs.TryGetValue(mat, out var s)) subs[mat] = s = new Sub(); return s; }
    int V(Vector3 p, Vector3 nn, Vector2 uv, Color32 col) { p.y += yOff; v.Add(p); n.Add(nn); u.Add(uv); c.Add(col); return v.Count - 1; }

    /// Quad a-b-c-d, wound so its front faces the side the corners appear clockwise from.
    public void Quad(string mat, Vector3 a, Vector3 b, Vector3 cc, Vector3 d, Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud, Color32 col) {
        var nn = Vector3.Cross(b - a, d - a).normalized; var s = S(mat);
        int i0 = V(a, nn, ua, col), i1 = V(b, nn, ub, col), i2 = V(cc, nn, uc, col), i3 = V(d, nn, ud, col);
        s.i.Add(i0); s.i.Add(i1); s.i.Add(i2); s.i.Add(i0); s.i.Add(i2); s.i.Add(i3);
    }
    public void Tri(string mat, Vector3 a, Vector3 b, Vector3 cc, Vector2 ua, Vector2 ub, Vector2 uc, Color32 col) {
        var nn = Vector3.Cross(b - a, cc - a).normalized; var s = S(mat);
        s.i.Add(V(a, nn, ua, col)); s.i.Add(V(b, nn, ub, col)); s.i.Add(V(cc, nn, uc, col));
    }
    /// Vertical wall from p0 to p1 between y0 and y1, facing right of the direction p0 -> p1 (outward for a CCW ring). u starts at u0.
    public void Wall(string mat, Vector2 p0, Vector2 p1, float y0, float y1, float u0, Color32 col) {
        float l = Vector2.Distance(p0, p1);
        Quad(mat, new(p0.x, y0, p0.y), new(p0.x, y1, p0.y), new(p1.x, y1, p1.y), new(p1.x, y0, p1.y),
            new(u0, y0), new(u0, y1), new(u0 + l, y1), new(u0 + l, y0), col);
    }
    /// Horizontal polygon (with holes) at height y, facing up (or down). Planar UVs in metres.
    public void Flat(string mat, List<Vector2[]> rings, float y, Color32 col, bool up = true, float uvRot = 0) {
        var pts = new List<Vector2>(); var tri = new List<int>();
        Geo.Triangulate(rings, pts, tri); if (tri.Count == 0) return;
        var s = S(mat); int b = v.Count; var nn = up ? Vector3.up : Vector3.down;
        float cs = Mathf.Cos(uvRot), sn = Mathf.Sin(uvRot);
        foreach (var p in pts) V(new(p.x, y, p.y), nn, new(p.x * cs - p.y * sn, p.x * sn + p.y * cs), col);
        for (int k = 0; k < tri.Count; k += 3) {
            if (up) { s.i.Add(b + tri[k]); s.i.Add(b + tri[k + 1]); s.i.Add(b + tri[k + 2]); }
            else { s.i.Add(b + tri[k]); s.i.Add(b + tri[k + 2]); s.i.Add(b + tri[k + 1]); }
        }
    }
    /// Raw triangles (already wound) with per-vertex positions; used for roofs with slopes.
    public void Mesh(string mat, Vector3[] pts, int[] tri, Color32 col, float uvRot) {
        var s = S(mat); float cs = Mathf.Cos(uvRot), sn = Mathf.Sin(uvRot);
        for (int k = 0; k < tri.Length; k += 3) {
            Vector3 a = pts[tri[k]], b = pts[tri[k + 1]], cc = pts[tri[k + 2]];
            var nn = Vector3.Cross(b - a, cc - a); if (nn.sqrMagnitude < 1e-10f) continue; nn.Normalize();
            foreach (var p in new[] { a, b, cc }) {
                Vector2 uv;
                if (Mathf.Abs(nn.y) < .2f) { var tg = Vector3.Cross(Vector3.up, nn).normalized; uv = new(Vector3.Dot(p, tg), p.y); } // vertical (gable ends)
                else { var x = p.x * cs - p.z * sn; var z = p.x * sn + p.z * cs; uv = new(x, z / Mathf.Max(.3f, Mathf.Abs(nn.y))); } // roof axes, stretched along the pitch
                s.i.Add(V(p, nn, uv, col));
            }
        }
    }

    public bool Empty => v.Count == 0;

    /// Build into a child GameObject. Materials come from Mats by name.
    public GameObject Build(Transform parent, string name, bool shadows = true, bool collider = false, bool tangents = true) {
        if (v.Count == 0) return null;
        var go = new GameObject(name); go.transform.SetParent(parent, false);
        var m = new Mesh { name = name, indexFormat = v.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
        m.SetVertices(v); m.SetNormals(n); m.SetUVs(0, u); m.SetColors(c);
        var mats = new List<Material>(); m.subMeshCount = subs.Count; int k = 0;
        foreach (var kv in subs) { m.SetTriangles(kv.Value.i, k++, false); mats.Add(Mats.Get(kv.Key)); }
        m.RecalculateBounds(); if (tangents) m.RecalculateTangents(); // only normal-mapped materials need them
        go.AddComponent<MeshFilter>().sharedMesh = m;
        var mr = go.AddComponent<MeshRenderer>(); mr.sharedMaterials = mats.ToArray();
        mr.shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
        if (collider) go.AddComponent<MeshCollider>().sharedMesh = m;
        return go;
    }

    /// Collider-only mesh (no renderer).
    public static GameObject ColliderOnly(Transform parent, string name, List<Vector3> pts, List<int> tri) {
        if (tri.Count == 0) return null;
        var go = new GameObject(name); go.transform.SetParent(parent, false);
        var m = new Mesh { name = name, indexFormat = pts.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
        m.SetVertices(pts); m.SetTriangles(tri, 0); m.RecalculateBounds();
        go.AddComponent<MeshCollider>().sharedMesh = m; return go;
    }
}
