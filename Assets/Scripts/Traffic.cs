using System.Collections.Generic;
using UnityEngine;

/// Cars on the OSM road graph of the loaded tiles. Each road piece is an edge between two road points; a car
/// keeps to a lane, plans its way a few junctions ahead, keeps its distance from cars, buses and trams in front,
/// stops at red lights and gives way at junctions: a car from a smaller road waits for traffic on the bigger one,
/// and no car enters a junction that a crossing car is still in. Traffic lights stand where OSM maps them
/// (highway=traffic_signals); big junctions run four phases with a green arrow for the left turns. Cars stop for
/// pedestrian lights, for people on zebra crossings and for trams at the tracks, change lanes on multi-lane roads
/// and pull out round a bus standing at a stop in their lane. Buses and trams ask StopAhead for red lights.
public class Traffic : MonoBehaviour {
    public static Traffic I;
    void Awake() { I = this; }
    public int target = 60; public float spawnMin = 90, spawnMax = 380, despawn = 480;

    class Edge {
        public int from, to, lanes; public Vector3 a, b; public float len, width, speed; public bool oneway, ring; public Vector3 dir, right; public ((int, int), (int, int)) key;
        public List<Mark> marks; // pedestrian lights, zebra crossings and tram tracks along the piece, by distance s from a
    }
    enum MarkKind { PedLight, Zebra, Tram }
    class Mark { public float s; public MarkKind kind; public int sig = -1; public Vector3 p; }
    /// A junction: a road point where three or more road pieces meet. 'signal' is its traffic light controller, or -1.
    class Node { public Vector3 p; public float major; public bool ring; public int signal = -1; public readonly List<Edge> into = new(); }
    /// A traffic light controller: the junction points within 30 m of each other switched together (big ones in four
    /// phases with left-turn arrows), or a pedestrian light on its own. A head is a pole at a stop line.
    class Signal { public Vector3 p; public Vector2 axis; public float phase; public bool big, ped; public readonly List<(int node, Edge e, Vector3 line)> heads = new(); }
    /// The road graph: built on a worker thread from the loaded tiles' lanes, then swapped in.
    class Graph {
        public readonly List<Edge> edges = new();
        public readonly Dictionary<int, List<Edge>> outOf = new();
        public readonly Dictionary<((int, int), (int, int)), Edge> byPos = new();
        public readonly Dictionary<int, Node> junctions = new();
        public readonly List<Signal> signals = new();
    }
    Graph g = new();
    List<Edge> edges => g.edges;
    System.Threading.Tasks.Task<Graph> pending;

    class Car {
        public Edge e; public float s, v, wait; public Transform t; public Vector3 pos, fwd;
        public readonly List<Edge> plan = new(); // the edges after e, planned ahead
        public int holds = -1;                   // the junction it has entered and not yet left
        public int lane; public float lat, laneWait; // lane from the right edge; metres right of the centre line now
        public bool passing; public Vector3 passBy;  // pulled out into the oncoming lane round a bus at a stop
    }
    readonly List<Car> cars = new();
    readonly Dictionary<int, List<Car>> inJunction = new();
    bool dirty = true;

    public void MarkDirty() => dirty = true;
    bool stale; // a rebuild started before the origin moved: its result is in the old coordinates
    /// The origin moved (Origin.Move): the cars and the road graph start again from the shifted tiles.
    public void Shift() {
        for (int i = cars.Count - 1; i >= 0; i--) Remove(i);
        inJunction.Clear(); ClearHeads(); g = new Graph(); stale = pending != null; dirty = true;
    }

    static float SpeedFor(string kind) => kind switch {
        "motorway" => 25, "trunk" => 20, "primary" => 14, "secondary" => 13, "tertiary" => 11,
        "service" => 5, "living_street" => 4, _ => 9 };

    // ---------------------------------------------------------------- traffic lights
    const float Green = 20, Amber = 3, AllRed = 2, Cycle = 2 * (Green + Amber + AllRed);
    // big junctions: main axis straight and right, its left arrow, the cross axis, its left arrow
    const float BigMain = 16, BigLeft = 7, Half4 = BigMain + BigLeft + 2 * (Amber + AllRed), Cycle4 = 2 * Half4;
    // pedestrian lights: green for cars most of the time
    const float PedGreen = 40, PedRed = 14, CyclePed = PedGreen + Amber + AllRed + PedRed;
    enum Light { Green, Amber, Red }
    static Light Window(float t, float from, float green) => t >= from && t < from + green ? Light.Green : t >= from + green && t < from + green + Amber ? Light.Amber : Light.Red;
    /// The light an edge into a signalled junction shows now for going straight or right (left = false) or turning
    /// left: phase A for the controller's main axis, phase B across it; at big junctions left turns wait for their arrow.
    Light LightFor(Signal sg, Edge e, bool left = false) {
        if (sg.ped) return Window(Mathf.Repeat(Time.time + sg.phase, CyclePed), 0, PedGreen);
        bool a = Mathf.Abs(Vector2.Dot(new Vector2(e.dir.x, e.dir.z).normalized, sg.axis)) > .7f;
        if (sg.big) {
            float u = Mathf.Repeat(Time.time + sg.phase, Cycle4); if (!a) u = Mathf.Repeat(u - Half4, Cycle4);
            return left ? Window(u, BigMain + Amber + AllRed, BigLeft) : Window(u, 0, BigMain);
        }
        float t = Mathf.Repeat(Time.time + sg.phase, Cycle); if (!a) t = Mathf.Repeat(t - Cycle * .5f, Cycle);
        return Window(t, 0, Green);
    }

