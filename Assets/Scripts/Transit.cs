using System.Collections.Generic;
using System.IO;
using UnityEngine;

/// Trams, buses and ferries running the OSM route shapes on a synthetic timetable (fixed headway per mode,
/// a cruise speed with acceleration, a dwell at each stop). The whole network is simulated by clock time;
/// only vehicles near the player get a GameObject. GTFS from Trafiklab replaces the timetable later.
public partial class Transit : MonoBehaviour {
    [System.Serializable] class RouteFile { public RouteData[] routes; }
    [System.Serializable] class StopData { public string name; public float d, bay; }
    [System.Serializable] class RouteData { public string mode, @ref, name, colour, to; public int interval; public float[] x, z; public int[] bridge; public float[] off; public float length; public StopData[] stops; }

    public class Route {
        public string mode, line, name, dest; public Vector2[] pts; public float[] cum; public bool[] bridge, tunnel;
        public string[] stopNames; public float[] stopD, stopBay, arrive, depart, off; public float trip, headway, phase;
        public Rect bounds; public int sections; public float sectionLen;
        public float vmax, acc; public bool train; // cruise speed (m/s) and acceleration (m/s²)
    }

    public static Transit I;
    public readonly List<Route> routes = new();
    public float visibleRadius = 650;
    public double clock = 15 * 3600; // seconds since midnight; the lighting is set for 15:00
    public float timeScale = 1;

    /// A shown vehicle. d is where it really is and spd its speed: it follows the timetable's distance, but
    /// accelerates and brakes, holds at red lights (Traffic.StopAhead), keeps its distance behind the vehicle
    /// ahead, stands at each stop for a while even when late, and then catches up a little faster than it cruises.
    /// d is -1 before it is first placed.
    partial class Vehicle {
        public Route r; public int k; public GameObject root; public Transform[] parts; public bool seen;
        public float d = -1, stopAt = -1, spd, lastSched = -1;
        public int dwellStop = -1, doneStop = -1; public double dwellUntil;
        /// What d lost to rounding (a float steps 3 cm at 485 km, more than a slow train moves in a frame).
        public double frac;
    }
    /// The stop a shown vehicle stands at now, or -1: it is dwelling there, or the timetable says it is at the
    /// stop and it has got there.
    int AtStop(Vehicle v) {
        if (v.dwellStop >= 0) return v.dwellStop;
        var (ds, at) = Where(v.r, (float)(clock - Departure(v.r, v.k)));
        return at >= 0 && (v.d < 0 || v.d >= ds - 1f) ? at : -1;
    }
    readonly Dictionary<(Route, int), Vehicle> live = new();
    readonly Stack<Vehicle> spare = new();

    void Awake() { I = this; Load(); }

