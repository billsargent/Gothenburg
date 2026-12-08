using System.Collections.Generic;
using System.IO;
using UnityEngine;

/// Trams, buses and ferries running the OSM route shapes on a synthetic timetable (fixed headway per mode,
/// a cruise speed with acceleration, a dwell at each stop). The whole network is simulated by clock time;
/// only vehicles near the player get a GameObject. GTFS from Trafiklab replaces the timetable later.
public class Transit : MonoBehaviour {
    [System.Serializable] class RouteFile { public RouteData[] routes; }
    [System.Serializable] class StopData { public string name; public float d; }
    [System.Serializable] class RouteData { public string mode, @ref, name, colour, to; public int interval; public float[] x, z; public int[] bridge; public float length; public StopData[] stops; }

    public class Route {
        public string mode, line, name, dest; public Vector2[] pts; public float[] cum; public bool[] bridge;
        public string[] stopNames; public float[] stopD, arrive, depart; public float trip, headway, phase;
        public Rect bounds; public int sections; public float sectionLen;
    }

    public static Transit I;
    public readonly List<Route> routes = new();
    public float visibleRadius = 650;
    public double clock = 15 * 3600; // seconds since midnight; the lighting is set for 15:00
    public float timeScale = 1;

    class Vehicle { public Route r; public int k; public GameObject root; public Transform[] parts; public bool seen; }
    readonly Dictionary<(Route, int), Vehicle> live = new();
    readonly Stack<Vehicle> spare = new();

    void Awake() { I = this; }

    void Start() {
        var path = Path.Combine(Application.streamingAssetsPath, "gbg", "routes.json");
        if (!File.Exists(path)) { Debug.LogWarning("no routes.json: run tools/gbg-pipeline/routes.py"); return; }
        var f = JsonUtility.FromJson<RouteFile>(File.ReadAllText(path));
        foreach (var d in f.routes) {
            if (d.mode == "ferry" || d.x.Length < 2) continue; // ferries need boats and water paths: later
            var r = new Route { mode = d.mode, line = d.@ref, name = d.name, pts = new Vector2[d.x.Length], bridge = new bool[d.x.Length] };
            float x0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, z1 = float.MinValue;
            for (int k = 0; k < d.x.Length; k++) {
                r.pts[k] = new Vector2(d.x[k], d.z[k]); r.bridge[k] = d.bridge != null && k < d.bridge.Length && d.bridge[k] != 0;
                x0 = Mathf.Min(x0, d.x[k]); z0 = Mathf.Min(z0, d.z[k]); x1 = Mathf.Max(x1, d.x[k]); z1 = Mathf.Max(z1, d.z[k]);
            }
            r.bounds = Rect.MinMaxRect(x0, z0, x1, z1);
            r.cum = new float[r.pts.Length]; for (int k = 1; k < r.pts.Length; k++) r.cum[k] = r.cum[k - 1] + Vector2.Distance(r.pts[k - 1], r.pts[k]);
            bool tram = r.mode == "tram";
            float v = tram ? 11f : 12.5f, acc = tram ? 1.0f : 1.1f, dwell = tram ? 30 : 20;
            int n = d.stops.Length; r.stopNames = new string[n]; r.stopD = new float[n]; r.arrive = new float[n]; r.depart = new float[n];
            float t = 0;
            for (int s = 0; s < n; s++) {
                r.stopNames[s] = d.stops[s].name; r.stopD[s] = Mathf.Min(d.stops[s].d, r.cum[^1]);
                if (s > 0) t += Leg(r.stopD[s] - r.stopD[s - 1], v, acc);
                r.arrive[s] = t; t += s == 0 || s == n - 1 ? 0 : dwell; r.depart[s] = t;
            }
            r.trip = t; r.headway = Headway(d);
            r.dest = System.Array.FindLast(r.stopNames, x => !string.IsNullOrEmpty(x)) ?? d.to ?? "";
            r.phase = Geo.Rand(Geo.Hash(r.pts[0].x + r.line.GetHashCode() % 997, r.pts[0].y), 3) * r.headway;
            r.sections = tram ? 3 : 1; r.sectionLen = tram ? 10.2f : 12f;
            routes.Add(r);
        }
        // which routes call at each stop name, for the departure boards
        foreach (var r in routes) for (int s = 0; s < r.stopNames.Length - 1; s++) {
            var nm = r.stopNames[s]; if (string.IsNullOrEmpty(nm)) continue;
            if (!calls.TryGetValue(nm, out var l)) calls[nm] = l = new();
            l.Add((r, s));
        }
        Debug.Log($"Transit: {routes.Count} routes, {calls.Count} named stops");
    }

