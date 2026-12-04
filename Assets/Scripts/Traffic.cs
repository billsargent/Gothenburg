using System.Collections.Generic;
using UnityEngine;

/// Cars on the OSM road graph of the loaded tiles. Each road piece is an edge between two road points;
/// a car drives on the right of the centre line, picks a random onward edge at every point where roads
/// meet, keeps its distance from the car in front and turns around at dead ends.
public class Traffic : MonoBehaviour {
    public int target = 60; public float spawnMin = 90, spawnMax = 380, despawn = 480;

    class Edge { public int from, to; public Vector3 a, b; public float len, width, speed; public Vector3 dir, right; public ((int, int), (int, int)) key; }
    /// The road graph: built on a worker thread from the loaded tiles' lanes, then swapped in.
    class Graph {
        public readonly List<Edge> edges = new();
        public readonly Dictionary<int, List<Edge>> outOf = new();
        public readonly Dictionary<((int, int), (int, int)), Edge> byPos = new();
    }
    Graph g = new();
    List<Edge> edges => g.edges;
    System.Threading.Tasks.Task<Graph> pending;

    class Car { public Edge e; public float s, v; public Transform t; public Vector3 pos, fwd; }
    readonly List<Car> cars = new();
    bool dirty = true;

    public void MarkDirty() => dirty = true;

    static float SpeedFor(string kind) => kind switch {
        "motorway" => 25, "trunk" => 20, "primary" => 14, "secondary" => 13, "tertiary" => 11,
        "service" => 5, "living_street" => 4, _ => 9 };

