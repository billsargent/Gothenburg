using System.Collections.Generic;
using UnityEngine;

/// Cars on the OSM road graph of the loaded tiles. Each road piece is an edge between two road points; a car
/// keeps to the right-hand lane, plans its way a few junctions ahead, keeps its distance from cars, buses and
/// trams in front, stops at red lights and gives way at junctions: a car from a smaller road waits for traffic
/// on the bigger one, and no car enters a junction that a crossing car is still in.
public class Traffic : MonoBehaviour {
    public int target = 60; public float spawnMin = 90, spawnMax = 380, despawn = 480;

    class Edge { public int from, to; public Vector3 a, b; public float len, width, speed; public bool oneway; public Vector3 dir, right; public ((int, int), (int, int)) key; }
    /// A junction: a road point where three or more road pieces meet. 'signal' is its traffic light controller, or -1.
    class Node { public Vector3 p; public float major; public int signal = -1; public readonly List<Edge> into = new(); }
    /// A traffic light controller: the junction points within 30 m of each other, switched together.
    class Signal { public Vector3 p; public Vector2 axis; public float phase; public readonly List<(int node, Edge e)> heads = new(); }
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
    }
    readonly List<Car> cars = new();
    readonly Dictionary<int, List<Car>> inJunction = new();
    bool dirty = true;

    public void MarkDirty() => dirty = true;

    static float SpeedFor(string kind) => kind switch {
        "motorway" => 25, "trunk" => 20, "primary" => 14, "secondary" => 13, "tertiary" => 11,
        "service" => 5, "living_street" => 4, _ => 9 };

    // ---------------------------------------------------------------- traffic lights
    const float Green = 20, Amber = 3, AllRed = 2, Cycle = 2 * (Green + Amber + AllRed);
    enum Light { Green, Amber, Red }
    /// The light an edge into a signalled junction shows now: phase A for the controller's main axis, phase B across it.
    Light LightFor(Signal sg, Edge e) {
        bool a = Mathf.Abs(Vector2.Dot(new Vector2(e.dir.x, e.dir.z).normalized, sg.axis)) > .7f;
        float t = Mathf.Repeat(Time.time + sg.phase, Cycle); if (!a) t = Mathf.Repeat(t - Cycle * .5f, Cycle);
        return t < Green ? Light.Green : t < Green + Amber ? Light.Amber : Light.Red;
    }

    static Graph BuildGraph(List<TileBuilder.Lane> lanes) {
        var gr = new Graph(); var nodeId = new Dictionary<(int, int), int>(); var pos = new List<Vector3>();
        var arms = new Dictionary<int, HashSet<int>>(); var armSpeed = new Dictionary<int, float>();
        static (int, int) K(Vector3 p) => (Mathf.RoundToInt(p.x * 2), Mathf.RoundToInt(p.z * 2));
        int Node(Vector3 p) { var k = K(p); if (!nodeId.TryGetValue(k, out var id)) { nodeId[k] = id = nodeId.Count; pos.Add(p); } return id; }
        void Arm(int a, int b, float sp) {
            if (!arms.TryGetValue(a, out var s)) arms[a] = s = new(); s.Add(b);
            armSpeed.TryGetValue(a, out var m); armSpeed[a] = Mathf.Max(m, sp);
        }
        void Add(int f, int t, Vector3 a, Vector3 b, float w, float sp, bool ow) {
            var key = (K(a), K(b));
            if (f == t || gr.byPos.ContainsKey(key)) return;
            var d = b - a; float l = new Vector2(d.x, d.z).magnitude; if (l < .05f) return;
            var e = new Edge { from = f, to = t, a = a, b = b, len = l, width = w, speed = sp, oneway = ow, dir = d / d.magnitude, key = key };
            e.right = Vector3.Cross(Vector3.up, new Vector3(d.x, 0, d.z)).normalized;
            gr.edges.Add(e); gr.byPos[key] = e;
            if (!gr.outOf.TryGetValue(f, out var list)) gr.outOf[f] = list = new(); list.Add(e);
        }
        foreach (var lane in lanes) {
            float sp = SpeedFor(lane.kind);
            for (int k = 0; k + 1 < lane.pts.Length; k++) {
                int a = Node(lane.pts[k]), b = Node(lane.pts[k + 1]);
                Arm(a, b, sp); Arm(b, a, sp);
                Add(a, b, lane.pts[k], lane.pts[k + 1], lane.width, sp, lane.oneway);
                if (!lane.oneway) Add(b, a, lane.pts[k + 1], lane.pts[k], lane.width, sp, lane.oneway);
            }
        }
        foreach (var kv in arms) if (kv.Value.Count >= 3) gr.junctions[kv.Key] = new Node { p = pos[kv.Key], major = armSpeed[kv.Key] };
        foreach (var e in gr.edges) if (gr.junctions.TryGetValue(e.to, out var n)) n.into.Add(e);
        // traffic lights where at least two arms are main streets (tertiary or bigger, not motorway or trunk ramps)
        var sigNodes = new List<int>();
        foreach (var kv in gr.junctions) {
            int big = 0; foreach (var e in kv.Value.into) if (e.speed >= 11 && e.speed < 20) big++;
            if (big >= 2 && kv.Value.into.Count >= 3) sigNodes.Add(kv.Key);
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
            sg.phase = Mathf.Abs(sg.p.x * 7.13f + sg.p.z * 3.71f) % Cycle;
        }
        // a lamp head for each way into a signalled junction from outside its cluster
        foreach (var kv in gr.junctions) {
            if (kv.Value.signal < 0) continue;
            foreach (var e in kv.Value.into) if (!(gr.junctions.TryGetValue(e.from, out var fn) && fn.signal == kv.Value.signal)) gr.signals[kv.Value.signal].heads.Add((kv.Key, e));
        }
        return gr;
    }

    /// Start a rebuild in the background when tiles changed; swap it in when it is done.
    void Rebuild() {
        if (dirty && pending == null) {
            dirty = false; var lanes = new List<TileBuilder.Lane>(GbgWorld.I.Lanes());
            pending = System.Threading.Tasks.Task.Run(() => BuildGraph(lanes));
        }
        if (pending == null || !pending.IsCompleted) return;
        var done = pending; pending = null;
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

    static Vector3 Pose(Edge e, float s, out Vector3 fwd) {
        fwd = e.dir;
        float lane = e.oneway ? Mathf.Max(0, e.width * .5f - 1.75f) : Mathf.Clamp(e.width * .25f, .9f, 1.9f);
        return Vector3.Lerp(e.a, e.b, Mathf.Clamp01(s / e.len)) + e.right * lane;
    }

    void Spawn(Vector3 player) {
        for (int tries = 0; tries < 40; tries++) {
            var e = edges[Random.Range(0, edges.Count)];
            if (e.speed < 6) continue; // not on service roads and living streets
            if (g.junctions.ContainsKey(e.from) || g.junctions.ContainsKey(e.to)) continue; // not in a junction
            float d = Vector2.Distance(new(e.a.x, e.a.z), new(player.x, player.z));
            if (d < spawnMin || d > spawnMax) continue;
            bool clear = true; foreach (var o in cars) if ((o.pos - e.a).sqrMagnitude < 15 * 15) { clear = false; break; }
            if (!clear) continue;
            var go = CarModels.Spawn(transform);
            var c = new Car { e = e, s = 0, v = e.speed * .7f, t = go.transform };
            c.pos = Pose(e, 0, out c.fwd); c.t.SetPositionAndRotation(c.pos, Quaternion.LookRotation(c.fwd));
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
        var n = g.junctions[j]; if (inE.speed >= n.major) return false;
        foreach (var o in cars) {
            if (o == c || o.e.speed <= inE.speed) continue;
            var d = n.p - o.pos; if (d.sqrMagnitude > reach * reach || Vector3.Dot(d, o.fwd) < 0) continue;
            if (Vector3.Dot(o.fwd, inE.dir) > .7f) continue;
            return true;
        }
        return false;
    }

    readonly List<(Vector3 p, Vector3 f, float half)> obstacles = new();

    void Update() {
        var w = GbgWorld.I; if (w == null || !w.Ready) return;
        { var sw = System.Diagnostics.Stopwatch.StartNew(); Rebuild(); TileBuilder.Note("traffic swap", sw); }
        if (edges.Count == 0) return;
        var pl = w.player.transform.position;
        if (cars.Count < target) Spawn(pl);
        float dt = Time.deltaTime;
        obstacles.Clear();
        foreach (var o in cars) obstacles.Add((o.pos, o.fwd, 2.3f));
        if (Transit.I != null) Transit.I.Obstacles(obstacles);
        for (int i = cars.Count - 1; i >= 0; i--) {
            var c = cars[i];
            if (Vector2.Distance(new(c.pos.x, c.pos.z), new(pl.x, pl.z)) > despawn) { Remove(i); continue; }
            Plan(c, 60);
            // gap to the nearest vehicle ahead in roughly the same lane
            float gap = 99;
            foreach (var (op, of, oh) in obstacles) {
                var d = op - c.pos; if (d.sqrMagnitude < .01f) continue; float ahead = Vector3.Dot(d, c.fwd);
                if (ahead <= 0 || ahead > 40) continue;
                if (Mathf.Abs(Vector3.Dot(d, Vector3.Cross(Vector3.up, c.fwd))) > 1.7f) continue;
                gap = Mathf.Min(gap, ahead - oh - 2.3f - 2f);
            }
            // the next junction on the plan: its light, the traffic in it, and bigger roads to give way to
            float stop = 99, dist = c.e.len - c.s; Edge inE = c.e, outE = null; int jn = -1; float turnTo = 99;
            for (int k = -1; k < c.plan.Count && dist < 60; k++) {
                var e = k < 0 ? c.e : c.plan[k];
                if (k >= 0) dist += e.len;
                if (g.junctions.ContainsKey(e.to) && e.to != c.holds) { jn = e.to; inE = e; outE = k + 1 < c.plan.Count ? c.plan[k + 1] : null; break; }
            }
            if (jn >= 0) {
                var n = g.junctions[jn]; float line = Mathf.Max(4, dist - 6); // stop line ~6 m before the junction point
                bool turn = outE != null && Vector3.Dot(inE.dir, outE.dir) < .7f;
                if (turn) turnTo = dist;
                bool go = true, red = false;
                if (n.signal >= 0) {
                    var lt = LightFor(g.signals[n.signal], inE);
                    if (dist > 7 && (lt == Light.Red || (lt == Light.Amber && line > c.v * 1.2f))) go = !(red = true);
                } else if (MajorComing(c, jn, inE, 45)) go = false;
                if (go && Blocked(c, jn, inE, outE)) go = false;
                if (!go && !red && c.wait > 10) go = true; // never wait for ever: a jam clears itself
                if (!go) stop = line;
                else if (dist < 8) { // enter: hold the junction until through it
                    Release(c); c.holds = jn;
                    if (!inJunction.TryGetValue(jn, out var l)) inJunction[jn] = l = new(); l.Add(c);
                }
            }
            if (c.holds >= 0 && g.junctions.TryGetValue(c.holds, out var hn) && (hn.p - c.pos).sqrMagnitude > 12 * 12 && Vector3.Dot(hn.p - c.pos, c.fwd) < 0) Release(c);
            float room = Mathf.Min(gap, stop);
            float want = room < 1 ? 0 : Mathf.Min(c.e.speed, Mathf.Sqrt(2 * 3.5f * Mathf.Max(0, room - 1)));
            if (turnTo < 25) want = Mathf.Min(want, 6 + turnTo * .25f); // slow for the turn
            c.wait = c.v < .3f && want < .3f ? c.wait + dt : 0;
            c.v = Mathf.MoveTowards(c.v, want, (want < c.v ? 7f : 2.2f) * dt);
            c.s += c.v * dt;
            while (c.s > c.e.len && c.plan.Count > 0) { c.s -= c.e.len; c.e = c.plan[0]; c.plan.RemoveAt(0); }
            if (c.s > c.e.len) { if (c.e.oneway) { Remove(i); continue; } c.s = c.e.len; } // one-way dead end
            var p = Pose(c.e, c.s, out var f);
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
            foreach (var (node, e) in sg.heads) {
                var key = (node, e.GetHashCode()); keep.Add(key);
                if (!heads.TryGetValue(key, out var h)) heads[key] = h = MakeHead(g.junctions[node], e);
                var lt = LightFor(sg, e);
                for (int k = 0; k < 3; k++) { bool on = (int)lt == 2 - k; if (h.lamps[k].activeSelf != on) h.lamps[k].SetActive(on); }
            }
        }
        var drop = new List<(int, int)>(); foreach (var k in heads.Keys) if (!keep.Contains(k)) drop.Add(k);
        foreach (var k in drop) { Destroy(heads[k].go); heads.Remove(k); }
    }

    /// A pole on the right of the road before the junction with a head facing the oncoming cars:
    /// three dark lamps, and lit ones (red, amber, green from the top) switched on and off.
    (GameObject, GameObject[], Edge) MakeHead(Node n, Edge e) {
        var back = Mathf.Min(7, e.len); var f = new Vector3(e.dir.x, 0, e.dir.z).normalized;
        var p = n.p - f * back + e.right * (e.oneway ? e.width * .5f + .6f : e.width * .5f + .6f);
        p.y = Ground.At(p.x, p.z);
        var go = VehicleMeshes.Spawn("signal pole", b => SignalPole(b), transform);
        go.transform.SetPositionAndRotation(p, Quaternion.LookRotation(-f));
        var lamps = new GameObject[3];
        Color32[] cols = { new(255, 40, 30, 255), new(255, 170, 20, 255), new(60, 255, 90, 255) };
        for (int k = 0; k < 3; k++) {
            int kk = k; lamps[k] = VehicleMeshes.Spawn($"signal lamp {k}", b => Lamp(b, kk, cols[kk]), go.transform);
            lamps[k].SetActive(false);
        }
        return (go, lamps, e);
    }

    static void SignalPole(MeshBuf b) {
        TileBuilder.Box(b, "pole", new Vector3(0, 1.6f, 0), new Vector3(.1f, 3.2f, .1f), Vector2.up);
        TileBuilder.Box(b, "signstop", new Vector3(0, 2.75f, .12f), new Vector3(.34f, .95f, .2f), Vector2.up);
        for (int k = 0; k < 3; k++) TileBuilder.Box(b, "tyre", new Vector3(0, 3.05f - k * .3f, .23f), new Vector3(.2f, .2f, .03f), Vector2.up);
    }
    static void Lamp(MeshBuf b, int k, Color32 col) => TileBuilder.Box(b, "siglamp", new Vector3(0, 3.05f - k * .3f, .245f), new Vector3(.2f, .2f, .02f), Vector2.up, col);

    public int Count => cars.Count;
}