    void Load() {
        var path = Path.Combine(Application.streamingAssetsPath, "gbg", "routes.json");
        if (!File.Exists(path)) { Debug.LogWarning("no routes.json: run tools/gbg-pipeline/routes.py"); return; }
        var f = JsonUtility.FromJson<RouteFile>(File.ReadAllText(path));
        // busy stops (four lines or more) get a longer dwell
        var linesAt = new Dictionary<string, HashSet<string>>();
        foreach (var d in f.routes) if (d.stops != null) foreach (var st in d.stops) if (!string.IsNullOrEmpty(st.name)) {
            if (!linesAt.TryGetValue(st.name, out var set)) linesAt[st.name] = set = new(); set.Add(d.@ref);
        }
        foreach (var d in f.routes) {
            if (d.mode == "ferry" || d.x.Length < 2) continue; // ferries need boats and water paths: later
            var r = new Route { mode = d.mode, line = d.@ref, name = d.name, pts = new Vector2[d.x.Length], bridge = new bool[d.x.Length], tunnel = new bool[d.x.Length] };
            float x0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, z1 = float.MinValue;
            for (int k = 0; k < d.x.Length; k++) {
                r.pts[k] = new Vector2(d.x[k], d.z[k]); int fl = d.bridge != null && k < d.bridge.Length ? d.bridge[k] : 0; r.bridge[k] = fl == 1; r.tunnel[k] = fl == 2;
                x0 = Mathf.Min(x0, d.x[k]); z0 = Mathf.Min(z0, d.z[k]); x1 = Mathf.Max(x1, d.x[k]); z1 = Mathf.Max(z1, d.z[k]);
            }
            r.bounds = Rect.MinMaxRect(x0, z0, x1, z1);
            r.off = d.off != null && d.off.Length == d.x.Length ? d.off : new float[d.x.Length];
            r.cum = new float[r.pts.Length]; for (int k = 1; k < r.pts.Length; k++) r.cum[k] = r.cum[k - 1] + Vector2.Distance(r.pts[k - 1], r.pts[k]);
            bool tram = r.mode == "tram", train = r.train = r.mode == "train";
            // a regional train cruises at 144 km/h and stands a while at each station
            r.vmax = train ? 40f : tram ? 11f : 12.5f; r.acc = train ? .45f : tram ? 1.0f : 1.1f;
            float v = r.vmax, acc = r.acc, dwell = train ? 90 : tram ? 30 : 20;
            int n = d.stops.Length; r.stopNames = new string[n]; r.stopD = new float[n]; r.stopBay = new float[n]; r.arrive = new float[n]; r.depart = new float[n];
            float t = 0;
            for (int s = 0; s < n; s++) {
                r.stopNames[s] = d.stops[s].name; r.stopD[s] = Mathf.Min(d.stops[s].d, r.cum[^1]); r.stopBay[s] = d.stops[s].bay;
                // a train starts with all its cars on the track: the line begins at the buffer stop, and the cars behind
                // a front at the very start stood off its end, sloping down to whatever ground was there
                if (train && s == 0) r.stopD[0] = Mathf.Min(Mathf.Max(r.stopD[0], 5 * (VehicleMeshes.TrainL + .6f) + 5), r.cum[^1] * .5f);
                if (s > 0) t += Leg(r.stopD[s] - r.stopD[s - 1], v, acc);
                // at the first stop it stands a while before leaving, so people can get on; none at the last
                bool busy = d.stops[s].name != null && linesAt.TryGetValue(d.stops[s].name, out var ls) && ls.Count >= 4;
                r.arrive[s] = t; t += s == n - 1 ? 0 : s == 0 ? (train ? 300 : tram ? 40 : 60) : train ? dwell : busy ? (tram ? 40 : 35) : dwell; r.depart[s] = t;
            }
            // a train stands at its last station a few minutes while everyone gets off
            r.trip = t + (train ? 240 : 0); r.headway = Headway(d);
            r.dest = System.Array.FindLast(r.stopNames, x => !string.IsNullOrEmpty(x)) ?? d.to ?? "";
            r.phase = Geo.Rand(Geo.Hash(r.pts[0].x + r.line.GetHashCode() % 997, r.pts[0].y), 3) * r.headway;
            r.sections = train ? 5 : tram ? 3 : 1; r.sectionLen = train ? VehicleMeshes.TrainL : tram ? 10.2f : 12f;
            routes.Add(r);
        }
        // which routes call at each stop name, for the departure boards
        foreach (var r in routes) for (int s = 0; s < r.stopNames.Length - 1; s++) {
            var nm = r.stopNames[s]; if (string.IsNullOrEmpty(nm)) continue;
            if (!calls.TryGetValue(nm, out var l)) calls[nm] = l = new();
            l.Add((r, s));
        }
        // bus bays, one per stop and direction, for the tiles to pave
        foreach (var r in routes) for (int s = 0; s < r.stopD.Length; s++) {
            if (r.stopBay[s] <= 0) continue;
            var c = Centre(r, r.stopD[s]); var dir = (Centre(r, r.stopD[s] + 4) - Centre(r, r.stopD[s] - 4)).normalized;
            bool dup = false; foreach (var b in Bays) if ((b.p - c).sqrMagnitude < 15 * 15 && Vector2.Dot(b.dir, dir) > .5f) { dup = true; break; }
            if (dup) continue;
            var inner = new List<Vector2>(); var outer = new List<Vector2>(); var mid = new List<Vector2>();
            for (float x = BayIn; x <= BayOut + .01f; x += 3) {
                float dd = r.stopD[s] + x; var q = Centre(r, dd); var t = (Centre(r, dd + 3) - Centre(r, dd - 3)).normalized; var rt = new Vector2(t.y, -t.x);
                float hw = r.stopBay[s], w = 3.2f * BayRamp(x);
                inner.Add(q + rt * (hw - .3f)); outer.Add(q + rt * (hw + w)); mid.Add(q);
            }
            Bays.Add(new Bay { p = c, dir = dir, hw = r.stopBay[s], inner = inner.ToArray(), outer = outer.ToArray(), road = mid.ToArray() });
        }
        Debug.Log($"Transit: {routes.Count} routes, {calls.Count} named stops, {Bays.Count} bus bays");
    }