    /// For buses and trams: metres to the stop line of a red (or late amber) light ahead of a vehicle at p heading
    /// fwd, within reach; infinity when the way is clear. Only lines more than 6 m ahead count (closer, it goes on).
    public float StopAhead(Vector3 p, Vector3 fwd, float reach) {
        float best = float.PositiveInfinity; fwd.y = 0; fwd.Normalize(); var right = new Vector3(fwd.z, 0, -fwd.x);
        foreach (var sg in g.signals) {
            var d = sg.p - p; d.y = 0; if (d.sqrMagnitude > (reach + 60) * (reach + 60)) continue;
            foreach (var (_, e, line) in sg.heads) {
                if (Vector3.Dot(e.dir, fwd) < .8f) continue;
                var rel = line - p; float ahead = Vector3.Dot(rel, fwd);
                if (ahead < 6 || ahead > reach || ahead >= best || Mathf.Abs(Vector3.Dot(rel, right)) > e.width * .5f + 3) continue;
                var lt = LightFor(sg, e);
                if (lt == Light.Red || (lt == Light.Amber && ahead > 15)) best = ahead;
            }
        }
        return best;
    }

    static int LanesOf(float width, bool oneway) => Mathf.Max(1, Mathf.RoundToInt((oneway ? width : width * .5f) / 3.4f));
    /// Metres right of the centre line of lane i (0 = the right-hand lane) of an edge.
    static float LaneCentre(Edge e, int i) {
        float lw = (e.oneway ? e.width : e.width * .5f) / e.lanes, o = e.width * .5f - lw * (Mathf.Clamp(i, 0, e.lanes - 1) + .5f);
        return e.oneway ? Mathf.Max(o, -e.width * .5f + 1.2f) : Mathf.Clamp(o, .9f, e.width * .5f - 1.2f);
    }