    /// Seconds between departures. OSM gives an interval for a few lines; otherwise it goes by the kind of line,
    /// roughly as Västtrafik runs them in the daytime: trams and city buses every 10 minutes, express (X) buses every 15,
    /// regional buses (three digits) every 30.
    static float Headway(RouteData d) {
        if (d.interval > 0) return Mathf.Clamp(d.interval * 60, 300, 3600);
        if (d.mode == "tram") return 600;
        var rf = (d.@ref ?? "").Trim();
        if (rf.StartsWith("X")) return 900;
        if (int.TryParse(rf, out int n)) return n < 100 ? 600 : n < 1000 ? 1800 : 1200;
        return 1200;
    }

    readonly Dictionary<string, List<(Route r, int s)>> calls = new();
    public bool HasStop(string name) => name != null && calls.ContainsKey(name);

    /// Next departures from a stop: line, destination and minutes, soonest first (one per line and direction).
    public List<(string line, string to, string mode, int min)> Departures(string stop, int max = 8) {
        var best = new Dictionary<(string, string), (string mode, double t)>();
        if (stop != null && calls.TryGetValue(stop, out var l))
            foreach (var (r, s) in l) {
                double k = System.Math.Ceiling((clock - r.phase - r.depart[s]) / r.headway);
                double t = r.phase + k * r.headway + r.depart[s];
                var key = (r.line, r.dest);
                if (!best.TryGetValue(key, out var b) || t < b.t) best[key] = (r.mode, t);
            }
        var o = new List<(string, string, string, int)>();
        foreach (var kv in best) o.Add((kv.Key.Item1, kv.Key.Item2, kv.Value.mode, (int)((kv.Value.t - clock) / 60)));
        o.Sort((a, b) => a.Item4 != b.Item4 ? a.Item4.CompareTo(b.Item4) : string.CompareOrdinal(a.Item1, b.Item1));
        if (o.Count > max) o.RemoveRange(max, o.Count - max);
        return o;
    }

    /// Time to cover a leg of length L from stop to stop with cruise speed v and acceleration a.
    static float Leg(float L, float v, float a) { float da = v * v / a; return L >= da ? L / v + v / a : 2 * Mathf.Sqrt(L / a); }
    /// Distance covered after t seconds of a leg of length L (trapezoid profile, symmetric).
    static float LegPos(float t, float L, float v, float a) {
        float T = Leg(L, v, a), da = v * v / a;
        if (L < da) { float th = T * .5f; return t < th ? .5f * a * t * t : L - .5f * a * (T - t) * (T - t); }
        float ta = v / a;
        if (t < ta) return .5f * a * t * t;
        if (t > T - ta) return L - .5f * a * (T - t) * (T - t);
        return .5f * v * ta + v * (t - ta);
    }

    /// Distance along the route at 'e' seconds after departure, and the index of the stop it is at (-1 if moving).
    public static (float d, int atStop) Where(Route r, float e) {
        bool tram = r.mode == "tram"; float v = tram ? 11f : 12.5f, acc = tram ? 1.0f : 1.1f;
        int n = r.stopD.Length;
        for (int s = 0; s < n; s++) {
            if (e <= r.depart[s]) {
                if (e >= r.arrive[s] || s == 0) return (r.stopD[s], s);
                float L = r.stopD[s] - r.stopD[s - 1];
                return (r.stopD[s - 1] + LegPos(e - r.depart[s - 1], L, v, acc), -1);
            }
        }
        return (r.stopD[n - 1], n - 1);
    }

    /// Point and ground height at distance d along the route; bridges run straight between their ends.
    public static Vector3 At(Route r, float d) {
        d = Mathf.Clamp(d, 0, r.cum[^1]);
        int lo = 0, hi = r.cum.Length - 1;
        while (hi - lo > 1) { int m = (lo + hi) / 2; if (r.cum[m] <= d) lo = m; else hi = m; }
        float seg = r.cum[hi] - r.cum[lo], t = seg > 0 ? (d - r.cum[lo]) / seg : 0;
        var p = Vector2.Lerp(r.pts[lo], r.pts[hi], t);
        float y;
        if (r.bridge[lo] && r.bridge[hi]) {
            int a = lo, b = hi; while (a > 0 && r.bridge[a - 1]) a--; while (b < r.bridge.Length - 1 && r.bridge[b + 1]) b++;
            float ya = Ground.Land(r.pts[a].x, r.pts[a].y), yb = Ground.Land(r.pts[b].x, r.pts[b].y), span = r.cum[b] - r.cum[a];
            y = Mathf.Max(Mathf.Lerp(ya, yb, span > 0 ? (d - r.cum[a]) / span : 0), Ground.Land(p.x, p.y)) + .12f;
        } else y = Ground.Land(p.x, p.y) + .12f;
        return new Vector3(p.x, y, p.y);
    }

