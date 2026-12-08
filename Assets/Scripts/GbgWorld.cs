using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

/// Entry point: lighting, the player, tile streaming around the player and a small HUD.
public class GbgWorld : MonoBehaviour {
    public Light sun; public Camera cam;
    public float loadRadius = 900, unloadRadius = 1300;

    public static GbgWorld I;
    Traffic traffic;
    public IEnumerable<TileBuilder.Lane> Lanes() { foreach (var r in loaded.Values) foreach (var l in r.lanes) yield return l; }
    public IEnumerable<TileBuilder.Door> Doors() { foreach (var r in loaded.Values) foreach (var d in r.doors) yield return d; }
    public IEnumerable<GbgTile.Stop> Stops() { foreach (var r in loaded.Values) foreach (var s in r.stops) yield return s; }
    public IEnumerable<(Vector2 p, string kind)> TrafficControls() { foreach (var r in loaded.Values) foreach (var c in r.controls) yield return c; }
    public IEnumerable<Vector3> Lamps() { foreach (var r in loaded.Values) foreach (var l in r.lamps) yield return l; }
    public bool IsLoaded(Vector3 p) => loaded.ContainsKey(TileAt(p));
    /// Whether the land at p is there to stand on: its tile is loaded, or there is no tile there at all.
    public bool LandReady(Vector3 p) { var k = TileAt(p); return loaded.ContainsKey(k) || !entries.ContainsKey(k); }
    /// Tiles something needs before the player gets near (the far end of a tunnel ahead, which sets its depth):
    /// loaded first, whatever their distance, and kept until let go.
    readonly HashSet<(int, int)> wanted = new();
    public void Want(Vector3 p, bool on = true) { if (on) wanted.Add(TileAt(p)); else wanted.Remove(TileAt(p)); }
    public Walker player;
    GbgIndex index; readonly Dictionary<(int, int), GbgIndex.Entry> entries = new();
    readonly Dictionary<(int, int), TileBuilder.Result> loaded = new();
    readonly HashSet<(int, int)> building = new();
    public bool Ready { get; private set; }
    public int Loaded => loaded.Count;
    public bool Busy => building.Count > 0;

    public static readonly (string name, double lat, double lon, float face)[] Places = {
        ("Brunnsparken", 57.70700, 11.96830, 160), ("Kungsportsplatsen", 57.70420, 11.96970, 200), ("Domkyrkan", 57.70395, 11.96230, 90),
        ("Järntorget", 57.69975, 11.95320, 250), ("Haga Nygata", 57.69845, 11.95790, 270), ("Lilla Bommen", 57.71120, 11.96590, 320),
        ("Lindholmspiren", 57.70590, 11.93820, 120), ("Götaplatsen", 57.69760, 11.97910, 340),
        ("Korsvägen", 57.69690, 11.98620, 120), ("Mölnlycke", 57.65890, 12.11650, 0),
        ("Göteborg C", 57.70905, 11.97330, 0), ("Stockholm C", 59.33010, 18.05740, 180), // on keys - and =, by the train
    };
    /// The key for place k: 1 to 9, 0, then - and =.
    public static Key PlaceKey(int k) => k < 9 ? (Key)((int)Key.Digit1 + k) : k == 9 ? Key.Digit0 : k == 10 ? Key.Minus : Key.Equals;
    public static string PlaceKeyName(int k) => k < 10 ? ((k + 1) % 10).ToString() : k == 10 ? "-" : "=";

    void Awake() { I = this; }

