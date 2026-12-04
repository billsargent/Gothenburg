using System.Collections.Generic;
using UnityEngine;

/// Generated vehicle bodies. Local space: x right, y up, z forward; the origin is at road level,
/// half way along the body. Meshes are cached and shared.
public static class VehicleMeshes {
    static readonly Dictionary<string, (Mesh mesh, Material[] mats)> cache = new();

    public static readonly Color32[] CarColours = {
        new(235, 235, 232, 255), new(28, 30, 34, 255), new(150, 154, 160, 255), new(196, 198, 200, 255), new(120, 20, 24, 255),
        new(24, 52, 110, 255), new(40, 80, 60, 255), new(210, 210, 205, 255), new(70, 74, 80, 255), new(170, 120, 40, 255),
    };

    static void Box(MeshBuf b, string mat, Vector3 c, Vector3 size, Color32 col) {
        Vector3 h = size * .5f;
        Vector3[] p = { c + new Vector3(-h.x, -h.y, -h.z), c + new Vector3(h.x, -h.y, -h.z), c + new Vector3(h.x, h.y, -h.z), c + new Vector3(-h.x, h.y, -h.z),
                        c + new Vector3(-h.x, -h.y, h.z), c + new Vector3(h.x, -h.y, h.z), c + new Vector3(h.x, h.y, h.z), c + new Vector3(-h.x, h.y, h.z) };
        // each face wound so its front faces outward (MeshBuf.Quad: normal = cross(b - a, d - a))
        b.Quad(mat, p[4], p[7], p[3], p[0], Vector2.zero, Vector2.up, Vector2.one, Vector2.right, col); // left  (-x)
        b.Quad(mat, p[1], p[2], p[6], p[5], Vector2.zero, Vector2.up, Vector2.one, Vector2.right, col); // right (+x)
        b.Quad(mat, p[0], p[3], p[2], p[1], Vector2.zero, Vector2.up, Vector2.one, Vector2.right, col); // back  (-z)
        b.Quad(mat, p[5], p[6], p[7], p[4], Vector2.zero, Vector2.up, Vector2.one, Vector2.right, col); // front (+z)
        b.Quad(mat, p[3], p[7], p[6], p[2], Vector2.zero, Vector2.up, Vector2.one, Vector2.right, col); // top
        b.Quad(mat, p[0], p[1], p[5], p[4], Vector2.zero, Vector2.up, Vector2.one, Vector2.right, col); // bottom
    }

    static void Wheels(MeshBuf b, float halfTrack, float r, float w, params float[] zs) {
        foreach (var z in zs) foreach (var sx in new[] { -1f, 1f })
            Box(b, "tyre", new Vector3(sx * halfTrack, r, z), new Vector3(w, r * 2, r * 2), Color.white);
    }

    static (Mesh, Material[]) Make(string key, System.Action<MeshBuf> build) {
        if (cache.TryGetValue(key, out var c)) return c;
        var b = new MeshBuf(); build(b);
        var go = b.Build(null, key, true); // borrow MeshBuf.Build, then keep only its mesh and materials
        var mesh = go.GetComponent<MeshFilter>().sharedMesh; var mats = go.GetComponent<MeshRenderer>().sharedMaterials;
        Object.Destroy(go);
        return cache[key] = (mesh, mats);
    }

    public static GameObject Spawn(string key, System.Action<MeshBuf> build, Transform parent) {
        var (mesh, mats) = Make(key, build);
        var go = new GameObject(key); go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh; go.AddComponent<MeshRenderer>().sharedMaterials = mats;
        return go;
    }

