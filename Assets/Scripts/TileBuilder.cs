using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// Builds one 512 m tile: terrain (with the water cut down into it), roads, rails, buildings, street signs and stops.
/// Heights come from the tile's elevation grid through Gy() (Gl() for dry ground: next to the sea it leaves out the water level); lines are cut into short pieces so they follow it.
public static partial class TileBuilder {
    public const float T = 512, WaterY = -.6f, BedY = -3f, TerrBase = -8f, TerrSpan = 240f;
    public const int GroundLayer = 8; // terrain and bridge decks, for vehicles that sit on the surface
    static GbgTile home; // the tile being built; ground lookups outside loaded tiles clamp to it
    static float Gy(float x, float z) => Ground.At(x, z, home);
    static float Gy(Vector2 p) => Ground.At(p.x, p.y, home);
    static float Gl(float x, float z) => Ground.Land(x, z, home);
    static float Gl(Vector2 p) => Ground.Land(p.x, p.y, home);

    // terrain layers in Resources/TerrainLayers, in this order
    public static readonly string[] Layers = { "pave", "grass", "cobble", "gravel", "sand", "rock", "moss" };
    const byte LPave = 0, LGrass = 1, LCobble = 2, LGravel = 3, LSand = 4, LRock = 5, LMoss = 6;

    public class Lane { public Vector3[] pts; public string kind; public float width; public bool oneway, ring; }
    public class Result {
        public GameObject go; public Terrain terrain; public readonly List<(Vector2 a, Vector2 b, string name)> named = new();
        public readonly List<Lane> lanes = new(); // drivable road centre lines with their surface heights, for traffic
        public readonly List<Door> doors = new(); // businesses you can go into
        public readonly List<GbgTile.Stop> stops = new();
        public readonly List<Vector3> lamps = new(); // street lamp heads, for the lights that come on at night
        /// OSM traffic lights and crossings in the tile: "highway=traffic_signals", "crossing=traffic_signals", "crossing=zebra"
        public readonly List<(Vector2 p, string kind)> controls = new();
        /// The origin moved (Origin.Move). The stops are the tile's own and move with it in Ground.Shift.
        public void Shift(Vector3 d) {
            var d2 = new Vector2(d.x, d.z);
            go.transform.position -= d;
            for (int k = 0; k < named.Count; k++) named[k] = (named[k].a - d2, named[k].b - d2, named[k].name);
            foreach (var l in lanes) for (int k = 0; k < l.pts.Length; k++) l.pts[k] -= d;
            foreach (var x in doors) x.pos -= d;
            for (int k = 0; k < lamps.Count; k++) lamps[k] -= d;
            for (int k = 0; k < controls.Count; k++) controls[k] = (controls[k].p - d2, controls[k].kind);
            foreach (var ts in go.GetComponentsInChildren<TreeSet>(true)) ts.Shift(d);
        }
    }

    public static IEnumerator Build(GbgTile t, Transform root, Result res) {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var go = new GameObject($"tile {t.i},{t.j}"); go.transform.SetParent(root, false); res.go = go;
        var org = new Vector2(t.i * T, t.j * T);
        Ground.Add(t); home = t;

        // ---------------------------------------------------------------- ground: terrain with water dug in
        var water = new byte[512 * 512]; var paint = new byte[512 * 512]; var lakes = new List<(List<Vector2[]> rings, float level)>();
        System.Array.Fill(paint, LGrass); // land with no mapped use is green, not paving: most of it is gardens, verges and wild ground
        bool anyWater = false, seaWater = false;
        var order = new[] { "residential", "commercial", "industrial", "railway", "parking", "cemetery", "wood", "grass", "park", "sports", "beach", "rock", "plaza" };
        foreach (var kind in order)
            foreach (var a in t.areas) if (a.Kind == kind) {
                byte l = kind switch { "railway" => LGravel, "residential" or "cemetery" or "grass" or "park" or "sports" => LGrass, "wood" => LMoss, "beach" => LSand, "rock" => LRock, "plaza" => LCobble, _ => LPave };
                Geo.Fill(paint, 512, 1, org, a.rings, l);
            }
        // each water area gets a level: the sea and the river sit at 0, lakes at the height of their shore
        var levels = new List<float> { 0, 0 }; // index 0 = dry land, 1 = sea level, 2+ = lakes
        foreach (var a in t.areas) if (a.Kind == "water") {
            float lv = float.MaxValue; foreach (var p in a.rings[0]) lv = Mathf.Min(lv, Gy(p));
            int id = 1;
            if (lv >= 2 && levels.Count < 255) { id = levels.Count; levels.Add(lv); lakes.Add((a.rings, lv)); }
            else seaWater = true;
            Geo.Fill(water, 512, 1, org, a.rings, (byte)id); anyWater = true;
        }
        // open sea is not mapped as areas (only the coastline is): ground the pipeline left at sea level is sea
        bool lowAny = false; foreach (float hv in t.heights) if (hv < .2f) { lowAny = true; break; }
        if (lowAny)
            for (int z = 0; z < 512; z++) for (int x = 0; x < 512; x++) {
                int k = z * 512 + x; if (water[k] != 0) continue;
                if (t.LandHeight(org.x + x + .5f, org.y + z + .5f) < .2f) { water[k] = 1; seaWater = true; anyWater = true; }
            }
        // quay edges: stone on both sides of the shoreline
        for (int z = 0; z < 512; z++) for (int x = 0; x < 512; x++) {
            int k = z * 512 + x; byte w = water[k];
            if ((x > 0 && water[k - 1] != w) || (x < 511 && water[k + 1] != w) || (z > 0 && water[k - 512] != w) || (z < 511 && water[k + 512] != w)) paint[k] = LRock;
        }
        var ground = new MeshBuf();
        if (anyWater) {
            float y = WaterY;
            if (seaWater) ground.Quad("water", new(org.x, y, org.y), new(org.x, y, org.y + T), new(org.x + T, y, org.y + T), new(org.x + T, y, org.y), new(org.x, org.y), new(org.x, org.y + T), new(org.x + T, org.y + T), new(org.x + T, org.y), Color.white);
            foreach (var (rings, lv) in lakes) ground.Flat("water", rings, lv + WaterY, Color.white);
        }

        // ---------------------------------------------------------------- roads and rails
        var roads = new MeshBuf(); var bridges = new MeshBuf();
        var bridgeLines = new List<(Vector2[] pts, float w)>();
        var decks = new List<(Vector2[] pts, float[] hs, float w, bool sides, bool sea)>(); // every deck, so parapets stop where decks meet
        var joins = new List<System.Func<Vector2, float, bool>>(); // per road deck: where another road joins it
        var stamps = new List<(Vector2[] pts, float[] hs, float half)>(); // ground pressed flat under roads and tracks
        bool OverSea(Vector2[] ps) { // any point of the line over sea-level water (canals, river, harbour)
            foreach (var p in ps) { int x = (int)(p.x - org.x), z = (int)(p.y - org.y); if (x >= 0 && z >= 0 && x < 512 && z < 512 && water[z * 512 + x] == 1) return true; }
            return false;
        }
        var portals = new HashSet<(int, int)>(); // ends of tunnels: the lines that meet them run down into a cutting
        static (int, int) Key(Vector2 p) => (Mathf.RoundToInt(p.x * 2), Mathf.RoundToInt(p.y * 2));
        foreach (var r in t.roads) if ((r.flags & GbgTile.FTunnel) != 0 && r.pts.Length > 1) { portals.Add(Key(r.pts[0])); portals.Add(Key(r.pts[^1])); }
        foreach (var r in t.rails) if ((r.flags & GbgTile.FTunnel) != 0 && r.pts.Length > 1) { portals.Add(Key(r.pts[0])); portals.Add(Key(r.pts[^1])); }
        var lampLines = new List<(Vector2[] pts, float[] hs, float w, string kind, bool oneway)>();
        var xings = new List<Vector2>(); // crossings painted on the road
        foreach (var q in t.pois) {
            if (!(q.kind.StartsWith("highway=") || q.kind.StartsWith("crossing="))) continue;
            res.controls.Add((q.p, q.kind));
            if (q.kind is "crossing=zebra" or "crossing=traffic_signals") xings.Add(q.p);
        }
        RoadGrid allRoads = null;
        foreach (var r in t.roads) {
            if ((r.flags & GbgTile.FTunnel) != 0 || r.pts.Length < 2) continue;
            string k = r.Kind; string mat; float y; Color32 col = Color.white;
            switch (k) {
                case "pedestrian": mat = (r.flags & GbgTile.FIndoor) != 0 ? "floortile" : "cobble"; y = .055f; break;
                case "footway": case "path": case "steps": case "track": mat = "sidewalk"; y = .06f; break;
                case "cycleway": mat = "asphalt"; y = .058f; col = new Color32(196, 150, 140, 255); break;
                case "service": mat = "asphaltold"; y = .045f; break;
                default: mat = "asphalt"; y = .05f + (k is "motorway" or "trunk" or "primary" ? .004f : 0); break;
            }
            bool bridge = (r.flags & GbgTile.FBridge) != 0;
            var buf = bridge ? bridges : roads;
            var pts = Densify(r.pts, 5); var hs = LineHeights(pts, bridge, y + .04f, RoadCap(k), portals.Contains(Key(r.pts[0])), portals.Contains(Key(r.pts[^1])), r.h0, r.h1);
            Ribbon(buf, mat, pts, r.width, hs, col, true);
            if (!bridge) stamps.Add((pts, Add(hs, -y - .07f), r.width * .5f));
            if (!bridge && k is "motorway" or "trunk" or "primary" or "secondary" or "tertiary" or "unclassified" or "residential" or "living_street" or "pedestrian")
                lampLines.Add((pts, hs, r.width, k, (r.flags & GbgTile.FOneway) != 0));
            if (portals.Contains(Key(r.pts[0]))) Portal(roads, pts[0], pts[0] - pts[1], hs[0] - y, r.width + .6f);
            if (portals.Contains(Key(r.pts[^1]))) Portal(roads, pts[^1], pts[^1] - pts[^2], hs[^1] - y, r.width + .6f);
            if (k is not ("footway" or "path" or "steps" or "cycleway" or "track" or "pedestrian")) {
                foreach (var x in xings) if (LineDist(r.pts, x) < r.width * .5f + .5f) Zebra(buf, pts, hs, x, r.width);
                var p3 = new Vector3[pts.Length]; for (int q = 0; q < pts.Length; q++) p3[q] = new(pts[q].x, hs[q], pts[q].y);
                res.lanes.Add(new Lane { pts = p3, kind = k, width = r.width, oneway = (r.flags & GbgTile.FOneway) != 0, ring = (r.flags & GbgTile.FRoundabout) != 0 });
            }
            if (bridge) {
                bridgeLines.Add((r.pts, r.width)); decks.Add((pts, hs, r.width, true, OverSea(pts)));
                // no parapet where another road joins the deck at about its height (ramps, merging carriageways)
                var me = r; allRoads ??= new RoadGrid(t, true);
                while (joins.Count < decks.Count - 1) joins.Add(null);
                joins.Add((q, y) => { var o = allRoads.Under(q, me); return o != null && ((o.flags & GbgTile.FBridge) != 0 || y - Gl(q) < 3.5f); });
            }
            if (r.name != null && k is not ("footway" or "path" or "steps" or "cycleway" or "service" or "track")) for (int q = 0; q + 1 < r.pts.Length; q++) res.named.Add((r.pts[q], r.pts[q + 1], r.name));
            if (k is "primary" or "secondary" or "tertiary" or "unclassified" or "residential" && r.width >= 5.5f && (r.flags & GbgTile.FOneway) == 0) Dashes(buf, pts, hs, .006f);
            // edge lines on the main roads, and lane lines between the lanes of one-way roads with more than one
            if (k is "motorway" or "trunk" or "primary" or "secondary" or "tertiary" && r.width >= 6) {
                foreach (float sd in new[] { -1f, 1f }) EdgeLine(buf, Offset(pts, sd * (r.width * .5f - .35f)), hs);
                int lanes = r.lanes > 0 ? r.lanes : Mathf.RoundToInt(r.width / 3.5f);
                if ((r.flags & GbgTile.FOneway) != 0 && lanes >= 2) for (int q = 1; q < lanes; q++) Dashes(buf, Offset(pts, -r.width * .5f + r.width * q / lanes), hs, .006f);
            }
        }
        foreach (var r in t.rails) {
            if ((r.flags & GbgTile.FTunnel) != 0 || r.pts.Length < 2) continue;
            bool pa = portals.Contains(Key(r.pts[0])), pb = portals.Contains(Key(r.pts[^1]));
            bool tram = r.Kind == "tram", bridge = (r.flags & GbgTile.FBridge) != 0;
            var buf = bridge ? bridges : roads;
            var pts = Densify(r.pts, 5); var hs = LineHeights(pts, bridge, .075f, tram ? .07f : .04f, pa, pb, r.h0, r.h1);
            Ribbon(buf, "ballast", pts, tram ? 2.6f : 3.4f, Add(hs, -.04f), Color.white, true);
            if (!bridge) stamps.Add((pts, Add(hs, -.1f), tram ? 1.6f : 2.0f));
            else decks.Add((pts, hs, tram ? 3.0f : 3.8f, false, false));
            if (pa) Portal(roads, pts[0], pts[0] - pts[1], hs[0], tram ? 3.4f : 4.4f);
            if (pb) Portal(roads, pts[^1], pts[^1] - pts[^2], hs[^1], tram ? 3.4f : 4.4f);
            foreach (float off in new[] { -.7175f, .7175f }) Ribbon(buf, "rail", Offset(pts, off), .075f, Add(hs, .04f), Color.white, false);
        }
        for (int q = 0; q < decks.Count; q++) if (decks[q].sides) BridgeSides(bridges, decks[q].pts, decks[q].w, decks[q].hs, decks[q].sea, joins[q], decks, q);
        // bus bays: a paved strip widening out from the right edge of the road at stops outside the inner city
        foreach (var bay in Transit.Bays) {
            var lp = bay.p - org; if (lp.x < 0 || lp.y < 0 || lp.x >= T || lp.y >= T) continue;
            int nb = bay.road.Length; var hs = new float[nb]; var mid = new Vector2[nb];
            for (int q = 0; q < nb; q++) { hs[q] = Gl(bay.road[q]) + .048f; mid[q] = (bay.inner[q] + bay.outer[q]) * .5f; }
            for (int q = 0; q + 1 < nb; q++) {
                Vector3 a = new(bay.inner[q].x, hs[q], bay.inner[q].y), b = new(bay.inner[q + 1].x, hs[q + 1], bay.inner[q + 1].y);
                Vector3 c = new(bay.outer[q + 1].x, hs[q + 1], bay.outer[q + 1].y), d = new(bay.outer[q].x, hs[q], bay.outer[q].y);
                roads.Quad("asphalt", a, b, c, d, bay.inner[q], bay.inner[q + 1], bay.outer[q + 1], bay.outer[q], Color.white);
                // a kerb along the outer edge where the bay is open
                if ((bay.outer[q] - bay.inner[q]).sqrMagnitude > .5f && (bay.outer[q + 1] - bay.inner[q + 1]).sqrMagnitude > .5f) {
                    var nrm = (bay.outer[q] - bay.inner[q]).normalized * .2f;
                    Vector3 e = new(bay.outer[q].x + nrm.x, hs[q] + .12f, bay.outer[q].y + nrm.y), f = new(bay.outer[q + 1].x + nrm.x, hs[q + 1] + .12f, bay.outer[q + 1].y + nrm.y);
                    roads.Quad("sidewalk", d + Vector3.up * .12f, c + Vector3.up * .12f, f, e, Vector2.zero, Vector2.right, Vector2.one, Vector2.up, Color.white);
                    roads.Quad("sidewalk", d, c, c + Vector3.up * .12f, d + Vector3.up * .12f, Vector2.zero, Vector2.right, Vector2.one, Vector2.up, Color.white);
                }
            }
            stamps.Add((mid, Add(hs, -.1f), 2.0f));
        }
        Clock(sw, "s1"); yield return null; sw.Restart(); home = t;
        // the heights and paint are worked out on a worker thread while the buildings are made here
        float[,] hgrid = null; float[,,] alpha = null;
        var job = System.Threading.Tasks.Task.Run(() => TerrainArrays(t, org, water, paint, levels, stamps, out hgrid, out alpha));
        var trees = TreeSet.Ready ? System.Threading.Tasks.Task.Run(() => TreeSpots(t, org, water)) : null;
        var lampJob = System.Threading.Tasks.Task.Run(() => LampSpots(t, org, lampLines));

        // ---------------------------------------------------------------- buildings
        var bld = new MeshBuf(); var win = new MeshBuf();
        var parts = new List<Vector2>(); foreach (var b in t.buildings) if (b.type == "part") parts.Add(Geo.Centroid(b.rings[0]));
        var shops = new MeshBuf(); var placed = new HashSet<GbgTile.Poi>();
        // shopping centres first: the buildings and parts inside one go into its blocks
        var inMall = new HashSet<GbgTile.Building>();
        foreach (var m in t.buildings) {
            if (m.type != "mall" || m.rings.Count == 0 || m.rings[0].Length < 3) continue;
            var inner = new List<GbgTile.Building>();
            foreach (var b in t.buildings) if (b != m && b.rings.Count > 0 && b.rings[0].Length >= 3 && Geo.Inside(m.rings[0], Geo.Centroid(b.rings[0]))) inner.Add(b);
            if (Mall(go.transform, bld, win, shops, t, m, inner, res, placed)) { inMall.Add(m); foreach (var b in inner) inMall.Add(b); }
            Clock(sw, "s3"); yield return null; sw.Restart(); home = t;
        }
        // landmarks: the parts of a named building take its name; statues mark the square a landmark faces
        var partOf = new Dictionary<GbgTile.Building, string>(); var focus = new List<Vector2>();
        foreach (var q in t.pois) if (q.kind.StartsWith("artwork=")) focus.Add(q.p);
        foreach (var nb in t.buildings) {
            if (nb.name == null || nb.type == "part" || Landmark(nb.name) == null || nb.rings.Count == 0) continue;
            foreach (var pb in t.buildings) if (pb.type == "part" && pb.rings.Count > 0 && pb.rings[0].Length >= 3 && Geo.Inside(nb.rings[0], Geo.Centroid(pb.rings[0]))) partOf[pb] = nb.name;
        }
        int n = 0;
        foreach (var b in t.buildings) {
            if (inMall.Contains(b)) continue;
            if (b.type != "part" && parts.Count > 0) { bool hasPart = false; foreach (var p in parts) if (Geo.Inside(b.rings[0], p)) { hasPart = true; break; } if (hasPart) continue; }
            float gy = float.MaxValue; foreach (var p in b.rings[0]) gy = Mathf.Min(gy, Gl(p));
            bld.yOff = win.yOff = gy;
            if (b.type == "shelter") Shelter(bld, win, b, t);
            else if (b.type == "fountain") Fountain(bld, b);
            else Building(bld, win, b, b.name ?? (partOf.TryGetValue(b, out var pn) ? pn : null), focus);
            if (sw.ElapsedMilliseconds > 6) { Clock(sw, "s4"); yield return null; sw.Restart(); home = t; }
        }
        foreach (var b in DefaultShelters(t)) {
            float gy = float.MaxValue; foreach (var p in b.rings[0]) gy = Mathf.Min(gy, Gl(p));
            bld.yOff = win.yOff = gy; Shelter(bld, win, b, t);
        }
        Clock(sw, "s5"); yield return null; sw.Restart();
        while (!job.IsCompleted) yield return null;
        if (job.Exception != null) throw job.Exception;
        sw.Restart(); home = t;
        var td = new TerrainData { heightmapResolution = 513, alphamapResolution = 512, baseMapResolution = 256 };
        td.size = new Vector3(T, TerrSpan, T);
        td.SetHeightsDelayLOD(0, 0, hgrid);
        Clock(sw, "s2 heights"); yield return null; sw.Restart(); home = t;
        var layers = new TerrainLayer[Layers.Length];
        for (int k = 0; k < Layers.Length; k++) layers[k] = Resources.Load<TerrainLayer>("TerrainLayers/" + Layers[k]);
        td.terrainLayers = layers;
        td.SetAlphamaps(0, 0, alpha);
        Clock(sw, "s2 paint"); yield return null; sw.Restart(); home = t;
        td.SyncHeightmap();
        res.terrain = MakeTerrain(go.transform, org, td);
        Clock(sw, "s2 terrain"); yield return null; sw.Restart(); home = t;


        // ---------------------------------------------------------------- signs and stops
        bld.yOff = win.yOff = 0; home = t;
        var signs = new MeshBuf();
        StreetSigns(signs, t);
        foreach (var s in t.stops) StopPole(signs, s, t);
        foreach (var q in t.pois) if (q.kind.StartsWith("artwork=")) Statue(signs, q, t);
        Clock(sw, "e statues"); yield return null; sw.Restart(); home = t;
        while (!lampJob.IsCompleted) yield return null;
        sw.Restart(); home = t; signs.yOff = 0;
        if (lampJob.Exception != null) Debug.LogException(lampJob.Exception); else foreach (var l in lampJob.Result) res.lamps.Add(StreetLamp(signs, l.foot, l.toRoad, l.height));
        Clock(sw, "e lamps"); yield return null; sw.Restart(); home = t;
        if (trees != null) {
            while (!trees.IsCompleted) yield return null;
            if (trees.Exception != null) Debug.LogException(trees.Exception);
            else { var set = go.AddComponent<TreeSet>(); foreach (var (m, p, sc, yaw) in trees.Result) set.Add(m, p, sc, yaw); set.Cards(); }
            sw.Restart(); home = t;
        }
        res.stops.AddRange(t.stops);
        Clock(sw, "e signs"); yield return null; sw.Restart(); home = t;
        Businesses(shops, t, res, placed);
        Clock(sw, "e shops"); yield return null; sw.Restart(); home = t;
        shops.Build(go.transform, "shops", false);
        ground.Build(go.transform, "water", false);
        roads.Build(go.transform, "roads", false);
        Clock(sw, "e roads"); yield return null; sw.Restart(); home = t;
        var bgo = bridges.Build(go.transform, "bridges", true, true); if (bgo) bgo.layer = GroundLayer;
        Clock(sw, "e bridges"); yield return null; sw.Restart(); home = t;
        bld.Build(go.transform, "buildings", true, true);
        Clock(sw, "e buildings"); yield return null; sw.Restart(); home = t;
        win.Build(go.transform, "windows", false, false, false); // City/Window has no normal map
        signs.Build(go.transform, "signs", true);
        Clock(sw, "e windows"); yield return null; sw.Restart(); home = t;
        if (anyWater) WaterBarrier(go.transform, t, org, bridgeLines);
        if (seaWater) { var q = new MeshBuf(); Quays(q, t, org, lakes, bridgeLines); q.Build(go.transform, "quays", true); }
        { var pl = new MeshBuf(); Platforms(pl, t); pl.Build(go.transform, "platforms", true, true); } // walkable, not on the ground layer: trains keep to the rails
        Clock(sw, "end");
    }