    IEnumerator Start() {
        Application.targetFrameRate = -1;
        if (System.Environment.CommandLine.Contains("-mute")) AudioListener.volume = 0; // test runs in the background
        Lighting();
        gameObject.AddComponent<Sky>().Init(sun); gameObject.AddComponent<Weather>().Init(); gameObject.AddComponent<Ambience>().Init();
        var path = Path.Combine(Application.streamingAssetsPath, "gbg", "index.json");
        index = JsonUtility.FromJson<GbgIndex>(File.ReadAllText(path));
        Geo.SetOrigin(index.origin_latlon[0], index.origin_latlon[1]);
        foreach (var e in index.tiles) entries[(e.i, e.j)] = e;

        var pg = new GameObject("Player"); var cc = pg.AddComponent<CharacterController>();
        cc.height = 1.75f; cc.radius = .3f; cc.center = new Vector3(0, .9f, 0); cc.stepOffset = .4f; cc.slopeLimit = 50;
        player = pg.AddComponent<Walker>(); player.cam = cam; player.frozen = true;
        cam.transform.SetParent(pg.transform, false); cam.transform.localPosition = new Vector3(0, 1.64f, 0); cam.transform.localRotation = Quaternion.identity;

        _ = TreeSet.Ready; CarModels.Preload(); _ = Mats.Font; // load the models, materials and sign font once, before the first tile (the font alone takes ~140 ms)
        gameObject.AddComponent<Transit>(); gameObject.AddComponent<Interiors>(); traffic = gameObject.AddComponent<Traffic>();
        bool title = !System.Environment.CommandLine.Contains("-notitle");
        if (title) gameObject.AddComponent<TitleScreen>();
        var spawn = Places[title ? 5 : 0]; var p = Geo.World(spawn.lat, spawn.lon);
        if (title) player.Teleport(new Vector3(p.x, Ground.Land(p.x, p.z) + 1, p.z), 0);
        yield return EnsureLoaded(p, 1);
        Ready = true;
        if (!title) { GoTo(0); player.frozen = false; }
        StartCoroutine(Stream());
    }

    void Lighting() {
        sun.transform.rotation = Quaternion.Euler(38, 40, 0); sun.intensity = 1.25f; sun.color = new Color(1, .96f, .9f); sun.shadows = LightShadows.Soft;
        Color top = new(.36f, .55f, .85f), hor = new(.74f, .82f, .9f), gnd = new(.34f, .33f, .31f);
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = top * .9f; RenderSettings.ambientEquatorColor = hor * .75f; RenderSettings.ambientGroundColor = gnd * .6f;
        RenderSettings.fog = true; RenderSettings.fogMode = FogMode.Linear; RenderSettings.fogStartDistance = 350; RenderSettings.fogEndDistance = 1500; RenderSettings.fogColor = hor;
        Shader.SetGlobalColor("_CitySkyTop", top); Shader.SetGlobalColor("_CitySkyHor", hor); Shader.SetGlobalColor("_CityGround", gnd);
        Shader.SetGlobalColor("_CityIndoorAmb", new Color(.5f, .48f, .45f)); Shader.SetGlobalFloat("_CityNight", 0); Shader.SetGlobalFloat("_CityHour", 15);
        Shader.SetGlobalVector("_CitySeason", new Vector4(0, 1, 0, 0)); Shader.SetGlobalFloat("_CityWet", 0); Shader.SetGlobalFloat("_CitySnow", 0); Shader.SetGlobalFloat("_CityRain", 0); Shader.SetGlobalFloat("_CityWind", 1);
        cam.farClipPlane = 2500; cam.nearClipPlane = .1f;
    }

    public void GoTo(int k) {
        var pl = Places[Mathf.Clamp(k, 0, Places.Length - 1)]; var p = Geo.World(pl.lat, pl.lon);
        StartCoroutine(GoToRoutine(p, pl.face));
    }
    bool teleporting;
    IEnumerator GoToRoutine(Vector3 p, float face) {
        player.frozen = true; teleporting = true;
        // far away (Stockholm): move the origin there first, so the tiles are built near it
        if (Mathf.Abs(p.x) > Origin.Far || Mathf.Abs(p.z) > Origin.Far) {
            while (building.Count > 0) yield return null;
            p -= MoveOrigin(Mathf.FloorToInt(p.x / TileBuilder.T), Mathf.FloorToInt(p.z / TileBuilder.T));
        }
        yield return EnsureLoaded(p, 1);
        // the terrain collider can take a frame or two to be ready after a tile is built
        for (int k = 0; k < 30 && !Physics.Raycast(p + Vector3.up * 400, Vector3.down, 800); k++) yield return null;
        player.Teleport(FindGround(p), face);
        player.frozen = false; teleporting = false;
    }

