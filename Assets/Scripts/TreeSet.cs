using System.Collections.Generic;
using UnityEngine;

/// The trees of one tile, drawn instanced in 64 m cells near the camera (the models baked by Gbg > Build Models).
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
        Count++;
    }

    public static float DrawRadius = 420, ShadowRadius = 140;

    void LateUpdate() {
        Load(); if (!meshes[0]) return;
        var cam = Camera.main; if (!cam) return; var cp = cam.transform.position;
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