    /// Longest stretch of tile building without a yield, by stage (milliseconds): for finding frame hitches.
    public static readonly Dictionary<string, float> Slowest = new();
    public static void Note(string stage, System.Diagnostics.Stopwatch sw) => Clock(sw, stage);
    static void Clock(System.Diagnostics.Stopwatch sw, string stage) {
        float ms = (float)sw.Elapsed.TotalMilliseconds; if (!Slowest.TryGetValue(stage, out var m) || ms > m) Slowest[stage] = ms; sw.Restart();
    }

    // ================================================================ terrain
    /// Heights and paint for a tile's terrain. Runs on a worker thread: no Unity objects, ground from Ground (locked).
    static void TerrainArrays(GbgTile t, Vector2 org, byte[] water, byte[] paint, List<float> levels, List<(Vector2[] pts, float[] hs, float half)> stamps, out float[,] h, out float[,,] am) {
        // under roads and tracks the ground takes the road's own (smoothed) height, fading out 3 m past the edge
        const int N = 513; var tgt = new float[N * N]; var wt = new float[N * N];
        foreach (var (pts, hs, half) in stamps)
            for (int k = 0; k + 1 < pts.Length; k++) {
                Vector2 a = pts[k] - org, b = pts[k + 1] - org; float reach = half + 3.5f;
                int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, b.x) - reach)), x1 = Mathf.Min(N - 1, Mathf.CeilToInt(Mathf.Max(a.x, b.x) + reach));
                int z0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, b.y) - reach)), z1 = Mathf.Min(N - 1, Mathf.CeilToInt(Mathf.Max(a.y, b.y) + reach));
                var ab = b - a; float l2 = Mathf.Max(ab.sqrMagnitude, 1e-6f);
                for (int z = z0; z <= z1; z++) for (int x = x0; x <= x1; x++) {
                    var p = new Vector2(x, z); float tt = Mathf.Clamp01(Vector2.Dot(p - a, ab) / l2); float d = Vector2.Distance(p, a + ab * tt);
                    if (d > reach) continue;
                    float w = d <= half + .5f ? 1 : 1 - (d - half - .5f) / 3f; int i = z * N + x;
                    float hv = Mathf.Lerp(hs[k], hs[k + 1], tt);
                    if (w > wt[i] + .001f) { wt[i] = w; tgt[i] = hv; }
                    else if (w > .99f && wt[i] > .99f && hv < tgt[i]) tgt[i] = hv; // two roads overlap (twin carriageways): the ground goes under the lower one
                }
            }
        h = new float[513, 513];
        for (int z = 0; z < 513; z++) for (int x = 0; x < 513; x++) {
            // a height point is water when at least two of the four 1 m cells around it are, so the shore runs within
            // half a metre of the mapped line on both sides instead of leaving holes on the land side of the quay
            int cz = Mathf.Min(z, 511), cx = Mathf.Min(x, 511), pz = Mathf.Max(z - 1, 0), px = Mathf.Max(x - 1, 0);
            byte w = water[cz * 512 + cx];
            int wn = (water[cz * 512 + cx] != 0 ? 1 : 0) + (water[cz * 512 + px] != 0 ? 1 : 0) + (water[pz * 512 + cx] != 0 ? 1 : 0) + (water[pz * 512 + px] != 0 ? 1 : 0);
            if (wn < 2) w = 0;
            else if (w == 0) w = water[cz * 512 + px] != 0 ? water[cz * 512 + px] : water[pz * 512 + cx] != 0 ? water[pz * 512 + cx] : water[pz * 512 + px];
            float y = w != 0 ? levels[w] + BedY : Ground.Land(org.x + x, org.y + z, t);
            float sw = wt[z * N + x]; if (w == 0 && sw > 0) y = Mathf.Lerp(y, tgt[z * N + x], sw);
            h[z, x] = Mathf.Clamp01((y - TerrBase) / TerrSpan);
        }
        am = new float[512, 512, Layers.Length];
        for (int z = 0; z < 512; z++) for (int x = 0; x < 512; x++) {
            int k = z * 512 + x; byte l = paint[k];
            // slopes: a cliff is rock, a steep bank is grass, unless a road or track was laid there
            if (water[k] == 0 && wt[z * N + x] < .01f) {
                float gx = (h[z, Mathf.Min(x + 1, 512)] - h[z, Mathf.Max(x - 1, 0)]) * .5f * TerrSpan;
                float gz = (h[Mathf.Min(z + 1, 512), x] - h[Mathf.Max(z - 1, 0), x]) * .5f * TerrSpan;
                float slope = Mathf.Sqrt(gx * gx + gz * gz);
                if (slope > .9f) l = LRock;
                else if (slope > .4f && l is LPave or LCobble or LGravel) l = LGrass;
            }
            am[z, x, l] = 1;
        }
    }

    static Terrain MakeTerrain(Transform parent, Vector2 org, TerrainData td) {
        var go = Terrain.CreateTerrainGameObject(td); go.name = "terrain"; go.transform.SetParent(parent, false); go.layer = GroundLayer;
        go.transform.position = new Vector3(org.x, TerrBase, org.y);
        var ter = go.GetComponent<Terrain>(); ter.materialTemplate = Mats.Get("terrain"); ter.drawInstanced = true; ter.heightmapPixelError = 2; ter.basemapDistance = 250;
        ter.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; ter.treeDistance = 0; ter.detailObjectDistance = 0;
        return ter;
    }

    // ================================================================ lines
    /// Ribbon along a polyline, planar UVs (world metres) so overlapping pieces of the same material line up seamlessly.
    static void Ribbon(MeshBuf b, string mat, Vector2[] pts, float w, float[] ys, Color32 col, bool worldUv) {
        int n = pts.Length; var L = new Vector2[n]; var R = new Vector2[n]; float hw = w * .5f;
        for (int k = 0; k < n; k++) {
            Vector2 d0 = k > 0 ? (pts[k] - pts[k - 1]).normalized : (pts[1] - pts[0]).normalized;
            Vector2 d1 = k < n - 1 ? (pts[k + 1] - pts[k]).normalized : d0;
            var d = (d0 + d1); if (d.sqrMagnitude < 1e-6f) d = d1; d.Normalize();
            var nn = new Vector2(-d.y, d.x); float m = Mathf.Min(2.5f, 1f / Mathf.Max(.4f, Vector2.Dot(nn, new Vector2(-d1.y, d1.x))));
            L[k] = pts[k] + nn * hw * m; R[k] = pts[k] - nn * hw * m;
        }
        float u = 0;
        for (int k = 0; k + 1 < n; k++) {
            float l = Vector2.Distance(pts[k], pts[k + 1]);
            float y0 = ys[k], y1 = ys[k + 1];
            Vector3 a = new(L[k].x, y0, L[k].y), bb = new(L[k + 1].x, y1, L[k + 1].y), c = new(R[k + 1].x, y1, R[k + 1].y), d = new(R[k].x, y0, R[k].y);
            if (worldUv) b.Quad(mat, a, bb, c, d, L[k], L[k + 1], R[k + 1], R[k], col);
            else b.Quad(mat, a, bb, c, d, new(0, u), new(0, u + l), new(1, u + l), new(1, u), col);
            u += l;
        }
    }
    /// Extra points so no piece is longer than 'step' metres (lines then follow the ground).
    static Vector2[] Densify(Vector2[] pts, float step) {
        var o = new List<Vector2> { pts[0] };
        for (int k = 0; k + 1 < pts.Length; k++) {
            float l = Vector2.Distance(pts[k], pts[k + 1]); int n = Mathf.Max(1, Mathf.CeilToInt(l / step));
            for (int s = 1; s <= n; s++) o.Add(Vector2.Lerp(pts[k], pts[k + 1], s / (float)n));
        }
        return o.ToArray();
    }
    /// Height of each point: ground plus 'lift'. A bridge runs straight between its two ends instead
    /// (an end that sits over water, where the way was cut at a tile edge, takes the other end's height).
    /// Grade limit the main roads are held to along each piece (the coarse height grid can put a 9 % kink in a 5 %
    /// motorway); minor streets follow the ground. tools/gbg-pipeline/audit.py mirrors this.
    static float RoadCap(string kind) => kind switch { "motorway" => .055f, "trunk" => .065f, "primary" => .09f, _ => 0 };
    static float[] LineHeights(Vector2[] pts, bool bridge, float lift, float maxGrade = 0, bool portalA = false, bool portalB = false, float deckA = float.NaN, float deckB = float.NaN) {
        var h = new float[pts.Length];
        if (!bridge) {
            // ground profile smoothed along the line (about 30 m window), pinned to the true ground at the ends
            int n = pts.Length; var raw = new float[n]; var arc = new float[n];
            for (int k = 0; k < n; k++) { raw[k] = Gl(pts[k]); if (k > 0) arc[k] = arc[k - 1] + Vector2.Distance(pts[k - 1], pts[k]); }
            // an end at a tunnel portal is below whatever the tunnel passes under: hold the last 25 m at the height
            // the line had before it, so it runs into a cutting instead of climbing onto the road above
            if (portalA) { int q = 0; while (q < n - 1 && arc[q] < 25) q++; for (int k = 0; k < q; k++) raw[k] = raw[q]; }
            if (portalB) { int q = n - 1; while (q > 0 && arc[n - 1] - arc[q] < 25) q--; for (int k = q + 1; k < n; k++) raw[k] = raw[q]; }
            for (int k = 0; k < n; k++) {
                float sum = 0, ws = 0;
                for (int q = k; q >= 0 && arc[k] - arc[q] <= 15; q--) { float ww = 1 - (arc[k] - arc[q]) / 16; sum += raw[q] * ww; ws += ww; }
                for (int q = k + 1; q < n && arc[q] - arc[k] <= 15; q++) { float ww = 1 - (arc[q] - arc[k]) / 16; sum += raw[q] * ww; ws += ww; }
                float pin = Mathf.Clamp01(Mathf.Min(arc[k], arc[n - 1] - arc[k]) / 15);
                h[k] = Mathf.Lerp(raw[k], sum / ws, pin) + lift;
            }
            // trams can't climb what a street can: hold the grade down, keeping the ends where they meet the next piece
            if (maxGrade > 0 && n > 2)
                for (int it = 0; it < 4; it++) {
                    for (int k = 1; k < (portalB ? n : n - 1); k++) { float g = maxGrade * (arc[k] - arc[k - 1]); h[k] = Mathf.Clamp(h[k], h[k - 1] - g, h[k - 1] + g); }
                    for (int k = n - 2; k > (portalA ? -1 : 0); k--) { float g = maxGrade * (arc[k + 1] - arc[k]); h[k] = Mathf.Clamp(h[k], h[k + 1] - g, h[k + 1] + g); }
                }
            return h;
        }
        // deck heights at the ends come from the pipeline, worked out over the whole bridge (tile format v4)
        float a = float.IsNaN(deckA) ? Gl(pts[0]) : deckA, b = float.IsNaN(deckB) ? Gl(pts[^1]) : deckB;
        if (a < 1) a = Mathf.Max(a, b); if (b < 1) b = Mathf.Max(a, b);
        float total = 0; for (int k = 0; k + 1 < pts.Length; k++) total += Vector2.Distance(pts[k], pts[k + 1]);
        float s = 0;
        for (int k = 0; k < pts.Length; k++) {
            if (k > 0) s += Vector2.Distance(pts[k - 1], pts[k]);
            float line = Mathf.Lerp(a, b, total > 0 ? s / total : 0);
            // ends sampled next to a quay pick up some of the water level; keep the deck at least 1.8 m above the
            // water away from the ends, rising to it at no more than 8 % so the ends still meet the street
            float clear = Mathf.Min(WaterY + 2.4f, line + .08f * Mathf.Min(s, total - s));
            h[k] = Mathf.Max(Mathf.Max(line, clear), Gl(pts[k]));
        }
        // ground poking up through the deck lifts it, but only as a hump within the grade, not a spike
        float gr = maxGrade > 0 ? maxGrade : .08f; int m = pts.Length;
        for (int k = 1; k < m - 1; k++) h[k] = Mathf.Max(h[k], h[k - 1] - gr * Vector2.Distance(pts[k - 1], pts[k]));
        for (int k = m - 2; k > 0; k--) h[k] = Mathf.Max(h[k], h[k + 1] - gr * Vector2.Distance(pts[k + 1], pts[k]));
        for (int k = 0; k < m; k++) h[k] += lift;
        return h;
    }
    /// Concrete headwall where a road or track goes into a tunnel: pillars and a lintel round a dark opening,
    /// built up to the ground above the tunnel.
    static void Portal(MeshBuf b, Vector2 p, Vector2 into, float y, float w) {
        if (into.sqrMagnitude < 1e-6f) return;
        into.Normalize(); var side = new Vector2(into.y, -into.x);
        float clear = w < 5 ? 2.8f : 5.2f, top = Mathf.Clamp(Mathf.Max(y + clear + .9f, Gl(p + into * 8) + .5f), y + clear + .9f, y + 16);
        float pw = 1.0f, t = .9f; var face = -into; // the wall faces back along the line
        Vector3 At(float s, float h, float d) => new(p.x + side.x * s + into.x * d, h, p.y + side.y * s + into.y * d);
        Box(b, "concrete", At(-(w * .5f + pw * .5f), (y - .5f + top) * .5f, t * .5f), new Vector3(pw, top - y + .5f, t), face);
        Box(b, "concrete", At(w * .5f + pw * .5f, (y - .5f + top) * .5f, t * .5f), new Vector3(pw, top - y + .5f, t), face);
        Box(b, "concrete", At(0, (y + clear + top) * .5f, t * .5f), new Vector3(w, top - y - clear, t), face);
    }

    /// A pedestrian crossing across the road at x: white bars 0.5 m wide and 3 m long along the road, 1 m apart.
    static void Zebra(MeshBuf b, Vector2[] pts, float[] hs, Vector2 x, float width) {
        int best = 0; float bd = float.MaxValue;
        for (int k = 0; k < pts.Length; k++) { float d = (pts[k] - x).sqrMagnitude; if (d < bd) { bd = d; best = k; } }
        int a = Mathf.Max(0, best - 1), c = Mathf.Min(pts.Length - 1, best + 1); if (a == c) return;
        var dir = (pts[c] - pts[a]).normalized; var side = new Vector2(dir.y, -dir.x);
        var mid = pts[best] + dir * Vector2.Dot(x - pts[best], dir); // on the road's centre line
        float y = hs[best] + .009f, half = width * .5f - .3f;
        for (float o = -half + .25f; o <= half - .25f + .01f; o += 1f) {
            var m = mid + side * o; Vector2 l = dir * 1.5f, w = side * .25f;
            b.Quad("paint", new(m.x - l.x - w.x, y, m.y - l.y - w.y), new(m.x + l.x - w.x, y, m.y + l.y - w.y), new(m.x + l.x + w.x, y, m.y + l.y + w.y), new(m.x - l.x + w.x, y, m.y - l.y + w.y),
                Vector2.zero, Vector2.up, Vector2.one, Vector2.right, Color.white);
        }
    }

    static float[] Add(float[] h, float d) { var o = new float[h.Length]; for (int k = 0; k < h.Length; k++) o[k] = h[k] + d; return o; }
    static Vector2[] Offset(Vector2[] pts, float off) {
        int n = pts.Length; var o = new Vector2[n];
        for (int k = 0; k < n; k++) {
            Vector2 d0 = k > 0 ? (pts[k] - pts[k - 1]).normalized : (pts[1] - pts[0]).normalized;
            Vector2 d1 = k < n - 1 ? (pts[k + 1] - pts[k]).normalized : d0;
            var d = (d0 + d1); if (d.sqrMagnitude < 1e-6f) d = d1; d.Normalize();
            o[k] = pts[k] + new Vector2(-d.y, d.x) * off;
        }
        return o;
    }
    /// A solid white line 12 cm wide along pts, left out over the first and last 10 m (junctions).
    static void EdgeLine(MeshBuf b, Vector2[] pts, float[] ys) {
        float total = 0; var arc = new float[pts.Length];
        for (int k = 1; k < pts.Length; k++) { total += Vector2.Distance(pts[k - 1], pts[k]); arc[k] = total; }
        if (total < 25) return;
        for (int k = 0; k + 1 < pts.Length; k++) {
            if (arc[k] < 10 || arc[k + 1] > total - 10) continue;
            var a = pts[k]; var c = pts[k + 1]; var d = (c - a).normalized; var nn = new Vector2(-d.y, d.x) * .06f;
            float y0 = ys[k] + .007f, y1 = ys[k + 1] + .007f;
            b.Quad("paint", new(a.x + nn.x, y0, a.y + nn.y), new(c.x + nn.x, y1, c.y + nn.y), new(c.x - nn.x, y1, c.y - nn.y), new(a.x - nn.x, y0, a.y - nn.y), Vector2.zero, Vector2.up, Vector2.one, Vector2.right, Color.white);
        }
    }

    static void Dashes(MeshBuf b, Vector2[] pts, float[] ys, float lift) {
        float total = 0; for (int k = 0; k + 1 < pts.Length; k++) total += Vector2.Distance(pts[k], pts[k + 1]);
        float s = 0;
        for (int k = 0; k + 1 < pts.Length; k++) {
            var a = pts[k]; var c = pts[k + 1]; float l = Vector2.Distance(a, c); if (l < .01f) continue;
            var d = (c - a) / l; var nn = new Vector2(-d.y, d.x) * .06f;
            for (float x = Mathf.Ceil(s / 12f) * 12f - s; x + 3 <= l; x += 12) {
                float g = s + x; if (g < 12 || g > total - 12) continue; // keep junctions clear
                var p0 = a + d * x; var p1 = a + d * (x + 3);
                float y0 = Mathf.Lerp(ys[k], ys[k + 1], x / l) + lift, y1 = Mathf.Lerp(ys[k], ys[k + 1], Mathf.Min(1, (x + 3) / l)) + lift;
                b.Quad("paint", new(p0.x + nn.x, y0, p0.y + nn.y), new(p1.x + nn.x, y1, p1.y + nn.y), new(p1.x - nn.x, y1, p1.y - nn.y), new(p0.x - nn.x, y0, p0.y - nn.y), Vector2.zero, Vector2.up, Vector2.one, Vector2.right, Color.white);
            }
            s += l;
        }
    }
    /// Whether p, at height y, lies on one of the other decks: there two decks of one bridge meet (the carriageway,
    /// the pavement, the tram tracks) and no parapet stands between them.
    static bool OnOtherDeck(List<(Vector2[] pts, float[] hs, float w, bool sides, bool sea)> decks, int self, Vector2 p, float y) {
        for (int q = 0; q < decks.Count; q++) {
            if (q == self) continue; var (dp, dh, dw, _, _) = decks[q];
            for (int k = 0; k + 1 < dp.Length; k++)
                if (Geo.SegDist(p, dp[k], dp[k + 1]) < dw * .5f + .6f && Mathf.Abs((dh[k] + dh[k + 1]) * .5f - y) < 1.5f) return true;
        }
        return false;
    }
    static void BridgeSides(MeshBuf b, Vector2[] pts, float w, float[] ys, bool overSea, System.Func<Vector2, float, bool> joined,
                            List<(Vector2[] pts, float[] hs, float w, bool sides, bool sea)> decks, int self) {
        // short bridges over the canals and the river are the old stone arches: granite sides that come down to the
        // water at the ends and arch up in the middle. Longer ones, and overpasses, are concrete with a flat underside.
        float total = 0; var arc = new float[pts.Length];
        for (int k = 1; k < pts.Length; k++) { total += Vector2.Distance(pts[k - 1], pts[k]); arc[k] = total; }
        bool stone = total < 70 && overSea;
        string mat = stone ? "stone" : "concrete";
        float Under(int k) {
            float deck = ys[k] - (stone ? .7f : 1.1f);
            if (!stone) return deck;
            float u = total > 0 ? arc[k] / total : .5f, arch = Mathf.Sqrt(Mathf.Sin(Mathf.PI * Mathf.Clamp01(u)));
            return Mathf.Lerp(WaterY - .2f, deck, arch);
        }
        void Side(Vector2 p0, Vector2 p1, float b0, float t0, float b1, float t1) {
            float l = Vector2.Distance(p0, p1);
            b.Quad(mat, new(p0.x, b0, p0.y), new(p0.x, t0, p0.y), new(p1.x, t1, p1.y), new(p1.x, b1, p1.y), new(0, b0), new(0, t0), new(l, t1), new(l, b1), Color.white);
        }
        // which parapet pieces stand (per side, per segment): none where another road joins
        var open = new Dictionary<float, bool[]>();
        foreach (float side in new[] { 1f, -1f }) {
            var q = Offset(pts, side * (w * .5f + .6f)); var o = open[side] = new bool[pts.Length];
            for (int k = 0; k + 1 < pts.Length; k++) o[k] = joined((q[k] + q[k + 1]) * .5f, (ys[k] + ys[k + 1]) * .5f) || joined(q[k], ys[k]) || joined(q[k + 1], ys[k + 1]);
        }
        foreach (float side in new[] { 1f, -1f }) {
            var e = Offset(pts, side * w * .5f);
            for (int k = 0; k + 1 < e.Length; k++) {
                if (open[side][k] || OnOtherDeck(decks, self, (e[k] + e[k + 1]) * .5f, (ys[k] + ys[k + 1]) * .5f)) continue;
                int i0 = side > 0 ? k + 1 : k, i1 = side > 0 ? k : k + 1; // outward-facing
                Side(e[i0], e[i1], Under(i0), ys[i0] + .9f, Under(i1), ys[i1] + .9f);
                Side(e[i1], e[i0], ys[i1], ys[i1] + .9f, ys[i0], ys[i0] + .9f); // inner face of the parapet
            }
        }
        var L0 = Offset(pts, w * .5f); var R0 = Offset(pts, -w * .5f);
        for (int k = 0; k + 1 < pts.Length; k++) { // underside
            float y0 = Under(k), y1 = Under(k + 1);
            Vector3 a = new(L0[k].x, y0, L0[k].y), bb = new(L0[k + 1].x, y1, L0[k + 1].y), c = new(R0[k + 1].x, y1, R0[k + 1].y), d = new(R0[k].x, y0, R0[k].y);
            b.Quad(mat, d, c, bb, a, Vector2.zero, Vector2.up, Vector2.one, Vector2.right, Color.white);
        }
        // a cap on each parapet
        foreach (float side in new[] { 1f, -1f }) {
            var o = Offset(pts, side * (w * .5f + .12f)); var i = Offset(pts, side * (w * .5f - .12f));
            for (int k = 0; k + 1 < pts.Length; k++) {
                if (open[side][k] || OnOtherDeck(decks, self, (o[k] + o[k + 1] + i[k] + i[k + 1]) * .25f, (ys[k] + ys[k + 1]) * .5f)) continue;
                float y0 = ys[k] + .92f, y1 = ys[k + 1] + .92f;
                Vector3 a = new(o[k].x, y0, o[k].y), bb = new(o[k + 1].x, y1, o[k + 1].y), c = new(i[k + 1].x, y1, i[k + 1].y), d = new(i[k].x, y0, i[k].y);
                if (side > 0) b.Quad(mat, d, c, bb, a, o[k], o[k + 1], i[k + 1], i[k], Color.white); else b.Quad(mat, a, bb, c, d, o[k], o[k + 1], i[k + 1], i[k], Color.white);
            }
        }
    }

    // ================================================================ platforms
    public const float PlatformH = .6f;
    /// Railway platforms: a paved slab 0.6 m above the ground, following its slope, with a concrete face down to the
    /// ground and a white line half a metre in from the edge.
    static void Platforms(MeshBuf b, GbgTile t) {
        var edge = new Color32(225, 222, 214, 255);
        // the tracks a train passes along: the mapped rails and the train routes' own lines, which can lie a metre off them
        var tracks = new List<(Vector2 a, Vector2 b)>();
        foreach (var r in t.rails) if (r.Kind != "tram") for (int k = 0; k + 1 < r.pts.Length; k++) tracks.Add((r.pts[k], r.pts[k + 1]));
        if (Transit.I != null) {
            Vector2 lo = new(t.i * T - 20, t.j * T - 20), hi = new((t.i + 1) * T + 20, (t.j + 1) * T + 20);
            foreach (var r in Transit.I.routes) if (r.train) for (int k = 0; k + 1 < r.pts.Length; k++) {
                Vector2 p = r.pts[k], q = r.pts[k + 1];
                if (Mathf.Max(p.x, q.x) < lo.x || Mathf.Min(p.x, q.x) > hi.x || Mathf.Max(p.y, q.y) < lo.y || Mathf.Min(p.y, q.y) > hi.y) continue;
                tracks.Add((p, q));
            }
        }
        const float Clear = VehicleMeshes.TrainW * .5f + .15f; // from a track's centre to the platform edge
        foreach (var a in t.areas) {
            if (a.Kind != "platform") continue;
            var rings = new List<Vector2[]>();
            for (int ri = 0; ri < a.rings.Count; ri++) { // edges cut into 5 m steps so the top follows the ground
                var r = Geo.Oriented(a.rings[ri], ri == 0); var c = new Vector2[r.Length + 1]; r.CopyTo(c, 0); c[^1] = r[0];
                var d = Densify(c, 5); rings.Add(d[..^1]);
            }
            // keep the edge clear of the trains: a point too near a track moves back to the platform's side of it
            foreach (var r in rings) {
                var moved = (Vector2[])r.Clone();
                for (int k = 0; k < r.Length; k++) {
                    float bd = Clear; int bi = -1;
                    for (int q = 0; q < tracks.Count; q++) { float dd = Geo.SegDist(r[k], tracks[q].a, tracks[q].b); if (dd < bd) { bd = dd; bi = q; } }
                    if (bi < 0) continue;
                    var (ta, tb) = tracks[bi]; var dir = (tb - ta).normalized; var nrm = new Vector2(-dir.y, dir.x);
                    var foot = ta + dir * Mathf.Clamp(Vector2.Dot(r[k] - ta, dir), 0, Vector2.Distance(ta, tb));
                    Vector2 mid = Vector2.zero; int n = 0; // which side the platform is on, from its own points nearby
                    foreach (var o in r) if ((o - r[k]).sqrMagnitude < 400) { mid += o; n++; }
                    float side = Vector2.Dot(mid / Mathf.Max(1, n) - foot, nrm) >= 0 ? 1 : -1;
                    moved[k] = foot + nrm * side * Clear;
                }
                moved.CopyTo(r, 0);
            }
            var verts = new List<Vector2>(); var tri = new List<int>(); Geo.Triangulate(rings, verts, tri);
            for (int k = 0; k + 2 < tri.Count; k += 3) {
                Vector2 p0 = verts[tri[k]], p1 = verts[tri[k + 1]], p2 = verts[tri[k + 2]];
                Vector3 a0 = new(p0.x, Gl(p0) + PlatformH, p0.y), a1 = new(p1.x, Gl(p1) + PlatformH, p1.y), a2 = new(p2.x, Gl(p2) + PlatformH, p2.y);
                if (Vector3.Cross(a1 - a0, a2 - a0).y > 0) b.Tri("sidewalk", a0, a1, a2, p0, p1, p2, Color.white);
                else b.Tri("sidewalk", a0, a2, a1, p0, p2, p1, Color.white);
            }
            foreach (var r in rings) // outer ring CCW and holes CW: outward is always to the right
                for (int k = 0; k < r.Length; k++) {
                    Vector2 p0 = r[k], p1 = r[(k + 1) % r.Length]; float l = Vector2.Distance(p0, p1); if (l < .05f) continue;
                    float g0 = Gl(p0), g1 = Gl(p1), u = 0;
                    b.Quad("concrete", new(p0.x, g0 - .3f, p0.y), new(p0.x, g0 + PlatformH, p0.y), new(p1.x, g1 + PlatformH, p1.y), new(p1.x, g1 - .3f, p1.y),
                        new(u, 0), new(u, 1), new(u + l, 1), new(u + l, 0), new Color32(190, 188, 182, 255));
                    var inn = new Vector2(-(p1 - p0).y, (p1 - p0).x) / l; // to the left: onto the platform
                    Vector2 s0 = p0 + inn * .5f, s1 = p1 + inn * .5f, e0 = s0 + inn * .1f, e1 = s1 + inn * .1f;
                    var q = new[] { s0, s1, e1, e0 }; var y = new float[4]; for (int m = 0; m < 4; m++) y[m] = Gl(q[m]) + PlatformH + .006f;
                    Vector3 v0 = new(s0.x, y[0], s0.y), v1 = new(s1.x, y[1], s1.y), v2 = new(e1.x, y[2], e1.y), v3 = new(e0.x, y[3], e0.y);
                    if (Vector3.Cross(v1 - v0, v3 - v0).y > 0) b.Quad("paint", v0, v1, v2, v3, Vector2.zero, Vector2.right, Vector2.one, Vector2.up, edge);
                    else b.Quad("paint", v0, v3, v2, v1, Vector2.zero, Vector2.up, Vector2.one, Vector2.right, edge);
                }
        }
    }

    // ================================================================ quays
    /// Stone quay walls along the sea-level water (river, harbour, canals): a granite coping at street level and a
    /// vertical wall down to the bed, set a metre into the water so the terrain's step down is hidden behind it.
    static void Quays(MeshBuf b, GbgTile t, Vector2 org, List<(List<Vector2[]> rings, float level)> lakes, List<(Vector2[] pts, float w)> bridges) {
        var lakeSet = new HashSet<List<Vector2[]>>(); foreach (var (r, _) in lakes) lakeSet.Add(r);
        foreach (var a in t.areas) {
            if (a.Kind != "water" || lakeSet.Contains(a.rings)) continue;
            for (int ri = 0; ri < a.rings.Count; ri++) {
                var ring = Geo.Oriented(a.rings[ri], ri == 0); // outer CCW, holes CW: land is always on the right
                for (int k = 0; k < ring.Length; k++) {
                    Vector2 p0 = ring[k], p1 = ring[(k + 1) % ring.Length]; float l = Vector2.Distance(p0, p1); if (l < .2f) continue;
                    var mid = (p0 + p1) * .5f - org; if (mid.x < .6f || mid.y < .6f || mid.x > T - .6f || mid.y > T - .6f) continue; // tile edge, not a shore
                    var d = (p1 - p0) / l; var water = new Vector2(-d.y, d.x); // left of the edge
                    int steps = Mathf.Max(1, Mathf.CeilToInt(l / 6));
                    for (int s = 0; s < steps; s++) {
                        Vector2 a0 = Vector2.Lerp(p0, p1, s / (float)steps), a1 = Vector2.Lerp(p0, p1, (s + 1) / (float)steps);
                        Vector2 w0 = a0 + water * 1.5f, w1 = a1 + water * 1.5f;
                        float g0 = Mathf.Max(Gl(a0 - water * .5f), .3f) + .2f, g1 = Mathf.Max(Gl(a1 - water * .5f), .3f) + .2f;
                        // under a bridge deck only the wall, stopping below the deck: no coping, kerb or railing through the street
                        var am = (a0 + a1) * .5f; bool under = false;
                        foreach (var (bp, bw) in bridges) { for (int q = 0; q + 1 < bp.Length && !under; q++) if (Geo.SegDist(am, bp[q], bp[q + 1]) < bw * .5f + .3f) under = true; if (under) break; }
                        if (under) {
                            g0 -= 1.2f; g1 -= 1.2f;
                            b.Quad("stone", new(w1.x, BedY, w1.y), new(w1.x, g1, w1.y), new(w0.x, g0, w0.y), new(w0.x, BedY, w0.y), new(0, BedY), new(0, g1), new(Vector2.Distance(w0, w1), g0), new(Vector2.Distance(w0, w1), BedY), new Color32(172, 170, 166, 255));
                            continue;
                        }
                        // coping from just inland of the edge out to the wall (covering the terrain's step at the shore),
                        // then the wall face down to the bed
                        a0 -= water * .6f; a1 -= water * .6f;
                        b.Quad("stone", new(a0.x, g0, a0.y), new(w0.x, g0, w0.y), new(w1.x, g1, w1.y), new(a1.x, g1, a1.y), a0, w0, w1, a1, new Color32(205, 205, 200, 255));
                        b.Quad("stone", new(w1.x, BedY, w1.y), new(w1.x, g1, w1.y), new(w0.x, g0, w0.y), new(w0.x, BedY, w0.y), new(0, BedY), new(0, g1), new(Vector2.Distance(w0, w1), g0), new(Vector2.Distance(w0, w1), BedY), new Color32(172, 170, 166, 255));
                        // the kerb's land-side face (20 cm)
                        b.Quad("stone", new(a0.x, g0 - .35f, a0.y), new(a0.x, g0, a0.y), new(a1.x, g1, a1.y), new(a1.x, g1 - .35f, a1.y), new(0, 0), new(0, .35f), new(1, .35f), new(1, 0), new Color32(205, 205, 200, 255));
                        // iron railing on the coping, as along the canals; open where a bridge meets the quay
                        Vector2 r0 = w0 - water * .55f, r1 = w1 - water * .55f; bool open = false;
                        foreach (var (bp, bw) in bridges) { for (int q = 0; q + 1 < bp.Length && !open; q++) if (Geo.SegDist((r0 + r1) * .5f, bp[q], bp[q + 1]) < bw * .5f + 1.5f) open = true; if (open) break; }
                        if (!open) Railing(b, r0, r1, g0, g1, d);
                    }
                }
            }
        }
    }

    static readonly Color32 Iron = new(38, 42, 44, 255);
    static void Railing(MeshBuf b, Vector2 a, Vector2 c, float ya, float yc, Vector2 dir) {
        float l = Vector2.Distance(a, c); int posts = Mathf.Max(1, Mathf.RoundToInt(l / 2f));
        var n = new Vector2(-dir.y, dir.x);
        for (int k = 0; k < posts; k++) {
            float u = k / (float)posts; var p = Vector2.Lerp(a, c, u); float y = Mathf.Lerp(ya, yc, u);
            Box(b, "paint", new Vector3(p.x, y + .5f, p.y), new Vector3(.05f, 1f, .05f), n, Iron);
        }
        foreach (float h in new[] { 1.0f, .55f, .12f }) {
            var m = (a + c) * .5f; float y = (ya + yc) * .5f + h;
            Box(b, "paint", new Vector3(m.x, y, m.y), new Vector3(l, h == 1.0f ? .06f : .03f, .04f), n, Iron);
        }
    }

    // ================================================================ water barrier
    /// Invisible walls along quays so walkers do not drop into the river; open where a bridge crosses.
    static void WaterBarrier(Transform parent, GbgTile t, Vector2 org, List<(Vector2[] pts, float w)> bridges) {
        var pts = new List<Vector3>(); var tri = new List<int>();
        foreach (var a in t.areas) if (a.Kind == "water") foreach (var ring in a.rings)
            for (int k = 0, m = ring.Length - 1; k < ring.Length; m = k++) {
                Vector2 p0 = ring[m], p1 = ring[k]; float l = Vector2.Distance(p0, p1); int steps = Mathf.Max(1, Mathf.CeilToInt(l / 4));
                for (int s = 0; s < steps; s++) {
                    var q0 = Vector2.Lerp(p0, p1, s / (float)steps); var q1 = Vector2.Lerp(p0, p1, (s + 1) / (float)steps); var mid = (q0 + q1) * .5f;
                    var lo = mid - org; if (lo.x < .6f || lo.y < .6f || lo.x > T - .6f || lo.y > T - .6f) continue; // tile border, not a shore
                    bool open = false;
                    foreach (var (bp, bw) in bridges) { for (int i = 0; i + 1 < bp.Length && !open; i++) if (Geo.SegDist(mid, bp[i], bp[i + 1]) < bw * .5f + 3) open = true; if (open) break; }
                    if (open) continue;
                    int b = pts.Count;
                    float g0 = Gl(q0), g1 = Gl(q1);
                    pts.Add(new(q0.x, g0 - 3, q0.y)); pts.Add(new(q0.x, g0 + 1.3f, q0.y)); pts.Add(new(q1.x, g1 + 1.3f, q1.y)); pts.Add(new(q1.x, g1 - 3, q1.y));
                    tri.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3, b, b + 2, b + 1, b, b + 3, b + 2 });
                }
            }
        MeshBuf.ColliderOnly(parent, "quay barrier", pts, tri);
    }

    // ================================================================ buildings
    struct Style {
        public string wall, upper, plinth, roof, window; public Color32 tint, roofTint;
        public float spacing, ww, wh, sill, upperFrom; public bool shops, ribbon, pitched, noWindows;
    }

    static readonly Color32[] Plaster = { new(236, 214, 170, 255), new(226, 196, 160, 255), new(214, 222, 205, 255), new(240, 232, 214, 255), new(222, 180, 150, 255), new(205, 196, 186, 255), new(240, 220, 190, 255) };
    static readonly Color32[] Wood = { new(230, 196, 120, 255), new(160, 186, 150, 255), new(170, 110, 85, 255), new(225, 220, 200, 255), new(200, 170, 120, 255) };
    static readonly Color32[] Falu = { new(150, 52, 40, 255), new(236, 230, 214, 255), new(232, 206, 120, 255), new(140, 160, 150, 255) };

    static Style StyleFor(GbgTile.Building b, Vector2 c, uint h) {
        float r0 = Geo.Rand(h, 1), r1 = Geo.Rand(h, 2);
        string ty = b.type ?? "yes"; float d = c.magnitude; float hgt = b.height - b.minHeight;
        var s = new Style { wall = "plaster", tint = Plaster[(int)(r0 * Plaster.Length) % Plaster.Length], roof = "roofflat", roofTint = Color.white, window = "win", spacing = 2.7f, ww = 1.15f, wh = 1.7f, sill = .9f, plinth = "stone", upperFrom = -1 };
        switch (ty) {
            case "house": case "detached": case "semidetached_house": case "terrace": case "cabin": case "bungalow": case "farm":
                s.wall = r1 < .5f ? "planks" : "planks2"; s.tint = Falu[(int)(r0 * Falu.Length) % Falu.Length]; s.pitched = true; s.roof = r1 < .6f ? "tiles" : "tilesgrey";
                s.spacing = 3.2f; s.ww = 1.1f; s.wh = 1.3f; s.plinth = null; return s;
            case "garage": case "garages": case "shed": case "roof": case "carport": case "hut": case "service": case "transformer_tower": case "toilets": case "kiosk":
                s.wall = "plaster"; s.noWindows = true; s.plinth = null; if (ty == "kiosk") { s.noWindows = false; s.shops = true; } return s;
            case "industrial": case "warehouse": case "manufacture": case "hangar": case "storage_tank": case "silo": case "factory":
                s.wall = r1 < .5f ? "corrugated" : "factory"; s.tint = r1 < .5f ? new Color32((byte)(150 + r0 * 80), (byte)(160 + r0 * 60), 170, 255) : Color.white; s.window = "win"; s.spacing = 6f; s.ww = 2.2f; s.wh = 1.2f; s.sill = 3.2f; s.plinth = null; return s;
            case "church": case "cathedral": case "chapel":
                s.wall = "sandstone"; s.tint = new Color32(235, 225, 210, 255); s.roof = "copper"; s.spacing = 4.5f; s.ww = 1.5f; s.wh = 4.5f; s.sill = 2.5f; return s;
        }
        bool modern = b.year >= 1960 || (b.year == 0 && (hgt > 28 || (c.x < -1300 && c.y > -500) || (c.y > 250 && c.x > -700))); // Lindholmen and Hisingen waterfront are mostly new
        bool office = ty is "mall" or "commercial" or "office" or "retail" or "hotel" or "government" or "university" or "college" or "hospital" or "public" or "civic" or "train_station" or "transportation" or "school";
        if (modern && office) {
            if (r0 < .55f) { s.wall = "glassgrid"; s.ribbon = true; s.window = "wintower"; s.spacing = 1.8f; s.wh = 2.2f; s.sill = .6f; s.tint = Color.white; }
            else { s.wall = r1 < .5f ? "facade" : "concretetile"; s.tint = Color.white; s.spacing = 2.2f; s.ww = 1.7f; s.wh = 2.0f; s.sill = .7f; }
            s.plinth = null; s.shops = ty is "retail" or "commercial"; return s;
        }
        if (modern) { s.wall = r1 < .4f ? "brick2" : "plaster"; if (s.wall != "plaster") s.tint = Color.white; s.spacing = 3.0f; s.ww = 1.4f; s.wh = 1.5f; s.plinth = null; return s; }
        // landshövdingehus: stone ground floor, two wooden floors above (Haga, Linné, Majorna, Kungsladugård)
        if (b.levels == 3 && hgt < 14 && c.x < -150 && c.y < -500 && b.year is 0 or (> 1870 and < 1945)) {
            s.wall = "plaster"; s.tint = new Color32(200, 196, 188, 255); s.upper = r1 < .5f ? "planks" : "planks2"; s.upperFrom = 3.6f;
            s.roof = "tilesgrey"; s.pitched = true; s.spacing = 2.4f; s.ww = 1.05f; s.wh = 1.6f; s.plinth = "stone";
            var wt = Wood[(int)(r0 * Wood.Length) % Wood.Length]; s.roofTint = Color.white; s.tint = wt; return s;
        }
        // stenstaden: 1880-1930 stone city blocks
        float pick = r1;
        if (pick < .3f) { s.wall = "brick"; s.tint = Color.white; } else if (pick < .45f) { s.wall = "brickyellow"; s.tint = Color.white; } else if (pick < .55f) { s.wall = "sandstone"; s.tint = Color.white; }
        s.pitched = true; s.roof = r0 < .3f ? "copper" : r0 < .7f ? "tilesgrey" : "tiles"; s.spacing = 2.5f; s.ww = 1.1f; s.wh = 1.9f; s.sill = .95f;
        s.shops = d < 1500 && hgt > 11 && Geo.Rand(h, 5) < .6f;
        return s;
    }

    static void Building(MeshBuf bld, MeshBuf win, GbgTile.Building b, string landmark = null, List<Vector2> focus = null) {
        if (b.rings.Count == 0 || b.rings[0].Length < 3) return;
        if (b.type is "bridge" or "construction") return; // bridge outlines: the deck comes from the road; sites have no shape yet
        if (b.type is "roof" or "carport") { Canopy(bld, b); return; }
        float y0 = Mathf.Max(0, b.minHeight), top = Mathf.Max(y0 + 2.5f, b.height);
        var outer = Geo.Oriented(b.rings[0], true); var c = Geo.Centroid(outer); uint h = Geo.Hash(c.x, c.y);
        var st = StyleFor(b, c, h);
        var mark = landmark != null ? Landmark(landmark) : null;
        if (mark != null) {
            st.wall = mark.wall; st.tint = mark.tint; st.noWindows = mark.noWindows; st.pitched = false; st.plinth = mark.plinth;
            st.upperFrom = -1; st.shops = false; st.roof = "roofflat";
            if (mark.windowH > 0) { st.wh = mark.windowH; st.ww = mark.windowW; st.spacing = mark.windowSpacing; st.sill = mark.sill; }
            if (b.type != "part" && mark.height > 0) top = Mathf.Max(y0 + 2.5f, mark.height); // OSM has only a default height
        }
        var rings = new List<Vector2[]> { outer }; for (int k = 1; k < b.rings.Count; k++) if (b.rings[k].Length >= 3) rings.Add(Geo.Oriented(b.rings[k], false));
        bool tagged = b.Roof != "flat";
        bool pitched = (st.pitched || tagged) && rings.Count == 1 && b.minHeight <= 0;
        float span = MinSpan(outer);
        float roofH = pitched ? Mathf.Clamp(span * (st.wall is "planks" or "planks2" && st.upperFrom < 0 ? .42f : .28f), 1.2f, 5.5f) : 0;
        float eave = Mathf.Max(y0 + 2.2f, top - roofH); if (pitched) roofH = top - eave;

        // walls
        foreach (var ring in rings) {
            float u = 0;
            for (int k = 0; k < ring.Length; k++) {
                Vector2 p0 = ring[k], p1 = ring[(k + 1) % ring.Length]; float l = Vector2.Distance(p0, p1); if (l < .05f) continue;
                // outer rings are CCW and holes CW, so the right side of p0->p1 is always outside the building
                float yb = y0 > 0 ? y0 : -.8f; // foundations go a little below the lowest ground under the footprint
                if (st.plinth != null && y0 <= 0 && eave > 4) { bld.Wall(st.plinth, p0, p1, -.8f, .9f, u, Color.white); yb = .9f; }
                if (st.upperFrom > 0 && eave > st.upperFrom + 1) { bld.Wall(st.wall, p0, p1, yb, st.upperFrom, u, st.tint); bld.Wall(st.upper, p0, p1, st.upperFrom, eave, u, st.tint); TrimBand(bld, p0, p1, st.upperFrom); }
                else bld.Wall(st.wall, p0, p1, yb, eave, u, st.tint);
                if (!st.noWindows) Windows(win, st, p0, p1, y0, eave, h + (uint)k * 7919u);
                u += l;
            }
        }
        // roof
        if (!pitched || !PitchedRoof(bld, outer, eave, roofH, st, h)) {
            bld.Flat(st.roof == "copper" ? "copper" : "roofflat", rings, eave, Color.white);
            if (eave - y0 > 6 && rings.Count == 1) Parapet(bld, outer, eave, st);
        }
        if (y0 > 0) bld.Flat(st.wall, rings, y0, st.tint, false); // underside of overhangs and building:parts in the air
        if (mark != null && mark.extra != 0 && eave - y0 > 12) LandmarkFront(bld, outer, eave, mark, focus);
    }

    // ================================================================ landmarks
    /// Hand-picked looks for buildings OSM gives only an outline for (Götaplatsen): wall, colour, height and a front.
    class Mark { public string wall = "brickyellow"; public Color32 tint; public float height, windowH, windowW, windowSpacing, sill; public bool noWindows; public string plinth; public int extra; }
    static Mark Landmark(string name) => name switch {
        // Konstmuseet (1923): warm yellow-brown brick, a tall arcade over a broad stair, almost no windows
        "Göteborgs konstmuseum" => new Mark { tint = new Color32(160, 136, 104, 255), height = 21, noWindows = true, extra = 1 },
        "Göteborgs konsthall" => new Mark { tint = new Color32(160, 136, 104, 255), height = 13, noWindows = true },
        // Stadsteatern (1934): light render, a row of columns towards the square, tall windows
        "Göteborgs Stadsteater" => new Mark { wall = "plaster", tint = new Color32(228, 220, 202, 255), height = 19, plinth = "stone", windowH = 3.2f, windowW = 1.3f, windowSpacing = 3.4f, sill = 1.2f, extra = 2 },
        // Konserthuset (1935): pale brick with tall, narrow windows
        "Göteborgs Konserthus" => new Mark { tint = new Color32(170, 150, 118, 255), height = 17, windowH = 3.6f, windowW = .9f, windowSpacing = 2.2f, sill = 1.4f },
        _ => null
    };

    /// The front of a landmark: the wall facing the nearest statue (the square), or the longest wall.
    static void LandmarkFront(MeshBuf b, Vector2[] r, float eave, Mark mark, List<Vector2> focus) {
        // the side to dress: the wall direction that best faces the nearest statue (the square), else the longest wall.
        // Fronts are often mapped as many short pieces, so the front is the strip of outline nearest that side.
        int n = r.Length; var cen = Geo.Centroid(r);
        Vector2 want = Vector2.zero; float fd = 120;
        if (focus != null) foreach (var f in focus) { float d = (f - cen).magnitude; if (d < fd) { fd = d; want = (f - cen) / d; } }
        Vector2 nrm = Vector2.zero; float score = float.MinValue;
        for (int k = 0; k < n; k++) {
            Vector2 a = r[k], c = r[(k + 1) % n]; float l = (c - a).magnitude; if (l < 3) continue;
            var d = (c - a) / l; var outN = new Vector2(d.y, -d.x);
            float sc = want == Vector2.zero ? l : Vector2.Dot(outN, want) + l * .002f;
            if (sc > score) { score = sc; nrm = outN; }
        }
        if (nrm == Vector2.zero) return;
        var dir = new Vector2(-nrm.y, nrm.x);
        float plane = float.MinValue; foreach (var p in r) plane = Mathf.Max(plane, Vector2.Dot(p, nrm));
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (var p in r) if (Vector2.Dot(p, nrm) > plane - 4) { float u = Vector2.Dot(p, dir); lo = Mathf.Min(lo, u); hi = Mathf.Max(hi, u); }
        float L = hi - lo; if (L < 12) return;
        var midp = nrm * plane + dir * ((lo + hi) * .5f);
        var stone = new Color32(214, 208, 196, 255); var dark = new Color32(40, 36, 34, 255);
        if (mark.extra == 1) {
            // a broad stair up to the arcade, then tall round-headed openings across the middle of the front
            float sw = Mathf.Min(L * .7f, 40); int steps = 5; float rise = .3f;
            for (int k = 0; k < steps; k++) {
                float hgt = (steps - k) * rise, depth = 1.0f; var cpos = midp + nrm * (k * depth + depth * .5f);
                Box(b, "stone", new Vector3(cpos.x, hgt * .5f - .4f, cpos.y), new Vector3(sw - k * .01f, hgt + .8f, depth), nrm, stone);
            }
            int arches = 7; float span = sw * .92f, pitch = span / arches, ow = pitch * .62f, oTop = Mathf.Min(eave * .8f, 16), oBot = steps * rise;
            for (int k = 0; k < arches; k++) {
                var cp = midp + dir * (-span * .5f + pitch * (k + .5f)) + nrm * .04f;
                Box(b, "paint", new Vector3(cp.x, (oBot + oTop - ow * .5f) * .5f, cp.y), new Vector3(ow, oTop - ow * .5f - oBot, .08f), nrm, dark);
                for (int s = 1; s <= 4; s++) { // the round head, as narrowing bands
                    float a0 = (s - .5f) / 4f * Mathf.PI * .5f, wv = ow * Mathf.Cos(a0), y = oTop - ow * .5f + ow * .5f * (s - .5f) / 4f;
                    Box(b, "paint", new Vector3(cp.x, y, cp.y), new Vector3(wv, ow * .5f / 4f + .02f, .08f), nrm, dark);
                }
            }
        } else if (mark.extra == 2) {
            // a row of square columns carrying a deep cornice, in front of the middle of the wall
            int cols = 6; float span = Mathf.Min(L * .6f, 34), ch = Mathf.Min(eave * .62f, 12), outD = 2.6f;
            for (int k = 0; k < cols; k++) {
                var cp = midp + dir * (-span * .5f + span * k / (cols - 1)) + nrm * outD;
                Box(b, "plaster", new Vector3(cp.x, ch * .5f - .2f, cp.y), new Vector3(.9f, ch + .4f, .9f), nrm, mark.tint);
            }
            var ep = midp + nrm * (outD * .5f + .25f);
            Box(b, "plaster", new Vector3(ep.x, ch + .6f, ep.y), new Vector3(span + 1.6f, 1.2f, outD + 1.4f), nrm, mark.tint);
        }
    }

    /// A fountain basin: a low stone rim around water.
    static void Fountain(MeshBuf b, GbgTile.Building bd) {
        var outer = Geo.Oriented(bd.rings[0], true); var inner = Geo.Inset(outer, .45f); if (inner == null) return;
        var stone = new Color32(200, 196, 188, 255); const float rim = .55f;
        int n = outer.Length;
        for (int k = 0; k < n; k++) {
            Vector2 a = outer[k], c = outer[(k + 1) % n], ia = inner[k], ic = inner[(k + 1) % n];
            b.Wall("stone", a, c, -.4f, rim, 0, stone);
            b.Wall("stone", ic, ia, -.2f, rim, 0, stone); // the inner face, looking into the basin
            b.Quad("stone", new(a.x, rim, a.y), new(ia.x, rim, ia.y), new(ic.x, rim, ic.y), new(c.x, rim, c.y), a, ia, ic, c, stone);
        }
        b.Flat("water", new List<Vector2[]> { inner }, rim - .18f, Color.white);
    }

    /// A bronze figure on a stone plinth. Poseidon on Götaplatsen is seven metres tall, on a tall plinth in his fountain.
    static void Statue(MeshBuf b, GbgTile.Poi q, GbgTile t) {
        bool big = q.name == "Poseidon";
        float H = big ? 7f : 2.1f, plinth = big ? 3.4f : 1.4f, g = Gl(q.p);
        // facing: Poseidon looks down Kungsportsavenyn; others face the nearest street
        Vector2 f = new(-.8f, .6f);
        if (!big) {
            float bd = float.MaxValue; Vector2 near = q.p + Vector2.up;
            foreach (var rd in t.roads) if (rd.kind is >= 1 and <= 11) for (int k = 0; k + 1 < rd.pts.Length; k++) {
                Vector2 a = rd.pts[k], ab = rd.pts[k + 1] - a; float s = Mathf.Clamp01(Vector2.Dot(q.p - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-6f));
                var c = a + ab * s; float d = (c - q.p).sqrMagnitude; if (d < bd) { bd = d; near = c; }
            }
            f = near - q.p; if (f.sqrMagnitude < 1e-4f) f = Vector2.up;
        }
        f.Normalize(); var rt = new Vector2(f.y, -f.x);
        float pw = big ? 2.0f : .9f;
        Box(b, "stone", new Vector3(q.p.x, g + plinth * .5f - .3f, q.p.y), new Vector3(pw, plinth + .6f, pw), f, new Color32(190, 186, 178, 255));
        Box(b, "stone", new Vector3(q.p.x, g + plinth + .08f, q.p.y), new Vector3(pw + .3f, .16f, pw + .3f), f, new Color32(175, 171, 164, 255));
        var bronze = big ? new Color32(78, 118, 104, 255) : new Color32(92, 84, 70, 255); // Poseidon's green patina
        float y0 = g + plinth + .16f;
        void Part(float x, float y, float z, float sx, float sy, float sz) { var p = q.p + rt * (x * H) + f * (z * H); Box(b, "paint", new Vector3(p.x, y0 + y * H, p.y), new Vector3(sx * H, sy * H, sz * H), f, bronze); }
        // a standing nude: feet, calves and thighs a little apart, a narrow waist under a broad chest and shoulders
        foreach (float sd in new[] { -1f, 1f }) {
            Part(sd * .06f, .015f, .03f, .08f, .03f, .15f);                    // foot
            Part(sd * .06f, .14f, 0, .075f, .22f, .085f);                      // calf
            Part(sd * .065f, .37f, .005f, .1f, .25f, .11f);                    // thigh
        }
        Part(0, .53f, 0, .23f, .1f, .13f); Part(0, .61f, .005f, .2f, .08f, .12f);   // hips, waist
        Part(0, .71f, .01f, .3f, .13f, .16f); Part(0, .785f, 0, .37f, .05f, .14f);  // chest, shoulders
        Part(0, .83f, .005f, .065f, .05f, .065f); Part(0, .89f, .015f, .1f, .11f, .11f); // neck, head
        if (big) Part(0, .845f, .07f, .08f, .06f, .04f);                                // beard
        Part(-.2f, .7f, 0, .075f, .16f, .085f); Part(-.205f, .56f, .02f, .065f, .15f, .075f); Part(-.205f, .47f, .03f, .06f, .05f, .06f); // left arm down
        if (big) {
            // right arm raised forward, the fish held up in the hand
            Part(.22f, .76f, .04f, .14f, .07f, .085f); Part(.28f, .86f, .08f, .07f, .17f, .075f);
            Part(.29f, .96f, .1f, .06f, .05f, .06f); Part(.29f, 1.02f, .1f, .05f, .07f, .26f); Part(.29f, 1.03f, -.05f, .02f, .1f, .07f);
        }
        else { Part(.2f, .7f, 0, .075f, .16f, .085f); Part(.205f, .56f, .02f, .065f, .15f, .075f); }
    }

    /// Bus and tram stop shelter: steel posts, glass on the back and ends, a thin dark roof and a bench, open on the
    /// side that faces the nearest street or track.
    static void Shelter(MeshBuf bld, MeshBuf win, GbgTile.Building bd, GbgTile t) {
        var r = Geo.Oriented(bd.rings[0], true); int n = r.Length;
        // the open side: among the long edges, the one whose middle is nearest a road or track
        float maxL = 0; for (int k = 0; k < n; k++) maxL = Mathf.Max(maxL, (r[(k + 1) % n] - r[k]).magnitude);
        int front = -1; float best = float.MaxValue;
        for (int k = 0; k < n; k++) {
            Vector2 a = r[k], b = r[(k + 1) % n]; if ((b - a).magnitude < .6f * maxL) continue;
            var mid = (a + b) * .5f; float d = float.MaxValue;
            foreach (var rd in t.roads) if (rd.kind is >= 1 and <= 10 && (rd.flags & GbgTile.FTunnel) == 0) d = Mathf.Min(d, LineDist(rd.pts, mid));
            foreach (var rl in t.rails) if ((rl.flags & GbgTile.FTunnel) == 0) d = Mathf.Min(d, LineDist(rl.pts, mid));
            if (d < best) { best = d; front = k; }
        }
        const float top = 2.45f, panelLo = .12f, panelHi = 2.2f;
        var steel = new Color32(70, 74, 80, 255);
        for (int k = 0; k < n; k++) {
            Vector2 a = r[k], b = r[(k + 1) % n]; float l = (b - a).magnitude; if (l < .05f) continue;
            // posts at the corners
            Box(bld, "pole", new Vector3(a.x, top * .5f - .15f, a.y), new Vector3(.08f, top + .3f, .08f), b - a, steel);
            if (k == front) continue;
            var dir = (b - a) / l; var nrm = new Vector2(dir.y, -dir.x);
            // glass both ways (seen from inside and out), a steel rail at the top and bottom of the panels
            win.Wall("vwindow", a, b, panelLo, panelHi, 0, Color.white); win.Wall("vwindow", b, a, panelLo, panelHi, 0, Color.white);
            var mid = (a + b) * .5f;
            Box(bld, "pole", new Vector3(mid.x, panelHi + .03f, mid.y), new Vector3(l, .06f, .05f), nrm, steel);
            Box(bld, "pole", new Vector3(mid.x, panelLo - .03f, mid.y), new Vector3(l, .06f, .05f), nrm, steel);
            for (int m = 1; m < Mathf.RoundToInt(l / 1.4f); m++) { var p = a + dir * (l * m / Mathf.RoundToInt(l / 1.4f)); Box(bld, "pole", new Vector3(p.x, (panelLo + panelHi) * .5f, p.y), new Vector3(.05f, panelHi - panelLo, .05f), nrm, steel); }
        }
        // roof: a thin slab with dark edges, a little proud of the posts
        var roof = Geo.Inset(r, -.12f) ?? r; var rings = new List<Vector2[]> { roof };
        bld.Flat("roofflat", rings, top + .08f, new Color32(80, 84, 90, 255));
        bld.Flat("roofflat", rings, top, new Color32(120, 124, 128, 255), false);
        for (int k = 0; k < roof.Length; k++) bld.Wall("pole", roof[k], roof[(k + 1) % roof.Length], top, top + .08f, 0, steel);
        // the stop's name on a plate standing on the roof along the open side, lettered both ways, sized to fit
        if (front >= 0) {
            var cen = Geo.Centroid(r); string name = null; float nd = 40 * 40;
            foreach (var s in t.stops) if (s.name != null && s.Kind is "tram" or "bus" && (s.p - cen).sqrMagnitude < nd) { nd = (s.p - cen).sqrMagnitude; name = s.name; }
            Vector2 fa = r[front], fb = r[(front + 1) % n]; float fl = (fb - fa).magnitude;
            if (name != null && fl > 1.2f) {
                float letter = Mathf.Min(.2f, (fl - .3f) / Mathf.Max(.01f, TextWidth(name, 1))), pw = TextWidth(name, letter) + .24f, ph = Mathf.Max(.3f, letter * 1.8f);
                var dir = (fb - fa) / fl; var nrm = new Vector2(dir.y, -dir.x); var m = Vector2.Lerp(fa, fb, .5f) - nrm * .1f;
                var c = new Vector3(m.x, top + .08f + ph * .5f + .02f, m.y);
                Box(bld, "signstop", c, new Vector3(pw, ph, .04f), nrm);
                Text(bld, c, nrm, name, letter, new Color32(255, 255, 255, 255), true);
            }
        }
        // bench along the back (the edge opposite the open side)
        if (front >= 0) {
            Vector2 fa = r[front], fb = r[(front + 1) % n]; var dir = (fb - fa).normalized; var inward = new Vector2(-dir.y, dir.x);
            float depth = 0; foreach (var p in r) depth = Mathf.Max(depth, Vector2.Dot(p - fa, inward));
            float l = (fb - fa).magnitude, bl = Mathf.Min(l - .6f, 2.4f);
            if (depth > .9f && bl > .6f) {
                var c = (fa + fb) * .5f + inward * (depth - .32f);
                Box(bld, "pole", new Vector3(c.x, .44f, c.y), new Vector3(bl, .05f, .38f), inward, steel);
                foreach (float s in new[] { -.42f, .42f }) { var p = c + dir * (bl * s); Box(bld, "pole", new Vector3(p.x, .21f, p.y), new Vector3(.05f, .42f, .3f), inward, steel); }
            }
        }
    }

    /// Most tram and bus stops in the city have a glass shelter even where none is mapped: put a standard one
    /// (3.6 x 1.5 m) behind the stop pole, unless a shelter is mapped nearby or the spot is taken by a building,
    /// a road or the water.
    static List<GbgTile.Building> DefaultShelters(GbgTile t) {
        var res = new List<GbgTile.Building>(); var mapped = new List<Vector2>();
        foreach (var b in t.buildings) if (b.type == "shelter" && b.rings.Count > 0) mapped.Add(Geo.Centroid(b.rings[0]));
        foreach (var s in t.stops) {
            if (s.Kind is not ("tram" or "bus")) continue;
            bool near = false; foreach (var m in mapped) if ((m - s.p).sqrMagnitude < 30 * 30) { near = true; break; }
            if (near) continue;
            float best = 1e9f; Vector2 dir = Vector2.right; float w = 3;
            void Look(Vector2[] pts, float width) { for (int k = 0; k + 1 < pts.Length; k++) { float dd = Geo.SegDist(s.p, pts[k], pts[k + 1]); if (dd < best) { best = dd; dir = (pts[k + 1] - pts[k]).normalized; w = width; } } }
            if (s.Kind == "tram") foreach (var r in t.rails) Look(r.pts, 2.6f); else foreach (var r in t.roads) if (r.Kind is not ("footway" or "path" or "cycleway" or "steps")) Look(r.pts, r.width);
            if (best > 25) continue; // no street to stand beside
            var right = new Vector2(dir.y, -dir.x);
            var c = s.p + right * (w * .5f + 1.6f + 1.4f + BayRoom(s.p - dir * 2.6f, right)) - dir * 2.6f; // behind the pole and a little before it
            Vector2 hx = dir * 1.8f, hz = right * .75f;
            var ring = new[] { c - hx - hz, c + hx - hz, c + hx + hz, c - hx + hz };
            bool ok = Gl(c) > .2f && Ground.At(c.x, c.y) - Gl(c) < .5f;
            foreach (var r in t.roads) {
                if (!ok) break; if (r.Kind is "footway" or "path" or "cycleway" or "steps" or "pedestrian" or "track") continue;
                foreach (var q in ring) if (LineDist(r.pts, q) < r.width * .5f + .3f) { ok = false; break; }
            }
            foreach (var r in t.rails) { if (!ok) break; foreach (var q in ring) if (LineDist(r.pts, q) < 1.8f) { ok = false; break; } }
            foreach (var b in t.buildings) {
                if (!ok) break; if (b.rings.Count == 0 || b.rings[0].Length < 3) continue;
                foreach (var q in ring) if (Geo.Inside(b.rings[0], q)) { ok = false; break; }
                if (ok && Geo.Inside(ring, Geo.Centroid(b.rings[0]))) ok = false;
            }
            foreach (var o in res) if ((Geo.Centroid(o.rings[0]) - c).sqrMagnitude < 12 * 12) ok = false;
            if (!ok) continue;
            res.Add(new GbgTile.Building { type = "shelter", height = 2.6f, rings = new List<Vector2[]> { ring } });
        }
        return res;
    }

    // ================================================================ trees
    /// Trees: every mapped tree and tree row, woods planted densely (pine, birch and broadleaf), parks and
    /// cemeteries sparsely, and garden trees among the houses, never on a road, track, building or water.
    /// Runs on a worker thread: (model, position, scale, yaw) for each tree.
    static List<(int, Vector3, float, float)> TreeSpots(GbgTile t, Vector2 org, byte[] water) {
        var spots = new List<(int, Vector3, float, float)>();
        // what is taken, on a 2 m grid
        const int N = 256; var taken = new bool[N * N];
        void Mark(Vector2 p, float r) {
            int x0 = Mathf.Max(0, (int)((p.x - org.x - r) / 2)), x1 = Mathf.Min(N - 1, (int)((p.x - org.x + r) / 2)), z0 = Mathf.Max(0, (int)((p.y - org.y - r) / 2)), z1 = Mathf.Min(N - 1, (int)((p.y - org.y + r) / 2));
            for (int z = z0; z <= z1; z++) for (int x = x0; x <= x1; x++) taken[z * N + x] = true;
        }
        void Line(Vector2[] pts, float r) {
            for (int k = 0; k + 1 < pts.Length; k++) { float l = Vector2.Distance(pts[k], pts[k + 1]); int n = Mathf.Max(1, Mathf.CeilToInt(l / 1.5f)); for (int q = 0; q <= n; q++) Mark(Vector2.Lerp(pts[k], pts[k + 1], q / (float)n), r); }
        }
        foreach (var r in t.roads) if ((r.flags & GbgTile.FTunnel) == 0) Line(r.pts, r.width * .5f + (r.Kind is "footway" or "path" or "cycleway" or "steps" ? .6f : 1.6f));
        foreach (var r in t.rails) if ((r.flags & GbgTile.FTunnel) == 0) Line(r.pts, 3.5f);
        foreach (var b in t.buildings) {
            if (b.rings.Count == 0 || b.rings[0].Length < 3) continue; var ring = b.rings[0];
            Vector2 mn = ring[0], mx = ring[0]; foreach (var p in ring) { mn = Vector2.Min(mn, p); mx = Vector2.Max(mx, p); }
            for (float z = mn.y - 2; z <= mx.y + 2; z += 2) for (float x = mn.x - 2; x <= mx.x + 2; x += 2) {
                var q = new Vector2(x, z); if (Geo.Inside(ring, q) || Geo.SegDistRing(ring, q) < 2.5f) Mark(q, 0);
            }
        }
        bool Free(Vector2 p) {
            int x = (int)(p.x - org.x), z = (int)(p.y - org.y); if (x < 0 || z < 0 || x >= 512 || z >= 512) return false;
            return !taken[(z / 2) * N + x / 2] && water[z * 512 + x] == 0;
        }
        void Plant(Vector2 p, int model, uint h, float scale) {
            spots.Add((model, new Vector3(p.x, t.LandHeight(p.x, p.y) - .15f, p.y), scale * (.8f + .45f * Geo.Rand(h, 7)), Geo.Rand(h, 8) * 360));
            Mark(p, 1.5f);
        }
        static int Broadleaf(uint h) => 3 + (int)(Geo.Rand(h, 5) * 3.999f);
        // mapped trees first (but none standing in a carriageway, where the mapped position or the road's
        // estimated width puts them)
        var grid = new RoadGrid(t);
        foreach (var q in t.pois) {
            if (!q.kind.StartsWith("tree") || grid.On(q.p, .8f)) continue;
            var lp = q.p - org; if (lp.x < 0 || lp.y < 0 || lp.x >= T || lp.y >= T) continue;
            uint h = Geo.Hash(q.p.x, q.p.y);
            int model = q.kind == "tree=needle" ? 2 : Geo.Rand(h, 4) < .25f ? (Geo.Rand(h, 6) < .5f ? 0 : 1) : Broadleaf(h);
            Plant(q.p, model, h, .85f);
        }
        // areas: a jittered grid at a spacing and a share of the points kept
        foreach (var a in t.areas) {
            string k = a.Kind; float sp, keep; switch (k) {
                case "wood": sp = 7; keep = .9f; break;
                case "park": case "cemetery": sp = 16; keep = .45f; break;
                case "grass": sp = 22; keep = .2f; break;
                case "residential": sp = 17; keep = .35f; break;
                default: continue;
            }
            if (a.rings.Count == 0 || a.rings[0].Length < 3) continue;
            var outer = a.rings[0]; Vector2 mn = outer[0], mx = outer[0]; foreach (var p in outer) { mn = Vector2.Min(mn, p); mx = Vector2.Max(mx, p); }
            mn = Vector2.Max(mn, org); mx = Vector2.Min(mx, org + new Vector2(T, T));
            float x0 = Mathf.Floor(mn.x / sp) * sp, z0 = Mathf.Floor(mn.y / sp) * sp;
            for (float z = z0; z < mx.y; z += sp) for (float x = x0; x < mx.x; x += sp) {
                uint h = Geo.Hash(x * 1.37f + sp, z * .71f);
                if (Geo.Rand(h, 1) > keep) continue;
                var p = new Vector2(x + Geo.Rand(h, 2) * sp, z + Geo.Rand(h, 3) * sp);
                if (!Free(p) || !Geo.Inside(outer, p)) continue;
                bool hole = false; for (int r = 1; r < a.rings.Count && !hole; r++) hole = Geo.Inside(a.rings[r], p);
                if (hole) continue;
                float u = Geo.Rand(h, 4); int model;
                if (k == "wood") model = u < .45f ? 2 : u < .75f ? (Geo.Rand(h, 6) < .5f ? 0 : 1) : Broadleaf(h);
                else model = u < .2f ? (Geo.Rand(h, 6) < .5f ? 0 : 1) : u < .3f && k != "residential" ? 2 : Broadleaf(h);
                Plant(p, model, h, k == "residential" ? .8f : 1f);
            }
        }
        return spots;
    }

    /// Extra distance from the road for a stop pole or shelter beside a bus bay: the bay's width where it stands
    /// (its tapers included) plus the kerb, so the pole and shelter are behind the bay, never in it.
    static float BayRoom(Vector2 p, Vector2 right) {
        float room = 0;
        foreach (var b in Transit.Bays) {
            if ((b.p - p).sqrMagnitude > 70 * 70 || Vector2.Dot(new Vector2(b.dir.y, -b.dir.x), right) < .5f) continue;
            int best = -1; float bd = (b.hw + 12) * (b.hw + 12);
            for (int q = 0; q < b.road.Length; q++) { float d = (b.road[q] - p).sqrMagnitude; if (d < bd) { bd = d; best = q; } }
            if (best < 0) continue;
            float w = 0; // widest point within 4 m along, for the pole's and shelter's own length
            for (int q = Mathf.Max(0, best - 2); q <= Mathf.Min(b.road.Length - 1, best + 2); q++) w = Mathf.Max(w, (b.outer[q] - b.road[q]).magnitude - b.hw);
            if (w > .05f) room = Mathf.Max(room, w + .3f);
        }
        return room;
    }

    static float LineDist(Vector2[] pts, Vector2 q) {
        float d = float.MaxValue;
        for (int k = 0; k + 1 < pts.Length; k++) {
            Vector2 a = pts[k], ab = pts[k + 1] - a; float s = Mathf.Clamp01(Vector2.Dot(q - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-6f));
            d = Mathf.Min(d, (a + ab * s - q).sqrMagnitude);
        }
        return Mathf.Sqrt(d);
    }

    /// Open shelter (tram stop canopies, carports, fuel stations): a thin roof slab on posts, nothing underneath.
    static void Canopy(MeshBuf b, GbgTile.Building bd) {
        var outer = Geo.Oriented(bd.rings[0], true);
        float top = Mathf.Clamp(bd.height, 2.6f, 12f), y0 = bd.minHeight > .5f ? bd.minHeight : top - .3f;
        var rings = new List<Vector2[]> { outer };
        b.Flat("roofflat", rings, top, new Color32(150, 156, 162, 255));
        b.Flat("roofflat", rings, y0, new Color32(120, 126, 132, 255), false);
        for (int k = 0; k < outer.Length; k++) b.Wall("concrete", outer[k], outer[(k + 1) % outer.Length], y0, top, 0, new Color32(150, 156, 162, 255));
        // posts just inside the corners, at most eight
        var inner = Geo.Inset(outer, .35f) ?? outer; int step = Mathf.Max(1, inner.Length / 8);
        for (int k = 0; k < inner.Length; k += step) {
            var p = inner[k]; var d = new Vector2(.06f, 0); var e = new Vector2(0, .06f);
            b.Wall("pole", p - d - e, p + d - e, -.3f, y0, 0, Color.white); b.Wall("pole", p + d - e, p + d + e, -.3f, y0, 0, Color.white);
            b.Wall("pole", p + d + e, p - d + e, -.3f, y0, 0, Color.white); b.Wall("pole", p - d + e, p - d - e, -.3f, y0, 0, Color.white);
        }
    }

    static float MinSpan(Vector2[] r) {
        // width across the smallest side of the oriented bounding box along the longest edge
        int bi = 0; float bl = 0; for (int k = 0; k < r.Length; k++) { float l = (r[(k + 1) % r.Length] - r[k]).sqrMagnitude; if (l > bl) { bl = l; bi = k; } }
        var ax = (r[(bi + 1) % r.Length] - r[bi]).normalized; var ay = new Vector2(-ax.y, ax.x);
        float lo = float.MaxValue, hi = float.MinValue; foreach (var p in r) { float v = Vector2.Dot(p, ay); lo = Mathf.Min(lo, v); hi = Mathf.Max(hi, v); }
        return hi - lo;
    }

    static void Windows(MeshBuf win, Style st, Vector2 p0, Vector2 p1, float y0, float eave, uint h) {
        float l = Vector2.Distance(p0, p1); if (l < st.spacing * .9f) return;
        var d = (p1 - p0) / l; var outN = new Vector2(d.y, -d.x) * .04f; // right of p0->p1 is outside
        float wallH = eave - y0; int floors = Mathf.Max(1, Mathf.RoundToInt(wallH / 3.2f)); float fh = wallH / floors;
        if (wallH < 2.6f) return;
        int count = Mathf.FloorToInt(l / st.spacing); float start = (l - count * st.spacing) * .5f + st.spacing * .5f;
        for (int f = 0; f < floors; f++) {
            float fy = y0 + f * fh;
            bool shop = f == 0 && st.shops && y0 <= 0;
            if (st.ribbon && !shop) {
                // continuous glass band: one quad, one window cell per spacing
                float yb = fy + st.sill, yt = Mathf.Min(fy + fh - .25f, yb + st.wh);
                Vector2 a = p0 + d * .3f + outN, b = p1 - d * .3f + outN; int cells = Mathf.Max(1, Mathf.RoundToInt((l - .6f) / st.spacing));
                var col = new Color32((byte)(Geo.Rand(h, f) * 255), (byte)(Geo.Rand(h, f + 50) * 255), (byte)(Geo.Rand(h, 99) * 255), 255);
                win.Quad("wintower", new(a.x, yb, a.y), new(a.x, yt, a.y), new(b.x, yt, b.y), new(b.x, yb, b.y), new(0, 0), new(0, 1), new(cells, 1), new(cells, 0), col);
                continue;
            }
            float sp = shop ? Mathf.Max(st.spacing, 4.2f) : st.spacing; int cnt = shop ? Mathf.FloorToInt(l / sp) : count; float s0 = shop ? (l - cnt * sp) * .5f + sp * .5f : start;
            float ww = shop ? 3.0f : st.ww, wh = shop ? 2.5f : Mathf.Min(st.wh, fh - st.sill - .3f), sill = shop ? .35f : st.sill;
            if (wh < .6f) continue;
            for (int k = 0; k < cnt; k++) {
                if (!shop && f == 0 && st.shops == false && Geo.Rand(h, k * 31 + f) < .08f) continue; // the odd blank bay
                var m = p0 + d * (s0 + k * sp) + outN; var a = m - d * ww * .5f; var b = m + d * ww * .5f;
                float yb = fy + sill, yt = yb + wh;
                // r stays under .4 (no roller blinds) and g small (narrow curtains) so daytime glass reads dark, as real windows do
                var col = new Color32((byte)(Geo.Rand(h, k * 13 + f * 101) * 100), (byte)(Geo.Rand(h, k * 17 + f * 7 + 3) * 80), (byte)(Geo.Rand(h, 99) * 255), 255);
                // painted frame, a little larger and just behind the glass
                var fo = outN * .5f; float fb = shop ? .12f : .09f; Vector2 fa = a - d * fb + fo - outN, fbb = b + d * fb + fo - outN;
                win.Quad(shop ? "frameshop" : "frame", new(fa.x, yb - fb, fa.y), new(fa.x, yt + fb, fa.y), new(fbb.x, yt + fb, fbb.y), new(fbb.x, yb - fb, fbb.y), Vector2.zero, Vector2.up, Vector2.one, Vector2.right, Color.white);
                win.Quad(shop ? "winshop" : "win", new(a.x, yb, a.y), new(a.x, yt, a.y), new(b.x, yt, b.y), new(b.x, yb, b.y), new(0, 0), new(0, 1), new(1, 1), new(1, 0), col);
            }
        }
    }

    static void TrimBand(MeshBuf b, Vector2 p0, Vector2 p1, float y) {
        var o = new Vector2((p1 - p0).y, -(p1 - p0).x).normalized * .05f; // a thin stone band between the stone and wooden floors
        b.Wall("trim", p0 + o, p1 + o, y - .15f, y + .12f, 0, Color.white);
        b.Quad("trim", new(p0.x + o.x, y + .12f, p0.y + o.y), new(p0.x, y + .12f, p0.y), new(p1.x, y + .12f, p1.y), new(p1.x + o.x, y + .12f, p1.y + o.y), p0, p0, p1, p1, Color.white);
    }

    static void Parapet(MeshBuf b, Vector2[] outer, float y, Style st) {
        var inner = Geo.Inset(outer, .35f); if (inner == null) return;
        for (int k = 0; k < outer.Length; k++) {
            Vector2 o0 = outer[k], o1 = outer[(k + 1) % outer.Length], i0 = inner[k], i1 = inner[(k + 1) % inner.Length];
            b.Wall(st.wall, o0, o1, y, y + .6f, 0, st.tint);
            b.Wall(st.wall, i1, i0, y, y + .6f, 0, st.tint);
            b.Quad(st.wall, new(o0.x, y + .6f, o0.y), new(i0.x, y + .6f, i0.y), new(i1.x, y + .6f, i1.y), new(o1.x, y + .6f, o1.y), o0, i0, i1, o1, st.tint);
        }
    }

    /// Gabled or hipped roof for near-rectangles, otherwise a sloped skirt to a flat top. False if neither fits.
    static bool PitchedRoof(MeshBuf b, Vector2[] r, float eave, float rh, Style st, uint h) {
        string mat = st.roof == "roofflat" ? "tilesgrey" : st.roof;
        if (r.Length == 4) {
            Vector2 e0 = r[1] - r[0], e1 = r[2] - r[1];
            if (Mathf.Abs(Vector2.Dot(e0.normalized, e1.normalized)) < .2f) {
                int s = e0.sqrMagnitude >= e1.sqrMagnitude ? 0 : 1; // long side starts at r[s]
                Vector2 a = r[s], bb = r[(s + 1) % 4], c = r[(s + 2) % 4], d = r[(s + 3) % 4];
                Vector2 m0 = (d + a) * .5f, m1 = (bb + c) * .5f; float shortL = Vector2.Distance(a, d);
                bool hip = st.wall is not ("planks" or "planks2") || Geo.Rand(h, 9) < .3f;
                if (hip) { var dir = (m1 - m0).normalized; float pull = Mathf.Min(shortL * .5f, Vector2.Distance(m0, m1) * .45f); m0 += dir * pull; m1 -= dir * pull; }
                float ry = eave + rh; float rot = -Mathf.Atan2((bb - a).y, (bb - a).x);
                Vector3 A = new(a.x, eave, a.y), B = new(bb.x, eave, bb.y), C = new(c.x, eave, c.y), D = new(d.x, eave, d.y), M0 = new(m0.x, ry, m0.y), M1 = new(m1.x, ry, m1.y);
                b.Mesh(mat, new[] { A, B, C, D, M0, M1 }, new[] { 0, 4, 5, 0, 5, 1, 2, 5, 4, 2, 4, 3 }, Color.white, rot); // two long slopes
                if (hip) b.Mesh(mat, new[] { A, B, C, D, M0, M1 }, new[] { 3, 4, 0, 1, 5, 2 }, Color.white, rot);
                else {
                    b.Mesh(st.upper ?? st.wall, new[] { A, B, C, D, M0, M1 }, new[] { 3, 4, 0, 1, 5, 2 }, st.tint, 0); // gable ends in wall material
                }
                return true;
            }
        }
        float inset = Mathf.Min(2.4f, rh / .9f);
        Vector2[] inn = null;
        for (int tries = 0; tries < 3 && inn == null; tries++) { inn = Geo.Inset(r, inset); if (inn == null) inset *= .55f; }
        if (inn == null || inset < .6f) return false;
        float yTop = eave + Mathf.Min(rh, inset * 1.1f);
        float u = 0;
        for (int k = 0; k < r.Length; k++) {
            Vector2 o0 = r[k], o1 = r[(k + 1) % r.Length], i0 = inn[k], i1 = inn[(k + 1) % r.Length];
            float l = Vector2.Distance(o0, o1), sl = Mathf.Sqrt(inset * inset + (yTop - eave) * (yTop - eave));
            b.Quad(mat, new(o0.x, eave, o0.y), new(i0.x, yTop, i0.y), new(i1.x, yTop, i1.y), new(o1.x, eave, o1.y), new(u, 0), new(u, sl), new(u + l, sl), new(u + l, 0), Color.white);
            u += l;
        }
        b.Flat(st.roof == "copper" ? "copper" : "roofflat", new List<Vector2[]> { inn }, yTop, Color.white);
        return true;
    }

    // ================================================================ signs
    /// Street lamps along the drivable streets (worker thread): staggered on wide two-way streets, on the right of
    /// one-way and narrow ones, never on a building, another road or the water, and not in the junctions.
    static List<(Vector3 foot, Vector2 toRoad, float height)> LampSpots(GbgTile t, Vector2 org, List<(Vector2[] pts, float[] hs, float w, string kind, bool oneway)> lines) {
        var occ = new byte[512 * 512]; var xs = new List<float>();
        void Ring(Vector2[] r) { // scanline fill of one footprint, rows of 1 m cells
            float z0 = float.MaxValue, z1 = float.MinValue; foreach (var p in r) { z0 = Mathf.Min(z0, p.y); z1 = Mathf.Max(z1, p.y); }
            for (int row = Mathf.Max(0, Mathf.FloorToInt(z0 - org.y)); row <= Mathf.Min(511, Mathf.CeilToInt(z1 - org.y)); row++) {
                float y = org.y + row + .5f; xs.Clear();
                for (int k = 0, m = r.Length - 1; k < r.Length; m = k++) { Vector2 a = r[m], c = r[k]; if ((a.y > y) != (c.y > y)) xs.Add(a.x + (y - a.y) * (c.x - a.x) / (c.y - a.y)); }
                xs.Sort();
                for (int k = 0; k + 1 < xs.Count; k += 2) for (int c = Mathf.Max(0, Mathf.CeilToInt(xs[k] - org.x - .5f)); c <= Mathf.Min(511, Mathf.FloorToInt(xs[k + 1] - org.x - .5f)); c++) occ[row * 512 + c] = 1;
            }
        }
        foreach (var b in t.buildings) if (b.rings.Count > 0 && b.rings[0].Length >= 3 && b.type is not ("part" or "roof" or "carport")) Ring(b.rings[0]);
        // the carriageways and tracks themselves, as discs every metre and a half
        void Line(Vector2[] pts, float half) {
            for (int k = 0; k + 1 < pts.Length; k++) {
                float l = Vector2.Distance(pts[k], pts[k + 1]); int n = Mathf.Max(1, Mathf.CeilToInt(l / 1.5f));
                for (int q = 0; q <= n; q++) {
                    var p = Vector2.Lerp(pts[k], pts[k + 1], q / (float)n) - org; int r = Mathf.CeilToInt(half);
                    for (int dz = -r; dz <= r; dz++) for (int dx = -r; dx <= r; dx++) {
                        int cx = Mathf.FloorToInt(p.x) + dx, cz = Mathf.FloorToInt(p.y) + dz;
                        if (cx < 0 || cz < 0 || cx > 511 || cz > 511 || (cx + .5f - p.x) * (cx + .5f - p.x) + (cz + .5f - p.y) * (cz + .5f - p.y) > half * half) continue;
                        occ[cz * 512 + cx] = 1;
                    }
                }
            }
        }
        foreach (var r in t.roads) if (r.Kind is not ("footway" or "path" or "steps" or "cycleway" or "track" or "pedestrian") && (r.flags & GbgTile.FTunnel) == 0) Line(r.pts, r.width * .5f + .2f);
        foreach (var r in t.rails) if ((r.flags & GbgTile.FTunnel) == 0) Line(r.pts, 1.6f);
        bool Free(Vector2 p) { int x = Mathf.FloorToInt(p.x - org.x), z = Mathf.FloorToInt(p.y - org.y); return x >= 0 && z >= 0 && x < 512 && z < 512 && occ[z * 512 + x] == 0; }
        var res = new List<(Vector3, Vector2, float)>(); var taken = new HashSet<(int, int)>();
        foreach (var (pts, hs, w, kind, oneway) in lines) {
            bool main = kind is "motorway" or "trunk" or "primary", ped = kind == "pedestrian";
            float gap = main ? 38 : ped ? 22 : 32, height = main ? 9 : ped ? 4.5f : 7;
            float total = 0; var arc = new float[pts.Length]; for (int k = 1; k < pts.Length; k++) arc[k] = total += Vector2.Distance(pts[k - 1], pts[k]);
            if (total < 24) continue;
            int n = 0;
            for (float s = 12 + Geo.Rand(Geo.Hash(pts[0].x, pts[0].y), 3) * gap * .5f; s < total - 10; s += gap, n++) {
                int k = 1; while (k < pts.Length - 1 && arc[k] < s) k++;
                float f = Mathf.InverseLerp(arc[k - 1], arc[k], s); var p = Vector2.Lerp(pts[k - 1], pts[k], f); var d = (pts[k] - pts[k - 1]).normalized;
                var right = new Vector2(d.y, -d.x); float side = oneway || w < 7.5f || ped ? 1 : (n % 2 == 0 ? 1 : -1);
                var foot = p + right * side * (ped ? Mathf.Max(w * .5f - 1.2f, 1) : w * .5f + .9f);
                if (!Free(foot) || !Free(foot + right * side * .5f) || !Free(foot - d * .4f) || !Free(foot + d * .4f)) continue;
                if (t.Height(foot.x, foot.y) < .15f) continue; // over the water
                var key = (Mathf.FloorToInt(foot.x / 10), Mathf.FloorToInt(foot.y / 10)); if (!taken.Add(key)) continue;
                float y = Mathf.Max(t.LandHeight(foot.x, foot.y), Mathf.Lerp(hs[k - 1], hs[k], f) - .2f);
                res.Add((new Vector3(foot.x, y, foot.y), -right * side, height));
            }
        }
        return res;
    }

    /// A grey pole with an arm out over the street and a lamp head; returns where the light hangs.
    static Vector3 StreetLamp(MeshBuf b, Vector3 foot, Vector2 toRoad, float h) {
        float arm = h > 5 ? 1.6f : .35f; var to = new Vector3(toRoad.x, 0, toRoad.y);
        Box(b, "pole", foot + Vector3.up * (h * .5f), new Vector3(.16f, h, .16f), toRoad);
        Box(b, "pole", foot + Vector3.up * (h - .1f) + to * (arm * .5f), new Vector3(.09f, .09f, arm), toRoad);
        var head = foot + Vector3.up * (h - .2f) + to * arm;
        Box(b, "pole", head + Vector3.up * .06f, new Vector3(.34f, .1f, .62f), toRoad);
        Box(b, "streetlamp", head - Vector3.up * .02f, new Vector3(.28f, .05f, .52f), toRoad);
        return head - Vector3.up * .3f;
    }

    /// The carriageways of a tile (not footways, tunnels or bridges) on a 16 m grid, to keep things that stand by
    /// the road (signs, trees) off it.
    class RoadGrid {
        readonly Dictionary<(int, int), List<(Vector2 a, Vector2 b, float half, GbgTile.Road r)>> cells = new();
        public RoadGrid(GbgTile t, bool bridges = false) {
            foreach (var r in t.roads) {
                if (r.Kind is "footway" or "path" or "steps" or "cycleway" or "track" or "pedestrian" || (r.flags & GbgTile.FTunnel) != 0) continue;
                if (!bridges && (r.flags & GbgTile.FBridge) != 0) continue;
                for (int k = 0; k + 1 < r.pts.Length; k++) {
                    Vector2 a = r.pts[k], c = r.pts[k + 1]; float h = r.width * .5f;
                    int x0 = Mathf.FloorToInt((Mathf.Min(a.x, c.x) - h) / 16), x1 = Mathf.FloorToInt((Mathf.Max(a.x, c.x) + h) / 16);
                    int z0 = Mathf.FloorToInt((Mathf.Min(a.y, c.y) - h) / 16), z1 = Mathf.FloorToInt((Mathf.Max(a.y, c.y) + h) / 16);
                    for (int x = x0; x <= x1; x++) for (int z = z0; z <= z1; z++) { if (!cells.TryGetValue((x, z), out var l)) cells[(x, z)] = l = new(); l.Add((a, c, h, r)); }
                }
            }
        }
        /// Whether p is on a carriageway or within 'pad' metres of one.
        public bool On(Vector2 p, float pad) {
            if (!cells.TryGetValue((Mathf.FloorToInt(p.x / 16), Mathf.FloorToInt(p.y / 16)), out var l)) return false;
            foreach (var (a, c, h, _) in l) if (Geo.SegDist(p, a, c) < h + pad) return true;
            return false;
        }
        /// The road (other than 'not') whose carriageway p is on, or null.
        public GbgTile.Road Under(Vector2 p, GbgTile.Road not) {
            if (!cells.TryGetValue((Mathf.FloorToInt(p.x / 16), Mathf.FloorToInt(p.y / 16)), out var l)) return null;
            foreach (var (a, c, h, r) in l) if (r != not && Geo.SegDist(p, a, c) < h) return r;
            return null;
        }
    }

    static void StreetSigns(MeshBuf b, GbgTile t) {
        var grid = new RoadGrid(t);
        // vertices shared by roads with different names are junctions
        var at = new Dictionary<(int, int), HashSet<string>>();
        (int, int) Key(Vector2 p) => (Mathf.RoundToInt(p.x * 2), Mathf.RoundToInt(p.y * 2));
        bool Car(GbgTile.Road r) => r.Kind is not ("footway" or "path" or "steps" or "cycleway" or "track") && (r.flags & GbgTile.FTunnel) == 0;
        foreach (var r in t.roads) if (Car(r)) foreach (var p in r.pts) { var k = Key(p); if (!at.TryGetValue(k, out var s)) at[k] = s = new(); s.Add(r.name ?? ""); }
        var placed = new List<(Vector2 p, string name)>();
        foreach (var r in t.roads) {
            if (r.name == null || !Car(r) || r.Kind == "service") continue;
            for (int end = 0; end < 2; end++) {
                int i0 = end == 0 ? 0 : r.pts.Length - 1, i1 = end == 0 ? 1 : r.pts.Length - 2;
                if (!at.TryGetValue(Key(r.pts[i0]), out var names) || names.Count < 2) continue;
                var p = r.pts[i0]; bool near = false;
                foreach (var q in placed) if (q.name == r.name && (q.p - p).sqrMagnitude < 60 * 60) { near = true; break; }
                if (near) continue;
                var into = (r.pts[i1] - p); if (into.magnitude < 6) continue; into.Normalize();
                var right = new Vector2(into.y, -into.x);
                // the plate spans across the corner, so the post stands far enough back that neither the plate
                // nor the post is over this road or the one it meets
                float half = (TextWidth(r.name, .17f) + .3f) * .5f, back = r.width * .5f + .5f + half;
                Vector2 pos = default; bool ok = false;
                foreach (float along in new[] { 4f, 6f, 8f, 10f, 13f, 16f }) {
                    if (along > (r.pts[i1] - p).magnitude) break;
                    pos = p + into * along + right * back;
                    if (!grid.On(pos, .4f) && !grid.On(pos + right * half, .3f) && !grid.On(pos - right * half, .3f)) { ok = true; break; }
                }
                if (!ok) continue;
                b.yOff = Gl(pos); Sign(b, pos, into, r.name, 2.55f, "signblue", new Color32(255, 255, 255, 255), .17f); b.yOff = 0;
                placed.Add((p, r.name));
            }
        }
    }

    static void StopPole(MeshBuf b, GbgTile.Stop s, GbgTile t) {
        // stand beside the nearest track or road, on the right of its direction
        float best = 1e9f; Vector2 dir = Vector2.right; float w = 3;
        void Look(Vector2[] pts, float width) { for (int k = 0; k + 1 < pts.Length; k++) { float dd = Geo.SegDist(s.p, pts[k], pts[k + 1]); if (dd < best) { best = dd; dir = (pts[k + 1] - pts[k]).normalized; w = width; } } }
        if (s.Kind == "tram") foreach (var r in t.rails) Look(r.pts, 2.6f); else foreach (var r in t.roads) if (r.Kind is not ("footway" or "path" or "cycleway" or "steps")) Look(r.pts, r.width);
        if (best > 25) dir = Vector2.right;
        var right = new Vector2(dir.y, -dir.x); var pos = s.p + right * (w * .5f + 1.6f + BayRoom(s.p, right)); b.yOff = Gl(pos);
        string label = s.name ?? (s.Kind == "tram" ? "Spårvagn" : "Hållplats");
        Sign(b, pos, right, label, 2.35f, s.Kind == "tram" ? "signstop" : "signstop", new Color32(255, 255, 255, 255), .2f);
        // kind plate on top: a square with T (tram) or B (bus)
        var up = new Vector3(pos.x, 3.05f, pos.y);
        string letter = s.Kind switch { "tram" => "T", "bus" => "B", "ferry" => "F", "rail" => "J", _ => "H" };
        Box(b, "signyellow", up, new Vector3(.42f, .42f, .04f), dir);
        Text(b, up, dir, letter, .3f, new Color32(20, 40, 70, 255), true);
        b.yOff = 0;
    }

    /// Post with a plate along 'facing' (the plate's text reads when looking along -facing... both sides are lettered).
    static void Sign(MeshBuf b, Vector2 pos, Vector2 facing, string text, float plateY, string plateMat, Color32 ink, float letter) {
        Box(b, "pole", new Vector3(pos.x, plateY * .5f + .2f, pos.y), new Vector3(.07f, plateY + .4f, .07f), facing);
        float w = TextWidth(text, letter) + .3f;
        var c = new Vector3(pos.x, plateY, pos.y);
        // plate runs perpendicular to facing so it reads from the street it names
        var along = new Vector2(-facing.y, facing.x);
        Box(b, plateMat, c, new Vector3(w, letter * 1.9f, .04f), along);
        Text(b, c, along, text, letter, ink, true);
    }

    public static void Box(MeshBuf b, string mat, Vector3 c, Vector3 size, Vector2 normal2) => Box(b, mat, c, size, normal2, Color.white);
    public static void Box(MeshBuf b, string mat, Vector3 c, Vector3 size, Vector2 normal2, Color32 col) {
        var nz = new Vector3(normal2.x, 0, normal2.y).normalized; var nx = Vector3.Cross(Vector3.up, nz); var ny = Vector3.up;
        Vector3 hx = nx * size.x * .5f, hy = ny * size.y * .5f, hz = nz * size.z * .5f;
        void F(Vector3 n, Vector3 u, Vector3 v, float su, float sv) { // face with normal n, spanned by u (right) and v (up) as seen from outside
            var o = c + n; b.Quad(mat, o - u - v, o - u + v, o + u + v, o + u - v, new(0, 0), new(0, sv), new(su, sv), new(su, 0), col);
        }
        F(hz, -hx, hy, size.x, size.y); F(-hz, hx, hy, size.x, size.y); F(hx, hz, hy, size.z, size.y); F(-hx, -hz, hy, size.z, size.y);
        F(hy, hx, hz, size.x, size.z); F(-hy, hx, -hz, size.x, size.z);
    }

    public static float TextWidth(string s, float letter) {
        var f = Mats.Font; float sc = letter / (Mats.FontSize * .72f), w = 0;
        foreach (var ch in s) if (Mats.Glyph(ch, out var ci)) w += ci.advance * sc;
        return w;
    }

    /// Letters on both faces of a plate centred at c whose face normal is n2 (horizontal).
    public static void Text(MeshBuf b, Vector3 c, Vector2 n2, string s, float letter, Color32 ink, bool bothSides) {
        var f = Mats.Font; float sc = letter / (Mats.FontSize * .72f); float w = TextWidth(s, letter);
        for (int side = 0; side < (bothSides ? 2 : 1); side++) {
            var n = new Vector3(n2.x, 0, n2.y).normalized * (side == 0 ? 1 : -1);
            var right = Vector3.Cross(Vector3.up, -n); // viewer looking at this face along -n
            var o = c + n * .025f - right * w * .5f - Vector3.up * letter * .5f;
            float x = 0;
            foreach (var ch in s) {
                if (!Mats.Glyph(ch, out var ci)) continue;
                Vector3 bl = o + right * ((x + ci.minX) * sc) + Vector3.up * (ci.minY * sc), tl = o + right * ((x + ci.minX) * sc) + Vector3.up * (ci.maxY * sc);
                Vector3 tr = o + right * ((x + ci.maxX) * sc) + Vector3.up * (ci.maxY * sc), br = o + right * ((x + ci.maxX) * sc) + Vector3.up * (ci.minY * sc);
                b.Quad("text", bl, tl, tr, br, ci.uvBottomLeft, ci.uvTopLeft, ci.uvTopRight, ci.uvBottomRight, ink);
                x += ci.advance;
            }
        }
    }
}
