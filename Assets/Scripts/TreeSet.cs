using System.Collections.Generic;
using UnityEngine;

/// The trees of one tile, drawn instanced in 64 m cells near the camera (the models baked by Gbg > Build Models), and
/// as flat cards further out, cut from an atlas rendered from the same models (CityWalk's distant trees).
public class TreeSet : MonoBehaviour {
    public static readonly string[] Names = { "Birch_1", "Birch_4", "Pine_2", "Tree_1", "Tree_3", "Tree_5", "Tree_8" };
    static readonly string[] Kinds = { "Birch", "Birch", "Pine", "Tree", "Tree", "Tree", "Tree" };
    static Mesh[] meshes; static Material[] bark, leaves;
    public static bool Ready { get { Load(); return meshes[0]; } }
    static void Load() {
        if (meshes != null) return;
        meshes = new Mesh[Names.Length]; bark = new Material[Names.Length]; leaves = new Material[Names.Length];
        for (int k = 0; k < Names.Length; k++) { meshes[k] = Resources.Load<Mesh>("Models/tree_" + Names[k]); bark[k] = Mats.Get($"tree_{Kinds[k]}_bark"); leaves[k] = Mats.Get($"tree_{Kinds[k]}_leaves"); }
    }

    class Cell { public Vector3 c; public readonly List<Matrix4x4>[] m = new List<Matrix4x4>[Names.Length]; }
    readonly Dictionary<(int, int), Cell> cells = new();
    public int Count { get; private set; }

    public void Add(int model, Vector3 p, float scale, float yaw) {
        var key = (Mathf.FloorToInt(p.x / 64), Mathf.FloorToInt(p.z / 64));
        if (!cells.TryGetValue(key, out var c)) cells[key] = c = new Cell { c = new Vector3(key.Item1 * 64 + 32, p.y, key.Item2 * 64 + 32) };
        (c.m[model] ??= new()).Add(Matrix4x4.TRS(p, Quaternion.Euler(0, yaw, 0), Vector3.one * scale));
        all.Add((model, p, scale)); Count++;
    }
    readonly List<(int k, Vector3 p, float s)> all = new();

    /// The origin moved (Origin.Move): the instance matrices are in Unity coordinates, so they move by -d.
    /// The cards are a child mesh of the tile and move with it. Cells stay keyed by their old position, which
    /// only groups them.
    public void Shift(Vector3 d) {
        foreach (var c in cells.Values) {
            c.c -= d;
            foreach (var l in c.m) if (l != null) for (int k = 0; k < l.Count; k++) { var m = l[k]; m.m03 -= d.x; m.m13 -= d.y; m.m23 -= d.z; l[k] = m; }
        }
    }