    static Graph BuildGraph(List<TileBuilder.Lane> lanes, List<(Vector2 p, string kind)> controls, List<(Vector2 a, Vector2 b)> tram) {
        var gr = new Graph(); var nodeId = new Dictionary<(int, int), int>(); var pos = new List<Vector3>();
        var arms = new Dictionary<int, HashSet<int>>(); var armSpeed = new Dictionary<int, float>();
        static (int, int) K(Vector3 p) => (Mathf.RoundToInt(p.x * 2), Mathf.RoundToInt(p.z * 2));
        int Node(Vector3 p) { var k = K(p); if (!nodeId.TryGetValue(k, out var id)) { nodeId[k] = id = nodeId.Count; pos.Add(p); } return id; }
        void Arm(int a, int b, float sp) {
            if (!arms.TryGetValue(a, out var s)) arms[a] = s = new(); s.Add(b);
            armSpeed.TryGetValue(a, out var m); armSpeed[a] = Mathf.Max(m, sp);
        }
        void Add(int f, int t, Vector3 a, Vector3 b, float w, float sp, bool ow, bool ring = false) {
            var key = (K(a), K(b));
            if (f == t || gr.byPos.ContainsKey(key)) return;
            var d = b - a; float l = new Vector2(d.x, d.z).magnitude; if (l < .05f) return;
            var e = new Edge { from = f, to = t, a = a, b = b, len = l, width = w, speed = sp, oneway = ow, ring = ring, dir = d / d.magnitude, key = key, lanes = LanesOf(w, ow) };
            e.right = Vector3.Cross(Vector3.up, new Vector3(d.x, 0, d.z)).normalized;
            gr.edges.Add(e); gr.byPos[key] = e;
            if (!gr.outOf.TryGetValue(f, out var list)) gr.outOf[f] = list = new(); list.Add(e);
        }
        foreach (var lane in lanes) {
            float sp = SpeedFor(lane.kind);
            for (int k = 0; k + 1 < lane.pts.Length; k++) {
                int a = Node(lane.pts[k]), b = Node(lane.pts[k + 1]);
                Arm(a, b, sp); Arm(b, a, sp);
                Add(a, b, lane.pts[k], lane.pts[k + 1], lane.width, sp, lane.oneway, lane.ring);
                if (!lane.oneway) Add(b, a, lane.pts[k + 1], lane.pts[k], lane.width, sp, lane.oneway);
            }
        }
        foreach (var kv in arms) if (kv.Value.Count >= 3) gr.junctions[kv.Key] = new Node { p = pos[kv.Key], major = armSpeed[kv.Key] };
        foreach (var e in gr.edges) if (gr.junctions.TryGetValue(e.to, out var n)) { n.into.Add(e); n.ring |= e.ring; }
        foreach (var e in gr.edges) if (e.ring && gr.junctions.TryGetValue(e.from, out var n)) n.ring = true;

        // edges by 40 m cell, for placing the lights, crossings and tram tracks on them
        var cells = new Dictionary<(int, int), List<Edge>>();
        static (int, int) C(Vector2 p) => (Mathf.FloorToInt(p.x / 40), Mathf.FloorToInt(p.y / 40));
        foreach (var e in gr.edges) {
            var a2 = new Vector2(e.a.x, e.a.z); var b2 = new Vector2(e.b.x, e.b.z);
            int n = Mathf.CeilToInt(e.len / 20) + 1; var seen = new HashSet<(int, int)>();
            for (int k = 0; k <= n; k++) { var c = C(Vector2.Lerp(a2, b2, k / (float)n)); if (seen.Add(c)) { if (!cells.TryGetValue(c, out var l)) cells[c] = l = new(); l.Add(e); } }
        }
        IEnumerable<Edge> Near(Vector2 p) {
            var c = C(p);
            for (int i = -1; i <= 1; i++) for (int j = -1; j <= 1; j++) if (cells.TryGetValue((c.Item1 + i, c.Item2 + j), out var l)) foreach (var e in l) yield return e;
        }
        static float Along(Edge e, Vector2 p, out float off) {
            var a2 = new Vector2(e.a.x, e.a.z); var d = new Vector2(e.dir.x, e.dir.z).normalized; float s = Vector2.Dot(p - a2, d);
            off = Mathf.Abs(Vector2.Dot(p - a2, new Vector2(d.y, -d.x))); return s;
        }
        void AddMark(Edge e, Mark m) {
            e.marks ??= new();
            foreach (var o in e.marks) if (o.kind == m.kind && Mathf.Abs(o.s - m.s) < 5) return;
            e.marks.Add(m); e.marks.Sort((x, y) => x.s.CompareTo(y.s));
        }

        // traffic lights: OSM maps a signal on each way into a junction, up to some 35 m out (or on the junction
        // itself). Each signal lights the one junction it belongs to: of the street junctions within 35 m, the one
        // whose cross street is biggest (the third-fastest way in), then the nearest. Roundabouts never get lights.
        // Where nothing is mapped (tiles without the controls), junctions of two main streets (secondary or bigger).
        bool mapped = false; foreach (var (_, k) in controls) if (k == "highway=traffic_signals") { mapped = true; break; }
        // the ways at a junction point, in or out (split carriageways meet a point one way only), fastest first
        List<float> Ways(int id) {
            var by = new Dictionary<int, float>(); var n = gr.junctions[id];
            foreach (var e in n.into) by[e.from] = Mathf.Max(by.GetValueOrDefault(e.from), e.speed);
            if (gr.outOf.TryGetValue(id, out var outs)) foreach (var e in outs) by[e.to] = Mathf.Max(by.GetValueOrDefault(e.to), e.speed);
            var sp = new List<float>(by.Values); sp.Sort((x, y) => y.CompareTo(x)); return sp;
        }
        var sigNodes = new List<int>();
        if (mapped) {
            foreach (var (p, k) in controls) {
                if (k != "highway=traffic_signals") continue;
                int best = -1; float bc = -1, bd = 0;
                foreach (var kv in gr.junctions) {
                    var n = kv.Value; if (n.ring) continue;
                    float d = (new Vector2(n.p.x, n.p.z) - p).sqrMagnitude; if (d > 35 * 35) continue;
                    var ways = Ways(kv.Key); if (ways.Count < 3 || ways[1] < 9) continue; // two streets at least
                    float cr = ways[2];
                    if (cr > bc || (cr == bc && d < bd)) { best = kv.Key; bc = cr; bd = d; }
                }
                if (best >= 0 && !sigNodes.Contains(best)) sigNodes.Add(best);
            }
        } else {
            foreach (var kv in gr.junctions) {
                if (kv.Value.ring) continue;
                int big = 0; foreach (float sp in Ways(kv.Key)) if (sp >= 13 && sp < 20) big++;
                if (big >= 3) sigNodes.Add(kv.Key);
            }
        }
        foreach (int id in sigNodes) {
            var n = gr.junctions[id]; if (n.signal >= 0) continue;
            var sg = new Signal(); int si = gr.signals.Count; gr.signals.Add(sg);
            var q = new Queue<int>(); q.Enqueue(id); n.signal = si; var sum = Vector3.zero; int cnt = 0;
            while (q.Count > 0) {
                int c = q.Dequeue(); var cn = gr.junctions[c]; sum += cn.p; cnt++;
                foreach (int o in sigNodes) { var on = gr.junctions[o]; if (on.signal < 0 && (on.p - cn.p).sqrMagnitude < 30 * 30) { on.signal = si; q.Enqueue(o); } }
            }
            sg.p = sum / cnt;
            Edge best = null; foreach (var e in n.into) if (best == null || e.speed > best.speed) best = e;
            sg.axis = new Vector2(best.dir.x, best.dir.z).normalized;
            sg.phase = Mathf.Abs(sg.p.x * 7.13f + sg.p.z * 3.71f) % Cycle4;
        }
        // a head for each way into a signalled junction from outside its cluster, its stop line 6 m before the point
        foreach (var kv in gr.junctions) {
            if (kv.Value.signal < 0) continue;
            foreach (var e in kv.Value.into) if (!(gr.junctions.TryGetValue(e.from, out var fn) && fn.signal == kv.Value.signal))
                gr.signals[kv.Value.signal].heads.Add((kv.Key, e, kv.Value.p - e.dir * Mathf.Min(6, e.len)));
        }
        // big junctions (four or more ways in, one at least a secondary street): four phases with left-turn arrows
        foreach (var sg in gr.signals) {
            bool main = false; foreach (var (_, e, _) in sg.heads) if (e.speed >= 13) main = true;
            sg.big = main && sg.heads.Count >= 4;
        }

        // pedestrian lights away from the junction lights: one controller per crossing, a head each way along the road
        var pedAt = new List<Vector2>();
        foreach (var (p, k) in controls) {
            if (k is not ("crossing=traffic_signals" or "highway=traffic_signals")) continue;
            bool atJunction = false;
            foreach (var sg in gr.signals) if (!sg.ped && (new Vector2(sg.p.x, sg.p.z) - p).sqrMagnitude < 45 * 45) { atJunction = true; break; }
            bool dup = false; foreach (var o in pedAt) if ((o - p).sqrMagnitude < 12 * 12) { dup = true; break; }
            if (atJunction || dup) continue;
            Signal ps = null;
            foreach (var e in Near(p)) {
                float s = Along(e, p, out float off);
                if (off > e.width * .5f + 1 || s < 3 || s > e.len + 1) continue;
                if (ps == null) { ps = new Signal { p = new Vector3(p.x, e.a.y, p.y), ped = true, phase = Mathf.Abs(p.x * 5.3f + p.y * 2.9f) % CyclePed }; gr.signals.Add(ps); pedAt.Add(p); }
                float sl = Mathf.Max(0, s - 3);
                AddMark(e, new Mark { s = sl, kind = MarkKind.PedLight, sig = gr.signals.Count - 1, p = new Vector3(p.x, e.a.y, p.y) });
                ps.heads.Add((-1, e, Vector3.Lerp(e.a, e.b, sl / e.len)));
            }
        }
        // zebra crossings: cars give way to someone on them
        foreach (var (p, k) in controls) {
            if (k != "crossing=zebra") continue;
            foreach (var e in Near(p)) {
                float s = Along(e, p, out float off);
                if (off > e.width * .5f + 1 || s < 2.5f || s > e.len + 1) continue;
                AddMark(e, new Mark { s = s - 2.5f, kind = MarkKind.Zebra, p = new Vector3(p.x, e.a.y, p.y) });
            }
        }
        // tram tracks across the road: cars give way to trams
        foreach (var (ta, tb) in tram) {
            var mid = (ta + tb) * .5f; if ((tb - ta).sqrMagnitude < .01f) continue;
            foreach (var e in Near(mid)) {
                var ea = new Vector2(e.a.x, e.a.z); var eb = new Vector2(e.b.x, e.b.z);
                if (!Geo.SegIntersect(ea, eb, ta, tb, out var x)) continue;
                var td = (tb - ta).normalized; var ed = (eb - ea).normalized;
                if (Mathf.Abs(Vector2.Dot(td, ed)) > .9f) continue; // running along the street, not across it
                float s = Vector2.Distance(ea, x);
                AddMark(e, new Mark { s = Mathf.Max(0, s - 4), kind = MarkKind.Tram, p = new Vector3(x.x, e.a.y, x.y) });
            }
        }
        return gr;
    }