    /// Departure time (clock seconds) of trip k of a route.
    public static double Departure(Route r, int k) => r.phase + k * (double)r.headway;

    void Update() {
        clock += Time.deltaTime * timeScale;
        var pl = GbgWorld.I != null && GbgWorld.I.player ? GbgWorld.I.player.transform.position : Vector3.zero;
        var c = new Vector2(pl.x, pl.z);
        foreach (var v in live.Values) v.seen = false;
        float rad = visibleRadius;
        foreach (var r in routes) {
            var near = new Rect(r.bounds.xMin - rad, r.bounds.yMin - rad, r.bounds.width + 2 * rad, r.bounds.height + 2 * rad);
            if (!near.Contains(c)) continue;
            int k0 = Mathf.CeilToInt((float)((clock - r.trip - r.phase) / r.headway)), k1 = Mathf.FloorToInt((float)((clock - r.phase) / r.headway));
            for (int k = k0; k <= k1; k++) {
                float e = (float)(clock - Departure(r, k));
                var (d, _) = Where(r, e);
                var head = At(r, d);
                bool mine = Riding != null && Riding.r == r && Riding.k == k; // the ride keeps going wherever it is
                if (!mine && (new Vector2(head.x, head.z) - c).sqrMagnitude > rad * rad) continue;
                if (!mine && !GbgWorld.I.IsLoaded(head)) continue;
                if (!live.TryGetValue((r, k), out var veh)) live[(r, k)] = veh = Take(r, k);
                veh.seen = true; Place(veh, d);
            }
        }
        var gone = new List<(Route, int)>();
        foreach (var kv in live) if (!kv.Value.seen && kv.Value != Riding) gone.Add(kv.Key);
        foreach (var key in gone) { var v = live[key]; live.Remove(key); v.root.SetActive(false); Destroy(v.root); }
        if (Riding != null && !Riding.seen) Leave();
        UpdateRide();
    }

    Vehicle Take(Route r, int k) {
        var v = new Vehicle { r = r, k = k, root = new GameObject($"{r.mode} {r.line} #{k}") };
        v.root.transform.SetParent(transform, false);
        v.parts = new Transform[r.sections];
        for (int s = 0; s < r.sections; s++) {
            bool front = s == 0, back = s == r.sections - 1; int si = s;
            string key = r.mode == "tram" ? $"tram {r.line} {(front ? "f" : "")}{(back ? "b" : "")}" : $"bus {r.line}";
            var go = r.mode == "tram" ? VehicleMeshes.Spawn(key, b => VehicleMeshes.TramSection(b, front, back, r.line), v.root.transform)
                                      : VehicleMeshes.Spawn(key, b => VehicleMeshes.Bus(b, r.line), v.root.transform);
            v.parts[s] = go.transform;
        }
        return v;
    }

    /// Track or road surface under a point: the terrain (pressed flat under tracks) or a bridge deck.
    static Vector3 Surface(Vector3 p) {
        if (Physics.Raycast(p + Vector3.up * 6, Vector3.down, out var hit, 14, 1 << TileBuilder.GroundLayer)) return new Vector3(p.x, hit.point.y + .05f, p.z);
        return p;
    }

    static void Place(Vehicle v, float d) {
        var r = v.r; float gap = .35f;
        for (int s = 0; s < v.parts.Length; s++) {
            float f = d - s * (r.sectionLen + gap), b = f - r.sectionLen;
            var pf = Surface(At(r, f)); var pb = Surface(At(r, b)); var pm = Surface(At(r, (f + b) * .5f));
            var dir = pf - pb; if (dir.sqrMagnitude < .01f) dir = Vector3.forward;
            var c = (pf + pb) * .5f; c.y = Mathf.Max(c.y, pm.y); // never let the middle dip into a crest
            v.parts[s].SetPositionAndRotation(c, Quaternion.LookRotation(dir.normalized, Vector3.up));
        }
    }

    // ---------------------------------------------------------------- riding
    Vehicle Riding; float rideYaw, ridePitch; int lastStop = -1;
    public bool IsRiding => Riding != null;
    public int LiveCount => live.Count;
    public string RideInfo { get; private set; } = "";
    public string Hint { get; private set; } = "";