    static Graph BuildGraph(List<TileBuilder.Lane> lanes) {
        var gr = new Graph(); var nodeId = new Dictionary<(int, int), int>();
        static (int, int) K(Vector3 p) => (Mathf.RoundToInt(p.x * 2), Mathf.RoundToInt(p.z * 2));
        int Node(Vector3 p) { var k = K(p); if (!nodeId.TryGetValue(k, out var id)) nodeId[k] = id = nodeId.Count; return id; }
        void Add(int f, int t, Vector3 a, Vector3 b, float w, float sp) {
            var key = (K(a), K(b));
            if (f == t || gr.byPos.ContainsKey(key)) return;
            var d = b - a; float l = new Vector2(d.x, d.z).magnitude; if (l < .05f) return;
            var e = new Edge { from = f, to = t, a = a, b = b, len = l, width = w, speed = sp, dir = d / d.magnitude, key = key };
            e.right = Vector3.Cross(Vector3.up, new Vector3(d.x, 0, d.z)).normalized;
            gr.edges.Add(e); gr.byPos[key] = e;
            if (!gr.outOf.TryGetValue(f, out var list)) gr.outOf[f] = list = new(); list.Add(e);
        }
        foreach (var lane in lanes) {
            float sp = SpeedFor(lane.kind);
            for (int k = 0; k + 1 < lane.pts.Length; k++) {
                int a = Node(lane.pts[k]), b = Node(lane.pts[k + 1]);
                Add(a, b, lane.pts[k], lane.pts[k + 1], lane.width, sp);
                if (!lane.oneway) Add(b, a, lane.pts[k + 1], lane.pts[k], lane.width, sp);
            }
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
        g = done.Result;
        // cars keep going on the rebuilt graph where their road piece still exists
        for (int i = cars.Count - 1; i >= 0; i--) {
            var c = cars[i];
            if (g.byPos.TryGetValue(c.e.key, out var ne)) c.e = ne; else Remove(i);
        }
    }

    void Remove(int i) { Destroy(cars[i].t.gameObject); cars.RemoveAt(i); }

    Edge Next(Edge e) {
        if (!g.outOf.TryGetValue(e.to, out var list)) return null;
        Edge back = null; var opts = new List<Edge>();
        foreach (var n in list) { if (n.to == e.from) back = n; else opts.Add(n); }
        if (opts.Count == 0) return back; // dead end: turn around if the road is two-way
        // prefer going roughly straight on, and the busier road
        float total = 0; var w = new float[opts.Count];
        for (int k = 0; k < opts.Count; k++) { float straight = Vector3.Dot(e.dir, opts[k].dir); w[k] = (straight > .7f ? 3 : straight > -.2f ? 1 : .3f) * (opts[k].speed >= e.speed ? 1.5f : 1); total += w[k]; }
        float r = Random.value * total; for (int k = 0; k < opts.Count; k++) { r -= w[k]; if (r <= 0) return opts[k]; }
        return opts[^1];
    }

    static Vector3 Pose(Edge e, float s, out Vector3 fwd) {
        fwd = e.dir; float lane = Mathf.Clamp(e.width * .25f, .9f, 1.9f);
        return Vector3.Lerp(e.a, e.b, Mathf.Clamp01(s / e.len)) + e.right * lane;
    }

    void Spawn(Vector3 player) {
        for (int tries = 0; tries < 40; tries++) {
            var e = edges[Random.Range(0, edges.Count)];
            if (e.speed < 6) continue; // not on service roads and living streets
            float d = Vector2.Distance(new(e.a.x, e.a.z), new(player.x, player.z));
            if (d < spawnMin || d > spawnMax) continue;
            bool clear = true; foreach (var o in cars) if ((o.pos - e.a).sqrMagnitude < 15 * 15) { clear = false; break; }
            if (!clear) continue;
            int variant = Random.value < .12f ? 2 : Random.value < .4f ? 1 : 0; var col = VehicleMeshes.CarColours[Random.Range(0, VehicleMeshes.CarColours.Length)];
            var go = VehicleMeshes.Spawn($"car {variant} {col.r}{col.g}{col.b}", b => VehicleMeshes.Car(b, variant, col), transform);
            var c = new Car { e = e, s = 0, v = e.speed * .7f, t = go.transform };
            c.pos = Pose(e, 0, out c.fwd); c.t.SetPositionAndRotation(c.pos, Quaternion.LookRotation(c.fwd));
            cars.Add(c); return;
        }
    }

    void Update() {
        var w = GbgWorld.I; if (w == null || !w.Ready) return;
        { var sw = System.Diagnostics.Stopwatch.StartNew(); Rebuild(); TileBuilder.Note("traffic swap", sw); }
        if (edges.Count == 0) return;
        var pl = w.player.transform.position;
        if (cars.Count < target) Spawn(pl);
        float dt = Time.deltaTime;
        for (int i = cars.Count - 1; i >= 0; i--) {
            var c = cars[i];
            if (Vector2.Distance(new(c.pos.x, c.pos.z), new(pl.x, pl.z)) > despawn) { Remove(i); continue; }
            // gap to the nearest car ahead in roughly the same direction and lane
            float gap = 99;
            foreach (var o in cars) {
                if (o == c) continue; var d = o.pos - c.pos; float ahead = Vector3.Dot(d, c.fwd);
                if (ahead <= 0 || ahead > 30) continue;
                if (Mathf.Abs(Vector3.Dot(d, Vector3.Cross(Vector3.up, c.fwd))) > 1.6f || Vector3.Dot(o.fwd, c.fwd) < .3f) continue;
                gap = Mathf.Min(gap, ahead - 5);
            }
            float want = gap < 2 ? 0 : Mathf.Min(c.e.speed, gap * .9f);
            c.v = Mathf.MoveTowards(c.v, want, (want < c.v ? 6f : 2f) * dt);
            c.s += c.v * dt;
            while (c.s > c.e.len) {
                var n = Next(c.e); if (n == null) break;
                c.s -= c.e.len; c.e = n;
            }
            if (c.s > c.e.len) { Remove(i); continue; } // one-way dead end
            var p = Pose(c.e, c.s, out var f);
            c.fwd = Vector3.Slerp(c.fwd, f, Mathf.Clamp01(dt * 6)); c.pos = p;
            c.t.SetPositionAndRotation(p, Quaternion.LookRotation(new Vector3(c.fwd.x, f.y, c.fwd.z)));
        }
    }

    public int Count => cars.Count;
}
