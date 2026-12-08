using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

/// Bakes the car and tree models (CC0, copied from CityWalk) into single meshes with fixed submeshes, saved under
/// Resources/Models for CarModels and Trees to draw: cars as body, wheels, glass, interior; trees as bark, leaves.
/// Local space: x right, y up, z forward, the origin on the ground in the middle.
public static class GbgModels {
    const string Out = "Assets/Resources/Models", MatDir = "Assets/Resources/Mats";
    public static readonly (string n, string ext, float len, bool flip, string wheel)[] Cars = {
        ("Hatchback", "obj", 4.05f, false, "wheelsA"), ("SUV", "obj", 4.75f, true, "wheelsB"), ("Pickup", "dae", 5.4f, true, "wheelsC"), ("Prius_Hybrid", "obj", 4.5f, false, "wheelsA") };
    public static readonly (string n, float h, string kind)[] TreeDefs = {
        ("Birch_1", 13, "Birch"), ("Birch_4", 11, "Birch"), ("Pine_2", 16, "Pine"), ("Tree_1", 10, "Tree"), ("Tree_3", 12, "Tree"), ("Tree_5", 9, "Tree"), ("Tree_8", 11, "Tree") };
    public static readonly Color[] Paints = { H("E9E9E5"), H("24262A"), H("8F969C"), H("B9BEC2"), H("A8242B"), H("1F3F77"), H("22523F"), H("5E7486"), H("6B2030"), H("C9B48A") };
    static Color H(string h) { ColorUtility.TryParseHtmlString("#" + h, out var c); return c; }

    static Material Save(Material m, string n) {
        var path = $"{MatDir}/{n}.mat"; var old = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (old) { old.shader = m.shader; old.CopyPropertiesFromMaterial(m); old.shaderKeywords = m.shaderKeywords; old.renderQueue = m.renderQueue; old.enableInstancing = true; EditorUtility.SetDirty(old); return old; }
        m.name = n; m.enableInstancing = true; AssetDatabase.CreateAsset(m, path); return m;
    }
    static void SaveMesh(Mesh m, string n) {
        var path = $"{Out}/{n}.asset"; AssetDatabase.DeleteAsset(path); m.name = n; AssetDatabase.CreateAsset(m, path);
    }

    /// Everything under root merged into root's space, each triangle sent to the submesh 'slot' picks for its renderer and material.
    static Mesh Merge(GameObject root, int slots, System.Func<Renderer, Material, int> slot) {
        var v = new List<Vector3>(); var n = new List<Vector3>(); var uv = new List<Vector2>(); var tris = new List<int>[slots];
        for (int s = 0; s < slots; s++) tris[s] = new();
        var w2l = root.transform.worldToLocalMatrix;
        foreach (var mf in root.GetComponentsInChildren<MeshFilter>()) {
            var r = mf.GetComponent<Renderer>(); var m = mf.sharedMesh; if (!r || !m) continue;
            var M = w2l * mf.transform.localToWorldMatrix; int b = v.Count;
            var mv = m.vertices; var mn = m.normals; var mu = m.uv;
            for (int k = 0; k < mv.Length; k++) { v.Add(M.MultiplyPoint3x4(mv[k])); n.Add(k < mn.Length ? M.MultiplyVector(mn[k]).normalized : Vector3.up); uv.Add(k < mu.Length ? mu[k] : Vector2.zero); }
            bool flip = M.determinant < 0;
            for (int sm = 0; sm < m.subMeshCount; sm++) {
                int s = slot(r, sm < r.sharedMaterials.Length ? r.sharedMaterials[sm] : null); if (s < 0) continue;
                var t = m.GetTriangles(sm);
                for (int k = 0; k < t.Length; k += 3) { tris[s].Add(b + t[k]); tris[s].Add(b + (flip ? t[k + 2] : t[k + 1])); tris[s].Add(b + (flip ? t[k + 1] : t[k + 2])); }
            }
        }
        var mesh = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
        mesh.SetVertices(v); mesh.SetNormals(n); mesh.SetUVs(0, uv); mesh.subMeshCount = slots;
        for (int s = 0; s < slots; s++) mesh.SetTriangles(tris[s], s);
        mesh.RecalculateBounds(); mesh.RecalculateTangents(); mesh.Optimize();
        return mesh;
    }