    /// Move the floating origin (Origin) to the player once they are Origin.Far from it: everything in Unity
    /// coordinates moves by whole tiles in this frame. Not while a tile is being built (it works in the old
    /// coordinates across frames), during a teleport, or indoors (the rooms are built away from the street).
    void Recentre() {
        if (!Ready || building.Count > 0 || teleporting || player == null || player.indoors) return;
        var pp = player.transform.position;
        if (Mathf.Abs(pp.x) < Origin.Far && Mathf.Abs(pp.z) < Origin.Far) return;
        MoveOrigin(Mathf.FloorToInt(pp.x / TileBuilder.T), Mathf.FloorToInt(pp.z / TileBuilder.T));
    }
    Vector3 MoveOrigin(int di, int dj) {
        var d = Origin.Move(di, dj);
        var moved = new List<KeyValuePair<(int, int), TileBuilder.Result>>(loaded); loaded.Clear();
        foreach (var kv in moved) { kv.Value.Shift(d); loaded[(kv.Key.Item1 - di, kv.Key.Item2 - dj)] = kv.Value; }
        entries.Clear(); foreach (var e in index.tiles) entries[(e.i - Origin.Ti, e.j - Origin.Tj)] = e;
        var want = new List<(int, int)>(wanted); wanted.Clear(); foreach (var (i, j) in want) wanted.Add((i - di, j - dj));
        Ground.Shift(di, dj);
        player.Shift(d);
        if (Transit.I != null) Transit.I.Shift(d);
        if (traffic) traffic.Shift();
        Physics.SyncTransforms();
        Debug.Log($"origin moved by {di},{dj} tiles to {Origin.Offset.x:0},{Origin.Offset.y:0}");
        return d;
    }

    /// Ground under p, nudged out of buildings so the walker never spawns inside one.
    public static Vector3 FindGround(Vector3 p) {
        for (int ring = 0; ring < 12; ring++)
            for (int k = 0; k < Mathf.Max(1, ring * 6); k++) {
                float a = k * Mathf.PI * 2 / Mathf.Max(1, ring * 6); var q = p + new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * ring * 3;
                if (Physics.Raycast(q + Vector3.up * 300, Vector3.down, out var hit, 600) && hit.collider.name is "terrain" or "bridges" && hit.point.y > Ground.Land(q.x, q.z) - 1.5f)
                    return hit.point + Vector3.up * .1f;
            }
        return new Vector3(p.x, Ground.Land(p.x, p.z) + 2, p.z);
    }

    static (int, int) TileAt(Vector3 p) => (Mathf.FloorToInt(p.x / TileBuilder.T), Mathf.FloorToInt(p.z / TileBuilder.T));

    IEnumerator EnsureLoaded(Vector3 p, int ring) {
        var (ci, cj) = TileAt(p);
        for (int dj = -ring; dj <= ring; dj++) for (int di = -ring; di <= ring; di++) yield return LoadTile((ci + di, cj + dj));
    }

    IEnumerator LoadTile((int, int) key) {
        if (loaded.ContainsKey(key) || !entries.TryGetValue(key, out var e)) yield break;
        while (building.Contains(key)) yield return null;
        if (loaded.ContainsKey(key)) yield break;
        building.Add(key);
        var bytes = File.ReadAllBytes(Path.Combine(Application.streamingAssetsPath, "gbg", e.file));
        var t = GbgTile.Read(bytes);
        var res = new TileBuilder.Result();
        yield return TileBuilder.Build(t, transform, res);
        loaded[key] = res; building.Remove(key);
        Neighbours(); if (traffic) traffic.MarkDirty();
    }

