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

    /// A round wheel: a 16-sided tyre with its axle along x, and a lighter hub on the outer face (side sx).
    static void RoundWheel(MeshBuf b, Vector3 c, float r, float w, float sx) {
        const int N = 16; float x0 = c.x - w * .5f, x1 = c.x + w * .5f; var tyre = new Color32(255, 255, 255, 255);
        Vector3 P(float x, int k, float rad) { float a = k * Mathf.PI * 2 / N; return new Vector3(x, c.y + Mathf.Cos(a) * rad, c.z + Mathf.Sin(a) * rad); }
        for (int k = 0; k < N; k++) {
            b.Quad("tyre", P(x0, k, r), P(x0, k + 1, r), P(x1, k + 1, r), P(x1, k, r), Vector2.zero, Vector2.up, Vector2.one, Vector2.right, tyre); // tread
            b.Quad("tyre", P(x1, k, r), P(x1, k + 1, r), new Vector3(x1, c.y, c.z), new Vector3(x1, c.y, c.z), Vector2.zero, Vector2.up, Vector2.one, Vector2.right, tyre); // +x side
            b.Quad("tyre", P(x0, k + 1, r), P(x0, k, r), new Vector3(x0, c.y, c.z), new Vector3(x0, c.y, c.z), Vector2.zero, Vector2.up, Vector2.one, Vector2.right, tyre); // -x side
            float xh = sx > 0 ? x1 + .01f : x0 - .01f; var hub = new Color32(150, 154, 160, 255);
            if (sx > 0) b.Quad("vehicle", P(xh, k, r * .55f), P(xh, k + 1, r * .55f), new Vector3(xh, c.y, c.z), new Vector3(xh, c.y, c.z), Vector2.zero, Vector2.up, Vector2.one, Vector2.right, hub);
            else b.Quad("vehicle", P(xh, k + 1, r * .55f), P(xh, k, r * .55f), new Vector3(xh, c.y, c.z), new Vector3(xh, c.y, c.z), Vector2.zero, Vector2.up, Vector2.one, Vector2.right, hub);
        }
    }

    /// The stretches of [-L/2, L/2] outside the wheel arches (centred at 'arches', radius ra).
    static List<(float a, float b)> Spans(float L, float[] arches, float ra) {
        var o = new List<(float, float)>(); float z = -L * .5f;
        var sorted = new List<float>(arches); sorted.Sort();
        foreach (var c in sorted) { if (c - ra > z) o.Add((z, c - ra)); z = c + ra; }
        if (L * .5f > z) o.Add((z, L * .5f));
        return o;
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
    /// 'arches' (bus wheels): the z of each axle, where the lower walls and the floor edge leave a wheel arch of
    /// radius 'ra' around a wheel centre at height 'ry', with a dark wheel housing behind it.
    static void Shell(MeshBuf b, float L, float W, float floorY, float belt, float winTop, float roof, Color32 low, Color32 up, bool front, bool back, int seatRows,
                      float[] arches = null, float ra = .62f, float ry = .5f, bool train = false) {
        float hw = W * .5f, t = .08f, edge = .62f, skirt = floorY - .25f;
        if (arches == null) Box(b, "vehicle", new Vector3(0, floorY - .06f, 0), new Vector3(W, .12f, L), low); // floor slab
        else {
            Box(b, "vehicle", new Vector3(0, floorY - .06f, 0), new Vector3(W - 2 * edge, .12f, L), low);
            foreach (var (za, zb) in Spans(L, arches, ra)) foreach (float sx in new[] { -1f, 1f })
                Box(b, "vehicle", new Vector3(sx * (hw - edge * .5f), floorY - .06f, (za + zb) * .5f), new Vector3(edge, .12f, zb - za), low);
            var dark = new Color32(34, 36, 40, 255);
            foreach (float zc in arches) foreach (float sx in new[] { -1f, 1f }) {
                Box(b, "tyre", new Vector3(sx * (hw - edge), (skirt + ry + ra + .06f) * .5f, zc), new Vector3(.04f, ry + ra + .06f - skirt, 2 * ra), dark);       // inner side of the well
                Box(b, "tyre", new Vector3(sx * (hw - t - (edge - t) * .5f), ry + ra + .08f, zc), new Vector3(edge - t, .04f, 2 * ra), dark);                       // top of the well
            }
        }
        if (arches == null) Box(b, "vehicle", new Vector3(0, floorY + .005f, 0), new Vector3(W - 2 * t, .01f, L - .1f), FloorGrey); // floor covering
        else { // round the wheel wells
            Box(b, "vehicle", new Vector3(0, floorY + .005f, 0), new Vector3(W - 2 * edge, .01f, L - .1f), FloorGrey);
            foreach (var (za, zb) in Spans(L - .1f, arches, ra)) foreach (float sx in new[] { -1f, 1f })
                Box(b, "vehicle", new Vector3(sx * (hw - (edge + t) * .5f), floorY + .005f, (za + zb) * .5f), new Vector3(edge - t, .01f, zb - za), FloorGrey);
        }
        Box(b, "vehicle", new Vector3(0, roof + .06f, 0), new Vector3(W, .12f, L), up);                       // roof
        Box(b, "vehicle", new Vector3(0, roof - .005f, 0), new Vector3(W - 2 * t, .01f, L - .1f), Lining);    // ceiling
        foreach (float sx in new[] { -1f, 1f }) {
            float x = sx * (hw - t * .5f), xi = sx * (hw - t - .005f);
            if (arches == null) Box(b, "vehicle", new Vector3(x, (skirt + belt) * .5f, 0), new Vector3(t, belt - skirt, L), low);  // lower wall, down over the skirt
            else {
                foreach (var (za, zb) in Spans(L, arches, ra)) Box(b, "vehicle", new Vector3(x, (skirt + belt) * .5f, (za + zb) * .5f), new Vector3(t, belt - skirt, zb - za), low);
                // over each arch: thin upright slices down to the arch's curve
                const int n = 14;
                foreach (float zc in arches) for (int q = 0; q < n; q++) {
                    float s0 = zc - ra + 2 * ra * q / n, s1 = zc - ra + 2 * ra * (q + 1) / n, dz = (s0 + s1) * .5f - zc;
                    float lo = ry + Mathf.Sqrt(Mathf.Max(0, ra * ra - dz * dz)) + .06f;
                    Box(b, "vehicle", new Vector3(x, (lo + belt) * .5f, (s0 + s1) * .5f), new Vector3(t, belt - lo, s1 - s0 + .002f), low);
                }
            }
            Box(b, "vehicle", new Vector3(x, (winTop + roof) * .5f, 0), new Vector3(t, roof - winTop, L), up);                 // above the windows
            if (arches == null) Box(b, "vehicle", new Vector3(xi, (floorY + belt) * .5f, 0), new Vector3(.01f, belt - floorY, L - .1f), Lining);
            else { // the lining stops at the wheel arches (the well's own walls close them off)
                foreach (var (za, zb) in Spans(L - .1f, arches, ra)) Box(b, "vehicle", new Vector3(xi, (floorY + belt) * .5f, (za + zb) * .5f), new Vector3(.01f, belt - floorY, zb - za), Lining);
                foreach (float zc in arches) Box(b, "vehicle", new Vector3(xi, (ry + ra + .1f + belt) * .5f, zc), new Vector3(.01f, belt - ry - ra - .1f, 2 * ra), Lining);
            }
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
        // seats in pairs on both sides, facing forward, with a grab pole at every other row; a train has high-backed
        // seats with headrests, no poles, and luggage racks along the walls over the windows
        float pitch = .85f, z0 = -(seatRows - 1) * pitch * .5f;
        if (train) foreach (float sx in new[] { -1f, 1f }) {
            Box(b, "vehicle", new Vector3(sx * (hw - .3f), winTop + .02f, 0), new Vector3(.5f, .03f, L - 1f), RackGrey);          // rack
            Box(b, "vehicle", new Vector3(sx * (hw - .54f), winTop - .02f, 0), new Vector3(.03f, .08f, L - 1f), RackGrey);         // its front rail
        }
        for (int r = 0; r < seatRows; r++) {
            float z = z0 + r * pitch;
            bool overWheel = false; if (arches != null) foreach (float zc in arches) if (Mathf.Abs(z - zc) < ra + .35f) overWheel = true;
            if (overWheel) continue; // the wheel housing stands there
            foreach (float sx in new[] { -1f, 1f }) {
                float x = sx * (hw - .55f);
                if (train) {
                    Box(b, "vehicle", new Vector3(x, floorY + .45f, z), new Vector3(.95f, .14f, .5f), TrainSeat);
                    Box(b, "vehicle", new Vector3(x, floorY + .9f, z - .25f), new Vector3(.95f, .8f, .12f), TrainSeat);          // high back
                    foreach (float px in new[] { -.23f, .23f })
                        Box(b, "vehicle", new Vector3(x + px, floorY + 1.36f, z - .25f), new Vector3(.38f, .16f, .14f), Headrest);
                    foreach (float px in new[] { -.49f, .49f }) Box(b, "vehicle", new Vector3(x + px, floorY + .62f, z), new Vector3(.05f, .06f, .44f), FloorGrey); // armrests
                    Box(b, "vehicle", new Vector3(x, floorY + .2f, z), new Vector3(.6f, .4f, .3f), FloorGrey);
                    continue;
                }
                Box(b, "vehicle", new Vector3(x, floorY + .45f, z), new Vector3(.9f, .1f, .45f), Seat);
                Box(b, "vehicle", new Vector3(x, floorY + .74f, z - .22f), new Vector3(.9f, .52f, .08f), Seat);
                Box(b, "vehicle", new Vector3(x, floorY + .2f, z), new Vector3(.5f, .4f, .3f), FloorGrey);
                if (r % 2 == 0) Box(b, "vehicle", new Vector3(sx * (hw - 1.05f), (floorY + roof) * .5f, z + .3f), new Vector3(.04f, roof - floorY, .04f), Grab);
            }
        }
    }

    public static void Bus(MeshBuf b, string line) {
        const float L = 12f, W = 2.55f;
        float zf = L * .5f - 2.6f, zr = -L * .5f + 3.2f;
        Shell(b, L, W, .38f, 1.25f, 2.6f, 3.05f, BusBlue, BusBlue, true, true, 9, new[] { zf, zr });
        Box(b, "vehicle", new Vector3(0, 3.2f, -1), new Vector3(W - .3f, .2f, L - 4f), new Color32(220, 222, 224, 255)); // roof pods
        Box(b, "vehicle", new Vector3(-.75f, .85f, L * .5f - 1.1f), new Vector3(.7f, .9f, .7f), FloorGrey);              // driver's desk
        Sign(b, new Vector3(0, 2.83f, L * .5f + .02f), line);
        Box(b, "lamp", new Vector3(-.95f, .7f, L * .5f + .01f), new Vector3(.32f, .14f, .02f), Color.white); Box(b, "lamp", new Vector3(.95f, .7f, L * .5f + .01f), new Vector3(.32f, .14f, .02f), Color.white);
        foreach (float z in new[] { zf, zr }) foreach (float sx in new[] { -1f, 1f }) RoundWheel(b, new Vector3(sx * (W * .5f - .26f), .5f, z), .5f, .3f, sx);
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

    // ---------------------------------------------------------------- long-distance train
    /// A generic electric regional train (no operator's livery): grey with a dark blue band, high floor, 25 m cars
    /// with a gangway between them, two bogies each and a rounded nose on the end cars.
    public static readonly Color32 TrainGrey = new(204, 207, 210, 255), TrainBand = new(30, 46, 82, 255);
    static readonly Color32 TrainSeat = new(52, 64, 92, 255), Headrest = new(214, 210, 200, 255), RackGrey = new(150, 154, 158, 255); // blue cloth, light headrest covers, metal racks
    public const float TrainL = 25f, TrainW = 3.0f, TrainFloor = 1.15f;
    const int TrainRows = 26;
    public static void TrainCar(MeshBuf b, bool front, bool back) {
        const float L = TrainL, W = TrainW, roof = 3.85f;
        Shell(b, L, W, TrainFloor, 2.05f, 2.95f, roof, TrainBand, TrainGrey, false, false, TrainRows, train: true);
        var dark = new Color32(46, 48, 52, 255);
        Box(b, "vehicle", new Vector3(0, .78f, 0), new Vector3(W - .5f, .55f, L - 6f), dark);                  // equipment under the floor
        Box(b, "vehicle", new Vector3(0, roof + .2f, 0), new Vector3(W - .5f, .2f, L - 2f), TrainGrey);        // roof fairing
        foreach (float sz in new[] { 1f, -1f }) {
            bool nose = sz > 0 ? front : back; float z = sz * L * .5f;
            if (nose) {
                // a cab end: wall, a sloped windscreen in a nose 1.6 m long, headlamps, and a coupler skirt
                Box(b, "vehicle", new Vector3(0, (TrainFloor + roof) * .5f, z - sz * .04f), new Vector3(W, roof - TrainFloor, .08f), TrainGrey);
                for (int q = 0; q < 8; q++) {
                    float a = q / 8f, a1 = (q + 1) / 8f, zz = z + sz * 1.6f * (a + a1) * .5f;
                    float top = Mathf.Lerp(roof, 1.6f, a1 * a1), w = Mathf.Lerp(W, W * .72f, a * a);
                    Box(b, a < .45f ? "vwindow" : "vehicle", new Vector3(0, (.55f + top) * .5f, zz), new Vector3(w, top - .55f, 1.6f / 8 + .01f), a < .45f ? Color.white : TrainGrey);
                }
                Box(b, "vehicle", new Vector3(0, .9f, z + sz * .9f), new Vector3(W * .9f, .7f, 1.8f), TrainBand);
                foreach (float sx in new[] { -1f, 1f }) Box(b, "lamp", new Vector3(sx * .85f, 1.25f, z + sz * 1.55f), new Vector3(.3f, .12f, .05f), sz > 0 ? Color.white : new Color32(255, 40, 30, 255));
            } else {
                Box(b, "vehicle", new Vector3(0, (TrainFloor + roof) * .5f, z - sz * .04f), new Vector3(W, roof - TrainFloor, .08f), TrainGrey);
                Box(b, "tyre", new Vector3(0, (TrainFloor + roof) * .5f + .1f, z + sz * .2f), new Vector3(W - .5f, roof - TrainFloor - .2f, .4f), Color.white); // gangway bellows
            }
        }
        // two bogies: a frame and two wheelsets each
        foreach (float zc in new[] { L * .5f - 3.2f, -L * .5f + 3.2f }) {
            Box(b, "vehicle", new Vector3(0, .55f, zc), new Vector3(W - .7f, .35f, 3.2f), dark);
            Wheels(b, .72f, .45f, .16f, zc - 1.25f, zc + 1.25f);
        }
        if (front) { Box(b, "pole", new Vector3(0, roof + .75f, L * .25f), new Vector3(.08f, 1.1f, .08f), Color.white); Box(b, "pole", new Vector3(0, roof + 1.3f, L * .25f), new Vector3(1.6f, .05f, .05f), Color.white); }
    }
    public static readonly Vector3[] TrainSeats = Seats(TrainL, TrainW, TrainFloor, TrainRows, null, .62f);

    // ---------------------------------------------------------------- passengers
    /// Seat positions (seat surface, middle of one person's place) of a bus and of a tram section, matching the seat
    /// rows Shell lays out: two places per double seat.
    public static readonly Vector3[] BusSeats = Seats(12f, 2.55f, .38f, 9, new[] { 12f * .5f - 2.6f, -12f * .5f + 3.2f }, .62f);
    public static readonly Vector3[] TramSeats = Seats(10f, 2.65f, .4f, 8, null, .62f);
    static Vector3[] Seats(float L, float W, float floorY, int seatRows, float[] arches, float ra) {
        var l = new List<Vector3>(); float hw = W * .5f, pitch = .85f, z0 = -(seatRows - 1) * pitch * .5f;
        for (int r = 0; r < seatRows; r++) {
            float z = z0 + r * pitch; bool overWheel = false;
            if (arches != null) foreach (float zc in arches) if (Mathf.Abs(z - zc) < ra + .35f) overWheel = true;
            if (overWheel) continue;
            foreach (float sx in new[] { -1f, 1f }) foreach (float px in new[] { -.22f, .22f }) l.Add(new Vector3(sx * (hw - .55f) + px, floorY + .5f, z + .02f));
        }
        return l.ToArray();
    }

    static readonly Color32[] Jackets = { new(30, 34, 40, 255), new(60, 66, 74, 255), new(120, 30, 34, 255), new(30, 60, 110, 255), new(190, 170, 140, 255), new(40, 90, 60, 255), new(200, 200, 196, 255), new(160, 90, 40, 255), new(90, 50, 110, 255), new(220, 180, 40, 255) };
    static readonly Color32[] Trousers = { new(28, 30, 36, 255), new(40, 55, 90, 255), new(70, 70, 74, 255), new(120, 104, 80, 255), new(20, 20, 22, 255) };
    static readonly Color32[] Skins = { new(240, 205, 180, 255), new(224, 180, 150, 255), new(190, 140, 105, 255), new(140, 95, 65, 255), new(95, 65, 45, 255) };
    static readonly Color32[] Hairs = { new(40, 30, 22, 255), new(90, 60, 35, 255), new(200, 170, 110, 255), new(150, 150, 150, 255), new(20, 18, 18, 255), new(140, 60, 30, 255) };
    public const int PersonVariants = 40;

    /// A plain figure facing +z. Seated: the origin is on the seat under the hips, feet on the floor half a metre
    /// below. Standing: the origin is between the feet.
    public static void Person(MeshBuf b, bool seated, int variant) {
        uint h = (uint)variant * 2654435761u;
        Color32 jk = Jackets[h % Jackets.Length], tr = Trousers[(h >> 8) % Trousers.Length], sk = Skins[(h >> 12) % Skins.Length], hr = Hairs[(h >> 16) % Hairs.Length], shoe = new(25, 25, 28, 255);
        float tall = .92f + ((h >> 20) % 16) / 100f; // 0.92 to 1.07
        if (seated) {
            Box(b, "vehicle", new Vector3(0, .08f, .2f), new Vector3(.34f, .15f, .42f), tr);       // thighs
            Box(b, "vehicle", new Vector3(0, -.22f, .4f), new Vector3(.3f, .45f, .13f), tr);       // shins
            Box(b, "vehicle", new Vector3(0, -.46f, .46f), new Vector3(.3f, .08f, .22f), shoe);
            Box(b, "vehicle", new Vector3(0, .42f * tall, -.02f), new Vector3(.4f, .56f * tall, .24f), jk); // body
            foreach (float sx in new[] { -1f, 1f }) Box(b, "vehicle", new Vector3(sx * .24f, .36f * tall, .1f), new Vector3(.1f, .42f * tall, .14f), jk);
            Box(b, "vehicle", new Vector3(0, .84f * tall, 0), new Vector3(.2f, .24f, .22f), sk);   // head
            Box(b, "vehicle", new Vector3(0, .84f * tall + .13f, -.01f), new Vector3(.21f, .06f, .23f), hr);
        } else {
            foreach (float sx in new[] { -1f, 1f }) {
                Box(b, "vehicle", new Vector3(sx * .1f, .43f * tall, 0), new Vector3(.14f, .86f * tall, .16f), tr);
                Box(b, "vehicle", new Vector3(sx * .1f, .04f, .04f), new Vector3(.14f, .08f, .26f), shoe);
                Box(b, "vehicle", new Vector3(sx * .26f, 1.12f * tall, 0), new Vector3(.1f, .6f * tall, .12f), jk);
            }
            Box(b, "vehicle", new Vector3(0, 1.14f * tall, 0), new Vector3(.42f, .6f * tall, .24f), jk);
            Box(b, "vehicle", new Vector3(0, 1.58f * tall, 0), new Vector3(.2f, .24f, .22f), sk);
            Box(b, "vehicle", new Vector3(0, 1.58f * tall + .13f, -.01f), new Vector3(.21f, .06f, .23f), hr);
        }
    }

    /// Line number on a dark plate, readable from the outside of the face it sits on.
    static void Sign(MeshBuf b, Vector3 c, string line, bool backFace = false) {
        Box(b, "signstop", c, new Vector3(1.1f, .42f, .04f), Color.white);
        if (!string.IsNullOrEmpty(line)) TileBuilder.Text(b, c, backFace ? new Vector2(0, -1) : new Vector2(0, 1), line, .3f, new Color32(255, 196, 40, 255), false);
    }
}