    [MenuItem("Gbg/Build Models")]
    public static void Build() {
        Directory.CreateDirectory(Out);
        var lit = Shader.Find("City/Lit");
        // ---------------------------------------------------------------- cars
        foreach (var df in Cars) {
            var src = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Art/Vehicles/{df.n}.{df.ext}");
            if (!src) { Debug.LogError("no model " + df.n); continue; }
            var root = new GameObject("car"); var mid = new GameObject("mid").transform; mid.SetParent(root.transform, false);
            var inst = Object.Instantiate(src, mid);
            if (df.ext == "obj") inst.transform.localRotation = Quaternion.Euler(-90, 0, 0) * inst.transform.localRotation;
            mid.localRotation = Quaternion.Euler(0, df.flip ? 180 : 0, 0);
            Bounds B() { var b = new Bounds(); bool f = true; foreach (var r in root.GetComponentsInChildren<Renderer>()) { if (f) { b = r.bounds; f = false; } else b.Encapsulate(r.bounds); } return b; }
            var bb = B(); mid.localScale *= df.len / bb.size.z; bb = B(); mid.position -= new Vector3(bb.center.x, bb.min.y, bb.center.z);
            var mesh = Merge(root, 4, (r, m) => {
                string nm = r.name.ToLower(), mn = m ? m.name.ToLower() : "";
                if (nm.Contains("window") || mn.Contains("window") || mn.Contains("glass")) return 2;
                if (nm.Contains("interior") || nm.Contains("steering")) return 3;
                if (nm.StartsWith("wheel") || mn.Contains("wheel")) return 1;
                return 0;
            });
            Object.DestroyImmediate(root);
            SaveMesh(mesh, "car_" + df.n);
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>($"Assets/Art/Vehicles/{df.n}_tex.png");
            for (int i = 0; i < Paints.Length; i++) {
                var m = new Material(lit); m.SetTexture("_BaseMap", tex); m.SetFloat("_Paint", 1); m.SetColor("_PaintColor", Paints[i]);
                m.SetFloat("_Smoothness", .85f); m.SetFloat("_Spec", .35f); m.SetFloat("_Refl", .6f); Save(m, $"car_{df.n}_{i}");
            }
            var wm = new Material(lit); wm.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>($"Assets/Art/Vehicles/{df.wheel}.png")); wm.SetFloat("_Smoothness", .4f); Save(wm, "car_" + df.wheel);
        }
        var im = new Material(lit); im.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Art/Vehicles/prius_int.png")); Save(im, "car_interior");
        // ---------------------------------------------------------------- trees
        foreach (var kind in new[] { "Birch", "Pine", "Tree" }) {
            string bark = kind == "Birch" ? "Birch_Bark.png" : "Tree_Bark.jpg", leaves = kind == "Birch" ? "Birch_Leaves_Green.png" : kind == "Pine" ? "Pine_Leaves.png" : "Tree_Leaves.png";
            var bm = new Material(lit); bm.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Art/Trees/" + bark)); bm.SetFloat("_Smoothness", .1f); bm.SetFloat("_Spec", .03f); Save(bm, $"tree_{kind}_bark");
            var lm = new Material(lit); lm.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Art/Trees/" + leaves));
            lm.SetColor("_BaseColor", new Color(.80f, .86f, .72f)); lm.SetFloat("_Decid", kind == "Pine" ? 0 : 1); lm.EnableKeyword("_ALPHATEST_ON"); lm.SetFloat("_AlphaTest", 1);
            lm.SetFloat("_Cull", 0); lm.SetFloat("_Wind", 1); lm.SetFloat("_Spec", .03f); lm.SetFloat("_Smoothness", .15f); lm.renderQueue = 2450; Save(lm, $"tree_{kind}_leaves");
        }
        foreach (var df in TreeDefs) {
            var src = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Art/Trees/{df.n}.fbx"); if (!src) { Debug.LogError("no tree " + df.n); continue; }
            var root = new GameObject("tree"); var inst = Object.Instantiate(src, root.transform);
            Bounds b = new(); bool f = true; foreach (var r in root.GetComponentsInChildren<Renderer>()) { if (f) { b = r.bounds; f = false; } else b.Encapsulate(r.bounds); }
            inst.transform.localScale *= df.h / b.size.y; b.center *= df.h / b.size.y; b.size *= df.h / b.size.y;
            inst.transform.position -= new Vector3(b.center.x, b.min.y, b.center.z);
            var mesh = Merge(root, 2, (r, m) => (m ? m.name.ToLower() : "").Contains("lea") ? 1 : 0);
            Object.DestroyImmediate(root);
            SaveMesh(mesh, "tree_" + df.n);
        }
        AssetDatabase.SaveAssets(); AssetDatabase.Refresh();
        Debug.Log("Gbg: car and tree models built");
    }
}