    /// Destroy a tile and the meshes and terrain data it made (a full Resources.UnloadUnusedAssets sweep stalls for a second).
    static void Free(GameObject go) {
        foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true)) if (mf.sharedMesh) Destroy(mf.sharedMesh);
        foreach (var mc in go.GetComponentsInChildren<MeshCollider>(true)) if (mc.sharedMesh) Destroy(mc.sharedMesh);
        foreach (var tr in go.GetComponentsInChildren<Terrain>(true)) if (tr.terrainData) Destroy(tr.terrainData);
        Destroy(go);
    }

    void Neighbours() {
        foreach (var kv in loaded) {
            var (i, j) = kv.Key; Terrain T(int a, int b) => loaded.TryGetValue((a, b), out var r) ? r.terrain : null;
            kv.Value.terrain.SetNeighbors(T(i - 1, j), T(i, j + 1), T(i + 1, j), T(i, j - 1));
        }
    }

    IEnumerator Stream() {
        var wait = new WaitForSeconds(.25f);
        while (true) {
            var pp = player.transform.position; var c = new Vector2(pp.x, pp.z);
            // nearest missing tile within the load radius
            (int, int)? best = null; float bd = float.MaxValue;
            foreach (var key in wanted) if (!loaded.ContainsKey(key) && entries.ContainsKey(key)) { float d = DistToTile(c, key); if (d < bd) { bd = d; best = key; } } // nearest first
            if (best.HasValue) { yield return LoadTile(best.Value); continue; }
            foreach (var key in entries.Keys) {
                if (loaded.ContainsKey(key)) continue;
                float d = DistToTile(c, key); if (d < loadRadius && d < bd) { bd = d; best = key; }
            }
            if (best.HasValue) { yield return LoadTile(best.Value); continue; }
            var drop = new List<(int, int)>();
            foreach (var kv in loaded) if (DistToTile(c, kv.Key) > unloadRadius && !wanted.Contains(kv.Key)) drop.Add(kv.Key);
            foreach (var key in drop) { Free(loaded[key].go); loaded.Remove(key); Ground.Remove(key.Item1, key.Item2); }
            if (drop.Count > 0) { Neighbours(); if (traffic) traffic.MarkDirty(); }
            yield return wait;
        }
    }
    static float DistToTile(Vector2 c, (int i, int j) k) {
        float x0 = k.i * TileBuilder.T, z0 = k.j * TileBuilder.T;
        float dx = Mathf.Max(0, Mathf.Max(x0 - c.x, c.x - (x0 + TileBuilder.T))), dz = Mathf.Max(0, Mathf.Max(z0 - c.y, c.y - (z0 + TileBuilder.T)));
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    // ---------------------------------------------------------------- HUD
    string street = ""; float streetAt; string boardStop; List<(string line, string to, string mode, int min, Vector2 at)> board; List<string> boardBay; float fps, fpsT; int frames;
    public string Street => street;
    void Update() {
        Recentre();
        frames++; fpsT += Time.unscaledDeltaTime; if (fpsT > .5f) { fps = frames / fpsT; frames = 0; fpsT = 0; }
        var kb = Keyboard.current;
        if (Ready && !TitleScreen.Open && Controls.Down(Act.SkipTime) && Transit.I != null && !Transit.I.IsRiding) Transit.I.clock += 3600;
        if (Ready && kb != null && !TitleScreen.Open) for (int k = 0; k < Places.Length && k < 12; k++) if (kb[PlaceKey(k)].wasPressedThisFrame) GoTo(k);
        if (Time.time > streetAt && player) {
            streetAt = Time.time + .3f; var pp = player.transform.position; var c = new Vector2(pp.x, pp.z); float best = 30; string s = "";
            foreach (var r in loaded.Values) foreach (var (a, b, n) in r.named) { float d = Geo.SegDist(c, a, b); if (d < best) { best = d; s = n; } }
            street = s;
            // departure board for the stop the player stands at
            board = null; boardStop = null;
            var tr = Transit.I; var inn = Interiors.I;
            if (tr != null && !tr.IsRiding && (inn == null || inn.Where == null)) {
                float sb = 30 * 30;
                foreach (var st in Stops()) { if (!tr.HasStop(st.name)) continue; float dd = (st.p - c).sqrMagnitude; if (dd < sb) { sb = dd; boardStop = st.name; } }
                if (boardStop != null) {
                    // a terminal lists more; each line's bay (Läge) is the letter of the stop point it pulls up at
                    var pts = new List<GbgTile.Stop>(); foreach (var st in Stops()) if (st.name == boardStop && !string.IsNullOrEmpty(st.@ref)) pts.Add(st);
                    board = tr.Departures(boardStop, pts.Count >= 3 ? 14 : 8); boardBay = new();
                    foreach (var b in board) {
                        string bay = null; float bd = 40 * 40;
                        foreach (var st in pts) { float dd = (st.p - b.at).sqrMagnitude; if (dd < bd) { bd = dd; bay = st.@ref; } }
                        boardBay.Add(bay);
                    }
                }
            }
        }
    }

    static string ClockText() { int t = Transit.I != null ? (int)(Transit.I.clock % 86400) : 0; return $"{t / 3600:00}:{t / 60 % 60:00}  {Weather.Name}"; }
    GUIStyle big, small;
    void OnGUI() {
        if (big == null) {
            big = new GUIStyle(GUI.skin.label) { fontSize = 26, fontStyle = FontStyle.Bold }; big.normal.textColor = Color.white;
            small = new GUIStyle(GUI.skin.label) { fontSize = 14 }; small.normal.textColor = new Color(1, 1, 1, .92f);
        }
        void Shadowed(Rect r, string s, GUIStyle st) { var c = st.normal.textColor; st.normal.textColor = new Color(0, 0, 0, .6f); GUI.Label(new Rect(r.x + 1.5f, r.y + 1.5f, r.width, r.height), s, st); st.normal.textColor = c; GUI.Label(r, s, st); }
        if (TitleScreen.Open) return;
        if (!Ready) { Shadowed(new Rect(30, 30, 900, 40), "Building Göteborg…", big); return; }
        var p = player.transform.position;
        var inside = Interiors.I != null ? Interiors.I.Where : null;
        Shadowed(new Rect(24, 18, 900, 40), inside ?? (string.IsNullOrEmpty(street) ? "Göteborg" : street), big);
        Shadowed(new Rect(26, 56, 900, 22), $"x {p.x + Origin.Offset.x:0} z {p.z + Origin.Offset.y:0}   tile {Mathf.FloorToInt(p.x / 512) + Origin.Ti},{Mathf.FloorToInt(p.z / 512) + Origin.Tj}   tiles {loaded.Count}{(Busy ? " (loading)" : "")}   {fps:0} fps{(player.Flying ? "   FLYING" : "")}   cars {(traffic ? traffic.Count : 0)}   {ClockText()}", small);
        var tr = Transit.I;
        if (tr != null && tr.RideInfo != "") Shadowed(new Rect(26, 84, 1200, 30), tr.RideInfo, small);
        var hint = Interiors.I != null && Interiors.I.Hint != "" ? Interiors.I.Hint : tr != null ? tr.Hint : "";
        if (hint != "") Shadowed(new Rect(Screen.width * .5f - 350, Screen.height * .62f, 700, 34), hint, big);
        if (board != null && board.Count > 0) {
            float bw = 430, bx = Screen.width - bw - 20, by = 20, lh = 24;
            GUI.color = new Color(.05f, .1f, .2f, .82f); GUI.DrawTexture(new Rect(bx, by, bw, 44 + board.Count * lh), Texture2D.whiteTexture); GUI.color = Color.white;
            Shadowed(new Rect(bx + 12, by + 6, bw - 20, 30), $"Avgångar · {boardStop}", small);
            for (int k = 0; k < board.Count; k++) {
                var (line, to, mode, min, _) = board[k]; float y = by + 34 + k * lh; string bay = boardBay != null && k < boardBay.Count ? boardBay[k] : null;
                float lw = Mathf.Max(40, small.CalcSize(new GUIContent(line)).x + 8); // long names (Lisebergslinjen) get a wider badge
                GUI.color = mode == "tram" ? new Color(.2f, .5f, .95f) : new Color(.15f, .65f, .35f); GUI.DrawTexture(new Rect(bx + 12, y + 2, lw, 19), Texture2D.whiteTexture); GUI.color = Color.white;
                GUI.Label(new Rect(bx + 15, y, lw, 22), line, small);
                GUI.Label(new Rect(bx + 22 + lw, y, bw - 150 - lw, 22), to, small);
                if (bay != null) GUI.Label(new Rect(bx + bw - 122, y, 50, 22), bay.Length <= 2 ? $"Läge {bay}" : bay, small);
                GUI.Label(new Rect(bx + bw - 72, y, 64, 22), min <= 0 ? "Nu" : $"{min} min", small);
            }
        }
        var help = "WASD move · Shift run · Space jump · V fly · E board/leave tram or bus, enter shops · click to look · T +1 hour · Y weather · Esc menu · ";
        for (int k = 0; k < Places.Length; k++) help += $"{PlaceKeyName(k)} {Places[k].name}  ";
        Shadowed(new Rect(26, Screen.height - 30, Screen.width - 420, 24), help, small);
        Shadowed(new Rect(Screen.width - 390, Screen.height - 30, 380, 24), "Kartdata © OpenStreetMap-bidragsgivare, ODbL", small);
    }
}