    // ---------------------------------------------------------------- cars
    public static void Car(MeshBuf b, int variant, Color32 paint) {
        float L = variant == 2 ? 4.9f : variant == 1 ? 4.2f : 4.6f, W = 1.8f, H = variant == 2 ? 1.95f : 1.45f;
        Box(b, "vehicle", new Vector3(0, .62f, 0), new Vector3(W, .62f, L), paint);                        // lower body
        if (variant == 2) Box(b, "vehicle", new Vector3(0, 1.35f, -.25f), new Vector3(W - .04f, .9f, L - 1.3f), paint); // van box
        else Box(b, "vehicle", new Vector3(0, 1.17f, -.15f), new Vector3(W - .14f, .5f, L * .52f), paint); // cabin
        float gy = variant == 2 ? 1.45f : 1.17f, gl = variant == 2 ? L - 1.36f : L * .52f + .04f;
        Box(b, "vglass", new Vector3(0, gy, variant == 2 ? -.22f : -.15f), new Vector3(W - .1f, variant == 2 ? .5f : .4f, gl), Color.white);
        Box(b, "lamp", new Vector3(-.62f, .72f, L * .5f + .01f), new Vector3(.32f, .14f, .02f), Color.white);
        Box(b, "lamp", new Vector3(.62f, .72f, L * .5f + .01f), new Vector3(.32f, .14f, .02f), Color.white);
        Box(b, "vehicle", new Vector3(-.65f, .78f, -L * .5f - .01f), new Vector3(.3f, .14f, .02f), new Color32(170, 20, 20, 255));
        Box(b, "vehicle", new Vector3(.65f, .78f, -L * .5f - .01f), new Vector3(.3f, .14f, .02f), new Color32(170, 20, 20, 255));
        Wheels(b, .78f, .32f, .22f, L * .32f, -L * .32f);
    }

    // ---------------------------------------------------------------- buses and trams: hollow bodies you can ride in
    public static readonly Color32 BusBlue = new(0, 94, 170, 255), TramBlue = new(0, 100, 175, 255), TramWhite = new(238, 240, 240, 255);
    static readonly Color32 Lining = new(214, 216, 214, 255), FloorGrey = new(70, 74, 78, 255), Seat = new(40, 70, 130, 255), Grab = new(240, 196, 40, 255);

    /// Body of length L and width W as panels: a floor, side walls with see-through windows between belt and window top,
    /// a roof, and end walls where asked (with a windscreen). Inside are seats in pairs and yellow grab poles.
    static void Shell(MeshBuf b, float L, float W, float floorY, float belt, float winTop, float roof, Color32 low, Color32 up, bool front, bool back, int seatRows) {
        float hw = W * .5f, t = .08f;
        Box(b, "vehicle", new Vector3(0, floorY - .06f, 0), new Vector3(W, .12f, L), low);                    // floor slab
        Box(b, "vehicle", new Vector3(0, floorY + .005f, 0), new Vector3(W - 2 * t, .01f, L - .1f), FloorGrey); // floor covering
        Box(b, "vehicle", new Vector3(0, roof + .06f, 0), new Vector3(W, .12f, L), up);                       // roof
        Box(b, "vehicle", new Vector3(0, roof - .005f, 0), new Vector3(W - 2 * t, .01f, L - .1f), Lining);    // ceiling
        foreach (float sx in new[] { -1f, 1f }) {
            float x = sx * (hw - t * .5f), xi = sx * (hw - t - .005f);
            Box(b, "vehicle", new Vector3(x, (floorY - .25f + belt) * .5f, 0), new Vector3(t, belt - floorY + .25f, L), low);  // lower wall, down over the skirt
            Box(b, "vehicle", new Vector3(x, (winTop + roof) * .5f, 0), new Vector3(t, roof - winTop, L), up);                 // above the windows
            Box(b, "vehicle", new Vector3(xi, (floorY + belt) * .5f, 0), new Vector3(.01f, belt - floorY, L - .1f), Lining);
            Box(b, "vwindow", new Vector3(x, (belt + winTop) * .5f, 0), new Vector3(.03f, winTop - belt, L - .1f), Color.white);
            for (float z = -L * .5f + .05f; z <= L * .5f; z += 1.6f) Box(b, "vehicle", new Vector3(x, (belt + winTop) * .5f, z), new Vector3(t, winTop - belt, .1f), up); // window pillars
        }
        foreach (var (on, sz) in new[] { (front, 1f), (back, -1f) }) {
            if (!on) continue;
            float z = sz * (L * .5f - t * .5f);
            Box(b, "vehicle", new Vector3(0, (floorY + belt) * .5f, z), new Vector3(W, belt - floorY, t), low);
            Box(b, "vehicle", new Vector3(0, (winTop + roof) * .5f, z), new Vector3(W, roof - winTop, t), up);
            Box(b, "vwindow", new Vector3(0, (belt + winTop) * .5f, z), new Vector3(W - .1f, winTop - belt, .03f), Color.white);
        }
        // seats in pairs on both sides, facing forward, with a grab pole at every other row
        float pitch = .85f, z0 = -(seatRows - 1) * pitch * .5f;
        for (int r = 0; r < seatRows; r++) {
            float z = z0 + r * pitch;
            foreach (float sx in new[] { -1f, 1f }) {
                float x = sx * (hw - .55f);
                Box(b, "vehicle", new Vector3(x, floorY + .45f, z), new Vector3(.9f, .1f, .45f), Seat);
                Box(b, "vehicle", new Vector3(x, floorY + .74f, z - .22f), new Vector3(.9f, .52f, .08f), Seat);
                Box(b, "vehicle", new Vector3(x, floorY + .2f, z), new Vector3(.5f, .4f, .3f), FloorGrey);
                if (r % 2 == 0) Box(b, "vehicle", new Vector3(sx * (hw - 1.05f), (floorY + roof) * .5f, z + .3f), new Vector3(.04f, roof - floorY, .04f), Grab);
            }
        }
    }