    // ---------------------------------------------------------------- distant cards
    static Material card; static readonly Vector4[] dims = new Vector4[7]; // width, height and the model's x offset, per kind
    /// The atlas: each model drawn once from the side, in a 4 x 2 grid of 512 px slots.
    static void Atlas() {
        if (card) return; Load();
        var sh = Resources.Load<Shader>("CityAlbedo"); var bs = Resources.Load<Shader>("CityBillboard"); if (!sh || !bs) return;
        var rt = new RenderTexture(2048, 1024, 16, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { useMipMap = true, autoGenerateMips = false, anisoLevel = 2, filterMode = FilterMode.Trilinear };
        rt.Create(); var cb = new UnityEngine.Rendering.CommandBuffer(); cb.SetRenderTarget(rt); cb.ClearRenderTarget(true, true, new Color(.16f, .22f, .08f, 0));
        var tmp = new List<Material>();
        for (int k = 0; k < Names.Length; k++) {
            if (!meshes[k]) continue; var b = meshes[k].bounds; float ww = Mathf.Max(b.size.x, b.size.z), hh = b.max.y;
            dims[k] = new Vector4(ww, hh, b.center.x, 0);
            cb.SetViewport(new Rect(k % 4 * 512, k / 4 * 512, 512, 512));
            cb.SetViewProjectionMatrices(Matrix4x4.TRS(new(0, 0, -50), Quaternion.identity, new(1, 1, -1)).inverse, Matrix4x4.Ortho(b.center.x - ww / 2, b.center.x + ww / 2, 0, hh, .1f, 100));
            var src = new[] { bark[k], leaves[k] };
            for (int s = 0; s < 2 && s < meshes[k].subMeshCount; s++) {
                var m = new Material(sh); m.SetTexture("_BaseMap", src[s].GetTexture("_BaseMap")); m.SetColor("_BaseColor", src[s].GetColor("_BaseColor"));
                m.SetFloat("_Clip", src[s].IsKeywordEnabled("_ALPHATEST_ON") ? 1 : 0); m.SetFloat("_Cutoff", src[s].HasProperty("_Cutoff") ? src[s].GetFloat("_Cutoff") : .4f);
                tmp.Add(m); cb.DrawMesh(meshes[k], Matrix4x4.identity, m, s, 0);
            }
        }
        Graphics.ExecuteCommandBuffer(cb); rt.GenerateMips(); cb.Release(); foreach (var m in tmp) Destroy(m);
        card = new Material(bs); card.SetTexture("_BaseMap", rt);
    }

    /// One mesh of upright cards for the whole tile, turned to the camera in the shader and hidden within DrawRadius.
    public void Cards() {
        Atlas(); if (!card || all.Count == 0) return;
        var v = new List<Vector3>(); var u = new List<Vector2>(); var d = new List<Vector4>(); var ix = new List<int>();
        foreach (var (k, p, s) in all) {
            float ww = dims[k].x * s, hh = dims[k].y * s; int b = v.Count;
            for (int q = 0; q < 4; q++) {
                float sx = q is 0 or 1 ? -.5f : .5f, uy = q is 1 or 2 ? 1 : 0;
                v.Add(p); u.Add(new((k % 4 + (sx + .5f) * .98f + .01f) / 4, (k / 4 + uy * .98f + .01f) / 2)); d.Add(new(sx, uy, ww, hh));
            }
            ix.Add(b); ix.Add(b + 1); ix.Add(b + 2); ix.Add(b); ix.Add(b + 2); ix.Add(b + 3);
        }
        var m = new Mesh { indexFormat = v.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16, name = "tree cards" };
        m.SetVertices(v); m.SetUVs(0, u); m.SetUVs(1, d); m.SetTriangles(ix, 0); m.RecalculateBounds();
        var bo = m.bounds; bo.Expand(new Vector3(16, 40, 16)); m.bounds = bo; m.UploadMeshData(true);
        var g = new GameObject("tree cards"); g.transform.SetParent(transform, false); g.AddComponent<MeshFilter>().sharedMesh = m;
        var r = g.AddComponent<MeshRenderer>(); r.sharedMaterial = card; r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.receiveShadows = false;
    }

    public static float DrawRadius = 420, ShadowRadius = 140; static int eyeFrame = -1;

    void LateUpdate() {
        Load(); if (!meshes[0]) return;
        var cam = Camera.main; if (!cam) return; var cp = cam.transform.position;
        if (Time.frameCount != eyeFrame) { eyeFrame = Time.frameCount; Shader.SetGlobalVector("_CityEye", cp); Shader.SetGlobalFloat("_CityTreeNear", DrawRadius); }
        foreach (var c in cells.Values) {
            float d2 = (new Vector2(c.c.x - cp.x, c.c.z - cp.z)).sqrMagnitude;
            if (d2 > (DrawRadius + 46) * (DrawRadius + 46)) continue;
            bool sh = d2 < ShadowRadius * ShadowRadius;
            for (int k = 0; k < Names.Length; k++) {
                var l = c.m[k]; if (l == null || l.Count == 0 || !meshes[k]) continue;
                var rpB = new RenderParams(bark[k]) { shadowCastingMode = sh ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.Off, receiveShadows = true };
                var rpL = new RenderParams(leaves[k]) { shadowCastingMode = rpB.shadowCastingMode, receiveShadows = true };
                Graphics.RenderMeshInstanced(rpB, meshes[k], 0, l);
                Graphics.RenderMeshInstanced(rpL, meshes[k], 1, l);
            }
        }
    }
}