    /// Seconds between departures. OSM gives an interval for a few lines; otherwise it goes by the kind of line,
    /// roughly as Västtrafik runs them in the daytime: trams and city buses every 10 minutes, express (X) buses every 15,
    /// regional buses (three digits) every 30.
    static float Headway(RouteData d) {
        if (d.mode == "train") return d.interval > 0 ? d.interval * 60 : 7200; // long-distance trains every hour or two
        if (d.interval > 0) return Mathf.Clamp(d.interval * 60, 300, 3600);
        if (d.mode == "tram") return 600;
        var rf = (d.@ref ?? "").Trim();
        if (rf.StartsWith("X")) return 900;
        if (int.TryParse(rf, out int n)) return n < 100 ? 600 : n < 1000 ? 1800 : 1200;
        return 1200;
    }

    readonly Dictionary<string, List<(Route r, int s)>> calls = new();
    public bool HasStop(string name) => name != null && calls.ContainsKey(name);

    /// Next departures from a stop: line, destination, minutes and where on the ground the vehicle stops (to find
    /// its bay), soonest first (one per line and direction).
    public List<(string line, string to, string mode, int min, Vector2 at)> Departures(string stop, int max = 8) {
        var best = new Dictionary<(string, string), (string mode, double t, Vector2 at)>();
        if (stop != null && calls.TryGetValue(stop, out var l))
            foreach (var (r, s) in l) {
                double k = System.Math.Ceiling((clock - r.phase - r.depart[s]) / r.headway);
                double t = r.phase + k * r.headway + r.depart[s];
                var key = (r.line, r.dest);
                if (!best.TryGetValue(key, out var b) || t < b.t) { var p = At(r, r.stopD[s]); best[key] = (r.mode, t, new Vector2(p.x, p.z)); }
            }
        var o = new List<(string, string, string, int, Vector2)>();
        foreach (var kv in best) o.Add((kv.Key.Item1, kv.Key.Item2, kv.Value.mode, (int)((kv.Value.t - clock) / 60), kv.Value.at));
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
        float v = r.vmax, acc = r.acc;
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

    /// A bus bay beside a stop: a paved strip along the right edge of the road, widening from 0 to 3.2 m.
    public class Bay { public Vector2 p, dir; public float hw; public Vector2[] inner, outer, road; }
    public static readonly List<Bay> Bays = new();
    const float BayIn = -36, BayOut = 18; // metres before and after the stop point the bay starts and ends
    /// How far into the bay (0 to 1) at x metres past the stop: a 16 m taper in, the bus's length at full width, a 14 m taper out.
    public static float BayRamp(float x) => x < BayIn || x > BayOut ? 0 : x < -20 ? Mathf.SmoothStep(0, 1, (x - BayIn) / 16) : x <= 4 ? 1 : Mathf.SmoothStep(1, 0, (x - 4) / 14);

    static (int lo, int hi, float t) Seg(Route r, float d) {
        d = Mathf.Clamp(d, 0, r.cum[^1]);
        int lo = 0, hi = r.cum.Length - 1;
        while (hi - lo > 1) { int m = (lo + hi) / 2; if (r.cum[m] <= d) lo = m; else hi = m; }
        float seg = r.cum[hi] - r.cum[lo];
        return (lo, hi, seg > 0 ? (d - r.cum[lo]) / seg : 0);
    }
    /// The route's centre line at distance d (the road's middle for a bus).
    static Vector2 Centre(Route r, float d) { var (lo, hi, t) = Seg(r, d); return Vector2.Lerp(r.pts[lo], r.pts[hi], t); }

    /// Metres to the right of the centre line the vehicle runs at d: its lane, or the bus bay at a stop.
    static float Side(Route r, float d) {
        var (lo, hi, t) = Seg(r, d); float o = Mathf.Lerp(r.off[lo], r.off[hi], t);
        for (int s = 0; s < r.stopD.Length; s++) {
            if (r.stopBay[s] <= 0) continue; float x = d - r.stopD[s];
            if (x >= BayIn && x <= BayOut) o = Mathf.Lerp(o, r.stopBay[s] + 1.6f, BayRamp(x));
        }
        return o;
    }

    /// Point and ground height at distance d along the route; bridges run straight between their ends.
    public static Vector3 At(Route r, float d) {
        // before the start or past the end (the back of a vehicle at its first stop): straight on along the end
        // piece, so the vehicle keeps its heading there
        float ext = d < 0 ? d : d > r.cum[^1] ? d - r.cum[^1] : 0;
        d = Mathf.Clamp(d, 0, r.cum[^1]);
        var (lo, hi, t) = Seg(r, d);
        var p = Vector2.Lerp(r.pts[lo], r.pts[hi], t);
        if (ext != 0 && r.pts.Length > 1) { var end = ext < 0 ? r.pts[1] - r.pts[0] : r.pts[^1] - r.pts[^2]; if (end.sqrMagnitude > 1e-4f) p += end.normalized * ext; }
        float side = Side(r, d);
        if (side > .01f) { var dir = (Centre(r, d + 4) - Centre(r, d - 4)).normalized; p += new Vector2(dir.y, -dir.x) * side; }
        float y;
        float depth = TunnelDepth(r, d, out float ya0, out float yb0, out float u0);
        if (depth > 0) y = Mathf.Lerp(ya0, yb0, u0) - depth + .12f;
        else if (r.bridge[lo] || r.bridge[hi]) {
            // straight between the last points on land either side (a bridge of one piece has no flagged point inside
            // it, so the first and last pieces count too)
            int a = lo, b = hi; while (a > 0 && r.bridge[a]) a--; while (b < r.bridge.Length - 1 && r.bridge[b]) b++;
            float ya = Ground.Land(r.pts[a].x, r.pts[a].y), yb = Ground.Land(r.pts[b].x, r.pts[b].y), span = r.cum[b] - r.cum[a];
            y = Mathf.Max(Mathf.Lerp(ya, yb, span > 0 ? (d - r.cum[a]) / span : 0), Ground.Land(p.x, p.y)) + .12f;
        } else y = Ground.Land(p.x, p.y) + .12f;
        return new Vector3(p.x, y, p.y);
    }

    /// Track height at a tunnel portal: the surface the vehicles ride on just outside it (the terrain pressed to the
    /// track), so the line into the tunnel starts where the open track ends instead of at the coarse ground grid,
    /// which left a bump at every portal. Kept per place (30 m), so both directions' tracks, whose portals lie a few
    /// metres apart on the hillside, run through the tunnel at the same height. Until the track there has been
    /// built it falls back to the ground grid and is not kept.
    static readonly Dictionary<(int, int), float> portalY = new();
    static float PortalY(Vector2 p, Vector2 outward) {
        var key = (Mathf.RoundToInt((p.x + Origin.Offset.x) / 30), Mathf.RoundToInt((p.y + Origin.Offset.y) / 30)); // world metres
        if (portalY.TryGetValue(key, out float y)) return y;
        var q = outward.sqrMagnitude > 1e-4f ? p + outward.normalized * 4 : p;
        float g = Ground.Land(q.x, q.y);
        if (GbgWorld.I != null && GbgWorld.I.IsLoaded(new Vector3(q.x, 0, q.y))
            && Physics.Raycast(new Vector3(q.x, g + 2.5f, q.y), Vector3.down, out var hit, 8, 1 << TileBuilder.GroundLayer)) {
            portalY[key] = hit.point.y; return hit.point.y;
        }
        return Ground.Land(p.x, p.y);
    }

    /// How far below the line between a tunnel's portals the route runs at d (0 outside tunnels): down at 8 % from
    /// each portal to 7 m. ya, yb are the ground at the portals and u how far along between them.
    public static float TunnelDepth(Route r, float d, out float ya, out float yb, out float u) {
        ya = yb = u = 0;
        // the train's strip has its own smoothed track profile, tunnels and the covered tracks under Stockholm C included
        // (dipping there tilted the train 5° at the platform)
        if (r.train) return 0;
        var (lo, hi, _) = Seg(r, d);
        // the piece from point k to k+1 is in the tunnel when point k+1 is (the point a way starts at carries the flag of
        // the way before it); the tunnel runs from portal a to portal b
        if (!r.tunnel[hi]) return 0;
        int a = lo, b = hi; while (a > 0 && r.tunnel[a]) a--; while (b < r.tunnel.Length - 1 && r.tunnel[b + 1]) b++;
        ya = PortalY(r.pts[a], a + 1 < r.pts.Length ? r.pts[a] - r.pts[a + 1] : Vector2.zero);
        yb = PortalY(r.pts[b], b > 0 ? r.pts[b] - r.pts[b - 1] : Vector2.zero);
        float span = r.cum[b] - r.cum[a]; u = span > 0 ? (d - r.cum[a]) / span : 0;
        return Mathf.Min(7, .08f * Mathf.Min(d - r.cum[a], r.cum[b] - d));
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
                live.TryGetValue((r, k), out var veh);
                if (veh != null && veh.d >= 0) d = Follow(veh, d);
                var head = At(r, d);
                bool mine = Riding != null && Riding.r == r && Riding.k == k; // the ride keeps going wherever it is
                if (!mine && (new Vector2(head.x, head.z) - c).sqrMagnitude > rad * rad) continue;
                if (!mine && !GbgWorld.I.IsLoaded(head)) continue;
                if (veh == null) {
                    live[(r, k)] = veh = Take(r, k); veh.lastSched = d;
                    // already under way by the timetable: at its speed now, not from standing (a train took minutes to
                    // catch up from 0 at 0.45 m/s² and never reached the platform while you watched)
                    veh.spd = Mathf.Max(0, Where(r, e + .5f).d - Where(r, e - .5f).d);
                    for (int s = 0; s < r.stopD.Length; s++) if (r.stopD[s] < d - 1) veh.doneStop = s; // stops already passed
                }
                veh.seen = true; veh.d = d; Place(veh, d); Pax(veh);
            }
        }
        var gone = new List<(Route, int)>();
        foreach (var kv in live) if (!kv.Value.seen && kv.Value != Riding) gone.Add(kv.Key);
        foreach (var key in gone) { var v = live[key]; live.Remove(key); PaxGone(v); v.root.SetActive(false); Destroy(v.root); }
        if (Riding != null && !Riding.seen) Leave();
        UpdateRide(); MovePeople(); Tunnels();
    }

    /// Where a shown vehicle goes this frame when the timetable has it at 'sched': it speeds up (to a little over
    /// its cruising speed while late) and brakes for whatever comes first: the timetable, its next stop, the stop
    /// line of a red light, or the back of the vehicle ahead. At each stop it stands at least a short while, so
    /// people can get on, even when late. Only a vehicle far behind (time skipped ahead) that nobody rides jumps.
    float Follow(Vehicle v, float sched) {
        var r = v.r; bool tram = r.mode == "tram", train = r.train;
        float dt = Time.deltaTime * timeScale; if (dt <= 0) return v.d;
        float cruise = r.vmax, acc = r.acc, brake = train ? .7f : 1.3f;
        if (sched - v.d > 600 && v != Riding) {
            v.spd = cruise; v.lastSched = sched; v.dwellStop = -1; v.stopAt = -1;
            for (int s = 0; s < r.stopD.Length; s++) if (r.stopD[s] < sched - 1) v.doneStop = s;
            return sched;
        }
        float schedV = v.lastSched >= 0 ? Mathf.Max(0, (sched - v.lastSched) / dt) : 0; v.lastSched = sched;
        float want = Mathf.Min(cruise * (train ? 1.1f : 1.3f), schedV + Mathf.Sqrt(2 * acc * Mathf.Max(0, sched - v.d)));
        float limit = sched - v.d;
        // its own stops (not the first and last): pull up and stand there a while
        if (v.dwellStop >= 0) {
            limit = Mathf.Min(limit, 0);
            if (clock >= v.dwellUntil && sched > v.d + .5f) { v.doneStop = v.dwellStop; v.dwellStop = -1; }
        } else {
            for (int s = Mathf.Max(1, v.doneStop + 1); s < r.stopD.Length - 1; s++) {
                float to = r.stopD[s] - v.d; if (to < -1) { v.doneStop = s; continue; }
                if (to < 1 && v.spd < 1) { v.dwellStop = s; v.dwellUntil = clock + Mathf.Max(train ? 60 : tram ? 15 : 12, (r.depart[s] - r.arrive[s]) * .6f); limit = Mathf.Min(limit, 0); }
                else limit = Mathf.Min(limit, Mathf.Max(0, to));
                break;
            }
        }
        if (v.parts.Length > 0) {
            var front = v.parts[0]; var f = front.forward; f.y = 0; f.Normalize();
            var tip = front.position + front.forward * (r.sectionLen * .5f);
            // a red light ahead sets a stop line, which holds until the light turns green; looked at from 12 m back so
            // the line still counts when the vehicle is right at it
            if (Traffic.I != null && !train) { // trains have their own track, without lights or cars
                if (v.stopAt >= 0) {
                    float again = Traffic.I.StopAhead(tip - f * 12, f, 60);
                    if (float.IsInfinity(again) || Mathf.Abs(again - 12 - (v.stopAt + 1.5f - v.d)) > 6) v.stopAt = -1;
                }
                if (v.stopAt < 0) { float line = Traffic.I.StopAhead(tip, f, 45); if (!float.IsInfinity(line)) v.stopAt = v.d + line - 1.5f; }
                if (v.stopAt >= 0) { float left = Mathf.Max(0, v.stopAt - v.d); limit = Mathf.Min(limit, left); if (left < 3) HeldFrames++; }
            }
            // the tram or bus ahead on the same way: stay 4 m behind its back
            var side = new Vector3(f.z, 0, -f.x);
            foreach (var o in live.Values) {
                if (o == v || o.parts == null) continue;
                foreach (var p in o.parts) {
                    var rel = p.position - tip; float a = Vector3.Dot(rel, f);
                    if (a < 0 || a > 80 || Mathf.Abs(Vector3.Dot(rel, side)) > 2.6f || Vector3.Dot(p.forward, f) < .3f) continue;
                    limit = Mathf.Min(limit, Mathf.Max(0, a - o.r.sectionLen * .5f - 4));
                }
            }
            // and a car ahead in its lane (trams share the street with cars in many places): 3 m behind it
            if (Traffic.I != null && !train) limit = Mathf.Min(limit, Mathf.Max(0, Traffic.I.CarAhead(tip, f, 60) - 3));
        }
        // the train you ride brakes for land not loaded yet ahead (the tiles stream in as it goes), so it never runs off
        // the edge of the world at 144 km/h
        if (train && v == Riding && GbgWorld.I != null) {
            float need = v.spd * v.spd / (2 * brake) + 200;
            for (float x = 50; x <= need; x += 100) if (!GbgWorld.I.LandReady(At(r, v.d + x))) { limit = Mathf.Min(limit, Mathf.Max(0, x - 80)); break; }
        }
        want = Mathf.Min(want, Mathf.Sqrt(2 * brake * Mathf.Max(0, limit)));
        v.spd = Mathf.MoveTowards(v.spd, want, (want > v.spd ? acc : 4f) * dt);
        float step = Mathf.Min(v.spd * dt, Mathf.Max(0, limit));
        if (step < v.spd * dt) v.spd = step / dt;
        double nd = v.d + v.frac + step; float fd = (float)nd; v.frac = nd - fd;
        return fd;
    }

    Vehicle Take(Route r, int k) {
        var v = new Vehicle { r = r, k = k, root = new GameObject($"{r.mode} {r.line} #{k}") };
        v.root.transform.SetParent(transform, false);
        v.parts = new Transform[r.sections];
        for (int s = 0; s < r.sections; s++) {
            bool front = s == 0, back = s == r.sections - 1; int si = s;
            string key = r.mode == "tram" ? $"tram {r.line} {(front ? "f" : "")}{(back ? "b" : "")}" : r.train ? $"train {(front ? "f" : "")}{(back ? "b" : "")}" : $"bus {r.line}";
            var go = r.train ? VehicleMeshes.Spawn(key, b => VehicleMeshes.TrainCar(b, front, back), v.root.transform)
                   : r.mode == "tram" ? VehicleMeshes.Spawn(key, b => VehicleMeshes.TramSection(b, front, back, r.line), v.root.transform)
                                      : VehicleMeshes.Spawn(key, b => VehicleMeshes.Bus(b, r.line), v.root.transform);
            v.parts[s] = go.transform;
        }
        return v;
    }

    /// Track or road surface under a point p from At. Off the route's own bridges only the terrain counts (pressed to
    /// the track, often metres off the coarse height grid At uses): any deck there is an overpass, and a vehicle that
    /// took it hopped up onto it. On its own bridges the highest deck or ground at most 2.5 m above the straight line
    /// between the bridge ends, so a deck spanning a dip holds the vehicle but a road crossing over it does not.
    static readonly RaycastHit[] surfHits = new RaycastHit[8];
    public static Vector3 Surface(Vector3 p, bool deck) {
        int n = Physics.RaycastNonAlloc(p + Vector3.up * 14, Vector3.down, surfHits, 40, 1 << TileBuilder.GroundLayer);
        float best = float.NegativeInfinity;
        for (int i = 0; i < n; i++) {
            var h = surfHits[i]; bool terrain = h.collider is TerrainCollider;
            if (deck ? h.point.y > p.y + 2.5f : !terrain) continue;
            if (h.point.y > best) best = h.point.y;
        }
        // on a bridge, never down to the water or road under it where the deck has a gap
        if (deck && best < p.y - 2.5f) return p;
        return float.IsNegativeInfinity(best) ? p : new Vector3(p.x, best + .05f, p.z);
    }
    /// On or within 4 m of one of the route's own bridges (the deck starts at the quay, a little before the first
    /// point OSM marks as bridge).
    public static bool OnBridge(Route r, float d) {
        foreach (float x in new[] { d, d - 4, d + 4 }) { var (lo, hi, _) = Seg(r, Mathf.Clamp(x, 0, r.cum[^1])); if (r.bridge[lo] || r.bridge[hi]) return true; }
        return false;
    }

    void Place(Vehicle v, float d) {
        var r = v.r; float gap = r.train ? .6f : .35f;
        for (int s = 0; s < v.parts.Length; s++) {
            float f = d - s * (r.sectionLen + gap), b = f - r.sectionLen;
            float df = TunnelDepth(r, f, out _, out _, out _), db = TunnelDepth(r, b, out _, out _, out _);
            // underground: no snapping to the surface above, and hidden once wholly inside (unless you ride it)
            var pf = df > 0 ? At(r, f) : Surface(At(r, f), OnBridge(r, f)); var pb = db > 0 ? At(r, b) : Surface(At(r, b), OnBridge(r, b));
            var pm = df > 0 || db > 0 ? At(r, (f + b) * .5f) : Surface(At(r, (f + b) * .5f), OnBridge(r, (f + b) * .5f));
            bool hide = df > 3.5f && db > 3.5f && v != Riding;
            if (v.parts[s].gameObject.activeSelf == hide) v.parts[s].gameObject.SetActive(!hide);
            var dir = pf - pb; if (dir.sqrMagnitude < .01f) dir = Vector3.forward;
            var c = (pf + pb) * .5f; c.y = Mathf.Max(c.y, pm.y); // never let the middle dip into a crest
            v.parts[s].SetPositionAndRotation(c, Quaternion.LookRotation(dir.normalized, Vector3.up));
        }
    }

    // ---------------------------------------------------------------- riding
    Vehicle Riding; float rideYaw, ridePitch; int lastStop = -1;
    public bool IsRiding => Riding != null;
    public int LiveCount => live.Count;
    /// Frames in which a shown bus or tram was held back by a red light (for the log).
    public int HeldFrames;
    /// Shown vehicles behind their timetable just now (held at a light or catching up after one).
    public int Holding() { int n = 0; foreach (var v in live.Values) if (v.d >= 0 && v.d < Where(v.r, (float)(clock - Departure(v.r, v.k))).d - 2) n++; return n; }
    public string RideInfo { get; private set; } = "";
    public string Hint { get; private set; } = "";

    /// Nearest vehicle standing at a stop within reach of the player, or null.
    Vehicle Boardable(Vector3 p) {
        Vehicle best = null; float bd = 5;
        foreach (var v in live.Values) {
            int at = AtStop(v);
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

    /// Every shown tram section and bus as (centre, forward, half length, standing at a stop in the traffic lane),
    /// for cars to keep clear of (and pull out round); and the tram sections (front first) for cars at the tracks.
    public void Obstacles(List<(Vector3 p, Vector3 f, float half, bool still)> o, List<(Vector3 p, Vector3 f, bool front, bool still)> trams) {
        foreach (var v in live.Values) {
            int at = AtStop(v); bool still = v.r.mode == "bus" && at >= 0 && v.r.stopBay[at] <= 0;
            for (int s = 0; s < v.parts.Length; s++) {
                var part = v.parts[s]; if (!part.gameObject.activeSelf) continue;
                o.Add((part.position, part.forward, v.r.sectionLen * .5f, still));
                if (v.r.mode == "tram") trams.Add((part.position, part.forward, s == 0, at >= 0));
            }
        }
    }

    /// Vehicles shown now: where they are and the stop they stand at (-1 when moving). For tests and the map.
    public IEnumerable<(string mode, string line, string dest, Vector3 pos, int atStop)> Live() {
        foreach (var v in live.Values) yield return (v.r.mode, v.r.line, v.r.dest, v.parts[0].position, AtStop(v));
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
            Hint = cand != null ? (cand.r.train ? $"E: board the train to {cand.r.dest}" : $"E: board {(cand.r.mode == "tram" ? "tram" : "bus")} {cand.r.line} towards {cand.r.dest}") : "";
            if (cand != null && e) Board(cand);
            return;
        }
        var r = Riding.r; float d = Riding.d; int at = AtStop(Riding);
        int next = System.Array.FindIndex(r.stopD, sd => sd > d + .5f);
        RideInfo = (r.train ? $"Tåg mot {r.dest}   " : $"{(r.mode == "tram" ? "Spårvagn" : "Buss")} {r.line} mot {r.dest}   ") + (at >= 0 ? $"Hållplats: {r.stopNames[at]}" : next >= 0 ? $"Nästa: {r.stopNames[next]}" : "");
        Hint = at >= 0 ? "E: get off" : "";
        if (at >= 0 && at != lastStop) lastStop = at;
        w.player.transform.position = Riding.parts[0].position; // keeps tile streaming centred on the ride
        var cam = w.cam.transform;
        var mouse = UnityEngine.InputSystem.Mouse.current;
        if (mouse != null && Cursor.lockState == CursorLockMode.Locked) { var dl = mouse.delta.ReadValue() * .08f; rideYaw += dl.x; ridePitch = Mathf.Clamp(ridePitch - dl.y, -70, 70); }
        cam.localPosition = r.train ? new Vector3(-1.0f, 2.49f, .45f) : new Vector3(-.82f, r.mode == "tram" ? 1.74f : 1.72f, r.mode == "tram" ? .35f : .5f); // seated by a window
        if (r.train) AskAhead(r, d);
        cam.localRotation = Quaternion.Euler(ridePitch, rideYaw, 0);
        if ((e && at >= 0) || at == r.stopD.Length - 1) Leave();
    }

    void Board(Vehicle v) {
        // on a train, facing the window: the high seat back in front fills the view ahead
        var w = GbgWorld.I; Riding = v; rideYaw = v.r.train ? -65 : 0; ridePitch = 0; lastStop = -1;
        w.player.frozen = true; w.player.GetComponent<CharacterController>().enabled = false;
        w.cam.transform.SetParent(v.parts[0], false);
    }

    void Leave() {
        var w = GbgWorld.I; var v = Riding; Riding = null; RideInfo = ""; Hint = "";
        foreach (var q in rideAsk) w.Want(q, false); rideAsk.Clear();
        var part = v.parts[0]; var p = part.position + part.right * 2.6f;
        w.cam.transform.SetParent(w.player.transform, false); w.cam.transform.localPosition = new Vector3(0, 1.64f, 0); w.cam.transform.localRotation = Quaternion.identity;
        w.player.Teleport(GbgWorld.FindGround(p), part.eulerAngles.y);
        w.player.frozen = false;
    }
}