    /// Start a rebuild in the background when tiles changed; swap it in when it is done.
    void Rebuild() {
        if (dirty && pending == null) {
            dirty = false; var lanes = new List<TileBuilder.Lane>(GbgWorld.I.Lanes());
            var controls = new List<(Vector2, string)>(GbgWorld.I.TrafficControls());
            // tram tracks from the tram routes, in pieces of at most 20 m, where the loaded roads are
            var tram = new List<(Vector2, Vector2)>(); var seen = new HashSet<(int, int, int, int)>();
            float x0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, z1 = float.MinValue;
            foreach (var l in lanes) foreach (var q in l.pts) { x0 = Mathf.Min(x0, q.x); z0 = Mathf.Min(z0, q.z); x1 = Mathf.Max(x1, q.x); z1 = Mathf.Max(z1, q.z); }
            if (Transit.I != null) foreach (var r in Transit.I.routes) {
                if (r.mode != "tram" || r.bounds.xMax < x0 || r.bounds.xMin > x1 || r.bounds.yMax < z0 || r.bounds.yMin > z1) continue;
                for (int k = 0; k + 1 < r.pts.Length; k++) {
                    var a = r.pts[k]; var b = r.pts[k + 1];
                    if (Mathf.Max(a.x, b.x) < x0 || Mathf.Min(a.x, b.x) > x1 || Mathf.Max(a.y, b.y) < z0 || Mathf.Min(a.y, b.y) > z1) continue;
                    var key = (Mathf.RoundToInt(Mathf.Min(a.x, b.x)), Mathf.RoundToInt(Mathf.Min(a.y, b.y)), Mathf.RoundToInt(Mathf.Max(a.x, b.x)), Mathf.RoundToInt(Mathf.Max(a.y, b.y)));
                    if (!seen.Add(key)) continue; // the lines share their tracks
                    int n = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b) / 20));
                    for (int q = 0; q < n; q++) tram.Add((Vector2.Lerp(a, b, q / (float)n), Vector2.Lerp(a, b, (q + 1) / (float)n)));
                }
            }
            pending = System.Threading.Tasks.Task.Run(() => BuildGraph(lanes, controls, tram));
        }
        if (pending == null || !pending.IsCompleted) return;
        var done = pending; pending = null;
        if (stale) { stale = false; dirty = true; return; }
        if (done.Exception != null) { Debug.LogException(done.Exception); return; }
        g = done.Result; inJunction.Clear(); ClearHeads();
        // cars keep going on the rebuilt graph where their road piece still exists; plans are made again
        for (int i = cars.Count - 1; i >= 0; i--) {
            var c = cars[i]; c.plan.Clear(); c.holds = -1;
            if (g.byPos.TryGetValue(c.e.key, out var ne)) c.e = ne; else Remove(i);
        }
    }

    void Remove(int i) { Release(cars[i]); Destroy(cars[i].t.gameObject); cars.RemoveAt(i); }

    Edge Next(Edge e) {
        if (!g.outOf.TryGetValue(e.to, out var list)) return null;
        Edge back = null; var opts = new List<Edge>();
        foreach (var n in list) { if (n.to == e.from) back = n; else opts.Add(n); }
        if (opts.Count == 0) return back; // dead end: turn around if the road is two-way
        // prefer going roughly straight on, and the busier road; small roads rarely
        float total = 0; var w = new float[opts.Count];
        for (int k = 0; k < opts.Count; k++) {
            float straight = Vector3.Dot(e.dir, opts[k].dir);
            w[k] = (straight > .7f ? 3 : straight > -.2f ? 1 : .3f) * (opts[k].speed >= e.speed ? 1.5f : 1) * (opts[k].speed < 6 ? .15f : 1);
            total += w[k];
        }
        float r = Random.value * total; for (int k = 0; k < opts.Count; k++) { r -= w[k]; if (r <= 0) return opts[k]; }
        return opts[^1];
    }

    /// Plan at least 'ahead' metres past the end of the current edge.
    void Plan(Car c, float ahead) {
        float d = 0; var last = c.e; foreach (var p in c.plan) { d += p.len; last = p; }
        while (d < ahead) { var n = Next(last); if (n == null) break; c.plan.Add(n); d += n.len; last = n; }
    }

    static Vector3 Pose(Edge e, float s, float lat, out Vector3 fwd) {
        fwd = e.dir;
        return Vector3.Lerp(e.a, e.b, Mathf.Clamp01(s / e.len)) + e.right * lat;
    }

    void Spawn(Vector3 player) {
        for (int tries = 0; tries < 40; tries++) {
            var e = edges[Random.Range(0, edges.Count)];
            if (e.speed < 6) continue; // not on service roads and living streets
            if (g.junctions.ContainsKey(e.from) || g.junctions.ContainsKey(e.to)) continue; // not in a junction
            float d = Vector2.Distance(new(e.a.x, e.a.z), new(player.x, player.z));
            if (d < spawnMin || d > spawnMax) continue;
            int lane = Random.Range(0, e.lanes);
            bool clear = true; foreach (var o in cars) if ((o.pos - e.a).sqrMagnitude < 15 * 15) { clear = false; break; }
            if (!clear) continue;
            var go = CarModels.Spawn(transform);
            var c = new Car { e = e, s = 0, v = e.speed * .7f, t = go.transform, lane = lane, lat = LaneCentre(e, lane) };
            c.pos = Pose(e, 0, c.lat, out c.fwd); c.t.SetPositionAndRotation(c.pos, Quaternion.LookRotation(c.fwd));
            cars.Add(c); return;
        }
    }

    void Release(Car c) {
        if (c.holds >= 0 && inJunction.TryGetValue(c.holds, out var l)) l.Remove(c);
        c.holds = -1;
    }

    /// Would car c, coming in on 'inE' and going out on 'outE', cross the path of a car already in junction j?
    bool Blocked(Car c, int j, Edge inE, Edge outE) {
        if (!inJunction.TryGetValue(j, out var l)) return false;
        foreach (var o in l) {
            if (o == c) continue;
            float dd = Vector3.Dot(inE.dir, o.fwd);
            if (dd > .7f) continue; // the same way: just follow
            // straight on towards each other passes in separate lanes
            if (dd < -.7f && outE != null && Vector3.Dot(inE.dir, outE.dir) > .7f && Vector3.Dot(o.fwd, o.e.dir) > .7f) continue;
            return true;
        }
        return false;
    }

    /// Is a car on a bigger road than inE approaching junction j within 'reach' metres?
    bool MajorComing(Car c, int j, Edge inE, float reach) {
        var n = g.junctions[j];
        if (n.ring) { // a roundabout: those on it go first, whatever the roads' size
            if (inE.ring) return false;
            foreach (var o in cars) {
                if (o == c || !o.e.ring) continue;
                var d = n.p - o.pos; if (d.sqrMagnitude > 25 * 25 || Vector3.Dot(d, o.fwd) < 0) continue;
                return true;
            }
            return false;
        }
        if (inE.speed >= n.major) return false;
        foreach (var o in cars) {
            if (o == c || o.e.speed <= inE.speed) continue;
            var d = n.p - o.pos; if (d.sqrMagnitude > reach * reach || Vector3.Dot(d, o.fwd) < 0) continue;
            if (Vector3.Dot(o.fwd, inE.dir) > .7f) continue;
            return true;
        }
        return false;
    }

    /// For trams and buses: metres from the front 'tip' (heading f) to the back of the nearest car ahead in its
    /// way and going the same way, within 'reach'; infinity if none.
    public float CarAhead(Vector3 tip, Vector3 f, float reach) {
        var side = new Vector3(f.z, 0, -f.x); float best = float.PositiveInfinity;
        foreach (var c in cars) {
            var rel = c.pos - tip; float a = Vector3.Dot(rel, f);
            if (a < 0 || a > reach || Mathf.Abs(Vector3.Dot(rel, side)) > 2.3f || Vector3.Dot(c.fwd, f) < .3f) continue;
            best = Mathf.Min(best, a - 2.3f);
        }
        return best;
    }

    readonly List<(Vector3 p, Vector3 f, float half, bool still)> obstacles = new();
    readonly List<(Vector3 p, Vector3 f, bool front, bool still)> trams = new();

    /// Is a tram on the tracks at p, or coming up to them within about seven seconds?
    bool TramComing(Vector3 p) {
        foreach (var (tp, tf, front, still) in trams) {
            var d = p - tp; d.y = 0;
            if (d.sqrMagnitude < 9 * 9) return true; // a section on the crossing
            if (!front || still) continue;
            float ahead = Vector3.Dot(d, tf);
            if (ahead > 0 && ahead < 75 && Mathf.Abs(Vector3.Dot(d, Vector3.Cross(Vector3.up, tf))) < 5) return true;
        }
        return false;
    }

    /// Is nothing within reach of where the car would be laterally at 'lat' on its edge, from 'back' metres behind
    /// to 'front' metres ahead? Oncoming traffic counts too.
    bool LaneClear(Car c, float lat, float back, float front) {
        var right = Vector3.Cross(Vector3.up, c.fwd); float shift = lat - c.lat;
        foreach (var (op, _, oh, _) in obstacles) {
            var d = op - c.pos; if (d.sqrMagnitude < .01f) continue;
            float ahead = Vector3.Dot(d, c.fwd); if (ahead < -back - oh || ahead > front + oh) continue;
            if (Mathf.Abs(Vector3.Dot(d, right) - shift) < 2.2f) return false;
        }
        return true;
    }

    void Update() {
        var w = GbgWorld.I; if (w == null || !w.Ready) return;
        { var sw = System.Diagnostics.Stopwatch.StartNew(); Rebuild(); TileBuilder.Note("traffic swap", sw); }
        if (edges.Count == 0) return;
        var pl = w.player.transform.position;
        bool onFoot = Transit.I == null || !Transit.I.IsRiding;
        if (cars.Count < target) Spawn(pl);
        float dt = Time.deltaTime;
        obstacles.Clear(); trams.Clear();
        foreach (var o in cars) obstacles.Add((o.pos, o.fwd, 2.3f, false));
        if (Transit.I != null) Transit.I.Obstacles(obstacles, trams);
        for (int i = cars.Count - 1; i >= 0; i--) {
            var c = cars[i];
            if (Vector2.Distance(new(c.pos.x, c.pos.z), new(pl.x, pl.z)) > despawn) { Remove(i); continue; }
            Plan(c, 60);
            var right = Vector3.Cross(Vector3.up, c.fwd);
            // gap to the nearest vehicle ahead in roughly the same lane
            float gap = 99; bool busAhead = false; Vector3 busAt = default;
            foreach (var (op, of, oh, still) in obstacles) {
                var d = op - c.pos; if (d.sqrMagnitude < .01f) continue; float ahead = Vector3.Dot(d, c.fwd);
                if (ahead <= 0 || ahead > 40) continue;
                // a tram or bus is wider than a car and its tracks or lane need not be centred on the car's lane
                if (Mathf.Abs(Vector3.Dot(d, right)) > (oh > 3 ? 2.3f : 1.7f)) continue;
                float gp = ahead - oh - 2.3f - 2f;
                if (gp < gap) { gap = gp; busAhead = still; busAt = op; }
            }
            // the next junction on the plan (its light, the traffic in it, bigger roads to give way to) and the
            // crossings before it (pedestrian lights, zebras, tram tracks)
            float stop = 99, dist = c.e.len - c.s; Edge inE = c.e, outE = null; int jn = -1; float turnTo = 99; float ahead0 = -c.s;
            for (int k = -1; k < c.plan.Count && ahead0 < 60; k++) {
                var e = k < 0 ? c.e : c.plan[k];
                if (k >= 0) { ahead0 = dist; dist += e.len; }
                if (e.marks != null) foreach (var m in e.marks) {
                    float md = ahead0 + m.s; if (md < 1.5f || md > 60) continue;
                    bool halt = m.kind switch {
                        MarkKind.PedLight => LightFor(g.signals[m.sig], e) is var lt && (lt == Light.Red || (lt == Light.Amber && md > c.v * 1.2f)),
                        MarkKind.Zebra => onFoot && (new Vector2(pl.x - m.p.x, pl.z - m.p.z)).sqrMagnitude < 5 * 5,
                        _ => TramComing(m.p),
                    };
                    if (halt) stop = Mathf.Min(stop, md);
                }
                if (g.junctions.ContainsKey(e.to) && e.to != c.holds) { jn = e.to; inE = e; outE = k + 1 < c.plan.Count ? c.plan[k + 1] : null; break; }
            }
            bool left = false, rightTurn = false;
            if (jn >= 0) {
                var n = g.junctions[jn]; float line = Mathf.Max(4, dist - 6); // stop line ~6 m before the junction point
                bool turn = outE != null && Vector3.Dot(inE.dir, outE.dir) < .7f;
                if (outE != null) { float ang = Vector3.SignedAngle(inE.dir, outE.dir, Vector3.up); left = ang < -35; rightTurn = ang > 35; }
                if (turn) turnTo = dist;
                bool go = true, red = false;
                if (n.signal >= 0) {
                    var lt = LightFor(g.signals[n.signal], inE, left);
                    if (dist > 7 && (lt == Light.Red || (lt == Light.Amber && line > c.v * 1.2f))) go = !(red = true);
                } else if (MajorComing(c, jn, inE, 45)) go = false;
                if (go && Blocked(c, jn, inE, outE)) go = false;
                if (!go && !red && c.wait > 10) go = true; // never wait for ever: a jam clears itself
                if (!go) stop = Mathf.Min(stop, line);
                else if (dist < 8) { // enter: hold the junction until through it
                    Release(c); c.holds = jn;
                    if (!inJunction.TryGetValue(jn, out var l)) inJunction[jn] = l = new(); l.Add(c);
                }
            }
            if (c.holds >= 0 && g.junctions.TryGetValue(c.holds, out var hn) && (hn.p - c.pos).sqrMagnitude > 12 * 12 && Vector3.Dot(hn.p - c.pos, c.fwd) < 0) Release(c);

            // lanes: the left lane before a left turn and the right one before a right turn; otherwise keep right,
            // moving out to pass something slow and back in when there is room
            var e0 = c.e; c.lane = Mathf.Clamp(c.lane, 0, e0.lanes - 1); c.laneWait -= dt;
            if (e0.lanes > 1 && !c.passing && c.laneWait <= 0) {
                int want = c.lane;
                if (jn >= 0 && dist < 80 && left) want = e0.lanes - 1;
                else if (jn >= 0 && dist < 80 && rightTurn) want = 0;
                else if (gap < 25 && gap < stop && (jn < 0 || dist > 60) && c.v < e0.speed * .6f && c.lane + 1 < e0.lanes) want = c.lane + 1; // stuck behind something slow, not queuing
                else if (c.lane > 0 && gap > 40) want = c.lane - 1;
                if (want != c.lane && LaneClear(c, LaneCentre(e0, want), 10, 25)) { c.lane = want; c.laneWait = 4; laneChanges++; }
            }
            // a bus standing at a stop in a one-lane street: pull out round it when the other side is clear
            if (!c.passing && busAhead && gap < 12 && c.wait > 1.5f && e0.lanes == 1 && !e0.oneway && (jn < 0 || dist > 45)
                && LaneClear(c, -LaneCentre(e0, 0), 8, 70)) { c.passing = true; c.passBy = busAt; passes++; }
            if (c.passing && (Vector3.Dot(c.passBy - c.pos, c.fwd) < -9 || e0.oneway)) c.passing = false;
            float latWant = c.passing ? -LaneCentre(e0, 0) : LaneCentre(e0, c.lane) - (left && e0.lanes == 1 && !e0.oneway && dist < 30 ? .6f : 0);
            c.lat = Mathf.MoveTowards(c.lat, latWant, (c.passing ? 1.6f : 1.1f) * dt);
            if (c.passing && Mathf.Abs(c.lat - latWant) > .2f && busAhead) gap = Mathf.Max(gap, 6); // swinging out

            float room = Mathf.Min(gap, stop);
            float wantV = room < 1 ? 0 : Mathf.Min(c.e.speed, Mathf.Sqrt(2 * 3.5f * Mathf.Max(0, room - 1)));
            if (turnTo < 25) wantV = Mathf.Min(wantV, 6 + turnTo * .25f); // slow for the turn
            if (c.passing) wantV = Mathf.Min(wantV, 7);
            c.wait = c.v < .3f && wantV < .3f ? c.wait + dt : 0;
            c.v = Mathf.MoveTowards(c.v, wantV, (wantV < c.v ? 7f : 2.2f) * dt);
            c.s += c.v * dt;
            while (c.s > c.e.len && c.plan.Count > 0) { c.s -= c.e.len; c.e = c.plan[0]; c.plan.RemoveAt(0); }
            if (c.s > c.e.len) { if (c.e.oneway) { Remove(i); continue; } c.s = c.e.len; } // one-way dead end
            var p = Pose(c.e, c.s, c.lat, out var f);
            c.fwd = Vector3.Slerp(c.fwd, f, Mathf.Clamp01(dt * 6)); c.pos = p;
            c.t.SetPositionAndRotation(p, Quaternion.LookRotation(new Vector3(c.fwd.x, f.y, c.fwd.z)));
        }
        Heads(pl);
    }

    // ---------------------------------------------------------------- traffic light heads near the player
    readonly Dictionary<(int, int), (GameObject go, GameObject[] lamps, Edge e)> heads = new();
    void ClearHeads() { foreach (var h in heads.Values) Destroy(h.go); heads.Clear(); }

    void Heads(Vector3 pl) {
        var keep = new HashSet<(int, int)>();
        for (int si = 0; si < g.signals.Count; si++) {
            var sg = g.signals[si]; if ((sg.p - pl).sqrMagnitude > 250 * 250) continue;
            foreach (var (node, e, line) in sg.heads) {
                var key = (si, e.GetHashCode()); keep.Add(key);
                if (!heads.TryGetValue(key, out var h)) heads[key] = h = MakeHead(line, e, sg.big);
                var lt = LightFor(sg, e);
                for (int k = 0; k < 3; k++) { bool on = (int)lt == 2 - k; if (h.lamps[k].activeSelf != on) h.lamps[k].SetActive(on); }
                if (sg.big) {
                    var la = LightFor(sg, e, true);
                    for (int k = 0; k < 3; k++) { bool on = (int)la == 2 - k; if (h.lamps[3 + k].activeSelf != on) h.lamps[3 + k].SetActive(on); }
                }
            }
        }
        var drop = new List<(int, int)>(); foreach (var k in heads.Keys) if (!keep.Contains(k)) drop.Add(k);
        foreach (var k in drop) { Destroy(heads[k].go); heads.Remove(k); }
    }

    /// A pole on the right of the road at the stop line, with a head facing the oncoming cars: three dark lamps
    /// and lit ones (red, amber, green from the top) switched on and off; at big junctions a second head beside
    /// it shows arrows for the left turn.
    (GameObject, GameObject[], Edge) MakeHead(Vector3 line, Edge e, bool arrows) {
        var f = new Vector3(e.dir.x, 0, e.dir.z).normalized;
        var p = line + e.right * (e.width * .5f + .6f);
        p.y = Ground.At(p.x, p.z);
        var go = VehicleMeshes.Spawn(arrows ? "signal pole arrows" : "signal pole", b => SignalPole(b, arrows), transform);
        go.transform.SetPositionAndRotation(p, Quaternion.LookRotation(-f));
        var lamps = new GameObject[arrows ? 6 : 3];
        Color32[] cols = { new(255, 40, 30, 255), new(255, 170, 20, 255), new(60, 255, 90, 255) };
        for (int k = 0; k < lamps.Length; k++) {
            int kk = k % 3; bool arrow = k >= 3;
            lamps[k] = VehicleMeshes.Spawn($"signal lamp {k}", b => Lamp(b, kk, cols[kk], arrow), go.transform);
            lamps[k].SetActive(false);
        }
        return (go, lamps, e);
    }

    // the arrow head stands to the left of the main one as the driver sees it (the pole faces back along the road)
    const float ArrowX = .42f;
    static void SignalPole(MeshBuf b, bool arrows) {
        TileBuilder.Box(b, "pole", new Vector3(0, 1.6f, 0), new Vector3(.1f, 3.2f, .1f), Vector2.up);
        TileBuilder.Box(b, "signstop", new Vector3(0, 2.75f, .12f), new Vector3(.34f, .95f, .2f), Vector2.up);
        for (int k = 0; k < 3; k++) TileBuilder.Box(b, "tyre", new Vector3(0, 3.05f - k * .3f, .23f), new Vector3(.2f, .2f, .03f), Vector2.up);
        if (!arrows) return;
        TileBuilder.Box(b, "pole", new Vector3(ArrowX * .5f, 2.75f, .12f), new Vector3(ArrowX, .08f, .06f), Vector2.up);
        TileBuilder.Box(b, "signstop", new Vector3(ArrowX, 2.75f, .12f), new Vector3(.34f, .95f, .2f), Vector2.up);
        for (int k = 0; k < 3; k++) TileBuilder.Box(b, "tyre", new Vector3(ArrowX, 3.05f - k * .3f, .23f), new Vector3(.2f, .2f, .03f), Vector2.up);
    }
    static void Lamp(MeshBuf b, int k, Color32 col, bool arrow) {
        float y = 3.05f - k * .3f, z = .245f;
        if (!arrow) { TileBuilder.Box(b, "siglamp", new Vector3(0, y, z), new Vector3(.2f, .2f, .02f), Vector2.up, col); return; }
        // an arrow pointing left as seen from the approaching car (+x here): a shaft and a head
        float x = ArrowX;
        TileBuilder.Box(b, "siglamp", new Vector3(x - .03f, y, z), new Vector3(.11f, .045f, .02f), Vector2.up, col);
        // the head as a stepped wedge, widest at the shaft
        TileBuilder.Box(b, "siglamp", new Vector3(x + .04f, y, z), new Vector3(.035f, .15f, .02f), Vector2.up, col);
        TileBuilder.Box(b, "siglamp", new Vector3(x + .07f, y, z), new Vector3(.03f, .095f, .02f), Vector2.up, col);
        TileBuilder.Box(b, "siglamp", new Vector3(x + .095f, y, z), new Vector3(.025f, .04f, .02f), Vector2.up, col);
    }

    public int Count => cars.Count;
    int laneChanges, passes;
    /// A line for the log: the lights, crossings and what the cars are doing.
    public string Stats() {
        int big = 0, ped = 0, z = 0, pl = 0, tr = 0, passing = 0, outer = 0;
        foreach (var sg in g.signals) { if (sg.big) big++; if (sg.ped) ped++; }
        foreach (var e in g.edges) if (e.marks != null) foreach (var m in e.marks) { if (m.kind == MarkKind.Zebra) z++; else if (m.kind == MarkKind.PedLight) pl++; else tr++; }
        foreach (var c in cars) { if (c.passing) passing++; if (c.lane > 0) outer++; }
        int standing = 0; foreach (var o in obstacles) if (o.still) standing++;
        return $"signals {g.signals.Count} (big {big}, pedestrian {ped}), marks: zebra {z}, pedestrian light {pl}, tram {tr}; cars {cars.Count}, passing a bus {passing}, out of the right lane {outer}; lane changes {laneChanges}, passes {passes}; bus sections standing in the lane {standing}";
    }
}