    /// Nearest vehicle standing at a stop within reach of the player, or null.
    Vehicle Boardable(Vector3 p) {
        Vehicle best = null; float bd = 5;
        foreach (var v in live.Values) {
            var (_, at) = Where(v.r, (float)(clock - Departure(v.r, v.k)));
            if (at < 0 || at == v.r.stopD.Length - 1) continue;
            // distance to the vehicle's whole length, not just the middle of each section, so you can board at any door
            foreach (var part in v.parts) {
                var f = part.forward * (r(v).sectionLen * .5f); var a = part.position - f; var b = part.position + f;
                float dd = Geo.SegDist(new Vector2(p.x, p.z), new Vector2(a.x, a.z), new Vector2(b.x, b.z)) + Mathf.Abs(p.y - part.position.y) * .5f;
                if (dd < bd) { bd = dd; best = v; }
            }
        }
        return best;
    }

    static Route r(Vehicle v) => v.r;

    /// Vehicles shown now: where they are and the stop they stand at (-1 when moving). For tests and the map.
    public IEnumerable<(string mode, string line, string dest, Vector3 pos, int atStop)> Live() {
        foreach (var v in live.Values) { var (_, at) = Where(v.r, (float)(clock - Departure(v.r, v.k))); yield return (v.r.mode, v.r.line, v.r.dest, v.parts[0].position, at); }
    }
    /// Board the vehicle in reach, as E does. False when none is standing at a stop within reach.
    public bool TryBoard() {
        var w = GbgWorld.I; if (Riding != null || w == null) return false;
        var cand = Boardable(w.player.transform.position); if (cand == null) return false;
        Board(cand); return true;
    }
    public void GetOff() { if (Riding != null) Leave(); }
    public string RideStop => Riding == null ? null : Riding.r.stopNames[Mathf.Max(0, lastStop)];

    void UpdateRide() {
        var w = GbgWorld.I; if (w == null || !w.player) return;
        var kb = UnityEngine.InputSystem.Keyboard.current; bool e = kb != null && kb.eKey.wasPressedThisFrame;
        if (Riding == null) {
            if (Interiors.I != null && Interiors.I.Claims) { Hint = ""; return; } // E opens the door instead
            var cand = Boardable(w.player.transform.position);
            Hint = cand != null ? $"E: board {(cand.r.mode == "tram" ? "tram" : "bus")} {cand.r.line} towards {cand.r.dest}" : "";
            if (cand != null && e) Board(cand);
            return;
        }
        var r = Riding.r; var (d, at) = Where(r, (float)(clock - Departure(r, Riding.k)));
        int next = System.Array.FindIndex(r.stopD, sd => sd > d + .5f);
        RideInfo = $"{(r.mode == "tram" ? "Spårvagn" : "Buss")} {r.line} mot {r.dest}   " + (at >= 0 ? $"Hållplats: {r.stopNames[at]}" : next >= 0 ? $"Nästa: {r.stopNames[next]}" : "");
        Hint = at >= 0 ? "E: get off" : "";
        if (at >= 0 && at != lastStop) lastStop = at;
        w.player.transform.position = Riding.parts[0].position; // keeps tile streaming centred on the ride
        var cam = w.cam.transform;
        var mouse = UnityEngine.InputSystem.Mouse.current;
        if (mouse != null && Cursor.lockState == CursorLockMode.Locked) { var dl = mouse.delta.ReadValue() * .08f; rideYaw += dl.x; ridePitch = Mathf.Clamp(ridePitch - dl.y, -70, 70); }
        cam.localPosition = new Vector3(-.82f, r.mode == "tram" ? 1.74f : 1.72f, r.mode == "tram" ? .35f : .5f); // seated by a window
        cam.localRotation = Quaternion.Euler(ridePitch, rideYaw, 0);
        if ((e && at >= 0) || at == r.stopD.Length - 1) Leave();
    }

    void Board(Vehicle v) {
        var w = GbgWorld.I; Riding = v; rideYaw = 0; ridePitch = 0; lastStop = -1;
        w.player.frozen = true; w.player.GetComponent<CharacterController>().enabled = false;
        w.cam.transform.SetParent(v.parts[0], false);
    }

    void Leave() {
        var w = GbgWorld.I; var v = Riding; Riding = null; RideInfo = ""; Hint = "";
        var part = v.parts[0]; var p = part.position + part.right * 2.6f;
        w.cam.transform.SetParent(w.player.transform, false); w.cam.transform.localPosition = new Vector3(0, 1.64f, 0); w.cam.transform.localRotation = Quaternion.identity;
        w.player.Teleport(GbgWorld.FindGround(p), part.eulerAngles.y);
        w.player.frozen = false;
    }
}