    public static void Bus(MeshBuf b, string line) {
        const float L = 12f, W = 2.55f;
        Shell(b, L, W, .38f, 1.25f, 2.6f, 3.05f, BusBlue, BusBlue, true, true, 9);
        Box(b, "vehicle", new Vector3(0, 3.2f, -1), new Vector3(W - .3f, .2f, L - 4f), new Color32(220, 222, 224, 255)); // roof pods
        Box(b, "vehicle", new Vector3(-.75f, .85f, L * .5f - 1.1f), new Vector3(.7f, .9f, .7f), FloorGrey);              // driver's desk
        Sign(b, new Vector3(0, 2.83f, L * .5f + .02f), line);
        Box(b, "lamp", new Vector3(-.95f, .7f, L * .5f + .01f), new Vector3(.32f, .14f, .02f), Color.white); Box(b, "lamp", new Vector3(.95f, .7f, L * .5f + .01f), new Vector3(.32f, .14f, .02f), Color.white);
        Wheels(b, 1.05f, .5f, .3f, L * .5f - 2.6f, -L * .5f + 3.2f);
    }

    // ---------------------------------------------------------------- trams: one section, 10 m, low floor
    public static void TramSection(MeshBuf b, bool front, bool back, string line) {
        const float L = 10f, W = 2.65f;
        Shell(b, L, W, .4f, 1.3f, 2.55f, 3.3f, TramBlue, TramWhite, front, back, 8);
        Box(b, "vehicle", new Vector3(0, 3.5f, 0), new Vector3(1.6f, .3f, L * .6f), new Color32(200, 204, 208, 255)); // roof equipment
        if (front) { Sign(b, new Vector3(0, 2.92f, L * .5f + .02f), line);
                     Box(b, "lamp", new Vector3(-.9f, .75f, L * .5f + .01f), new Vector3(.3f, .14f, .02f), Color.white); Box(b, "lamp", new Vector3(.9f, .75f, L * .5f + .01f), new Vector3(.3f, .14f, .02f), Color.white); }
        if (back) Sign(b, new Vector3(0, 2.92f, -L * .5f - .02f), line, true);
        if (!front) Box(b, "tyre", new Vector3(0, 1.85f, L * .5f + .12f), new Vector3(W - .2f, 2.9f, .24f), Color.white);   // bellows to the next section
        if (front || back) { Box(b, "pole", new Vector3(0, 4.1f, front ? 1.5f : -1.5f), new Vector3(.08f, 1.1f, .08f), Color.white); Box(b, "pole", new Vector3(0, 4.65f, front ? 1.5f : -1.5f), new Vector3(1.6f, .05f, .05f), Color.white); } // pantograph
        Wheels(b, 1.0f, .33f, .25f, L * .3f, -L * .3f);
    }

    /// Line number on a dark plate, readable from the outside of the face it sits on.
    static void Sign(MeshBuf b, Vector3 c, string line, bool backFace = false) {
        Box(b, "signstop", c, new Vector3(1.1f, .42f, .04f), Color.white);
        if (!string.IsNullOrEmpty(line)) TileBuilder.Text(b, c, backFace ? new Vector2(0, -1) : new Vector2(0, 1), line, .3f, new Color32(255, 196, 40, 255), false);
    }
}
