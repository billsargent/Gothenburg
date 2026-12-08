using System.Collections.Generic;
using UnityEngine;

/// Other passengers: people sitting in every shown tram and bus, people waiting at the stop a vehicle is coming to,
/// and at each stop some riders getting off and walking away while those waiting walk to the doors and sit down.
public partial class Transit {
    partial class Vehicle {
        public GameObject[][] seat;            // per section, per seat: the person sitting there, or null
        public List<GameObject> waiting = new(); public int waitStop = -1, swapStop = -1; public float nextPax;
    }

    class Mover { public GameObject go; public Vector3 to; public float speed, dieAt, y = float.NaN; public System.Action arrive; }
    readonly List<Mover> movers = new();

    /// The origin moved (Origin.Move): routes, bus bays, shown vehicles and the people walking move with it.
    public void Shift(Vector3 d) {
        var d2 = new Vector2(d.x, d.z);
        foreach (var r in routes) { for (int k = 0; k < r.pts.Length; k++) r.pts[k] -= d2; r.bounds.position -= d2; }
        foreach (var b in Bays) {
            b.p -= d2;
            foreach (var a in new[] { b.inner, b.outer, b.road }) if (a != null) for (int k = 0; k < a.Length; k++) a[k] -= d2;
        }
        foreach (var v in live.Values) {
            v.root.transform.position -= d;
            foreach (var w in v.waiting) if (w) w.transform.position -= d;
        }
        foreach (var m in movers) { if (m.go) m.go.transform.position -= d; m.to -= d; m.y -= d.y; }
        for (int q = 0; q < rideAsk.Count; q++) rideAsk[q] -= d;
        ShiftTubes(d);
    }

    Vector3[] SeatsOf(Route r) => r.train ? VehicleMeshes.TrainSeats : r.mode == "tram" ? VehicleMeshes.TramSeats : VehicleMeshes.BusSeats;
    float WidthOf(Route r) => r.train ? VehicleMeshes.TrainW : r.mode == "tram" ? 2.65f : 2.55f;

    static GameObject PersonGo(bool seated, int variant, Transform parent) {
        variant = ((variant % VehicleMeshes.PersonVariants) + VehicleMeshes.PersonVariants) % VehicleMeshes.PersonVariants;
        var go = VehicleMeshes.Spawn($"person {(seated ? "s" : "w")}{variant}", b => VehicleMeshes.Person(b, seated, variant), parent);
        go.name = seated ? "rider" : "walker"; // not "tram"/"bus", so overlap checks skip them
        return go;
    }

    /// Whether a seat is the one the player takes when riding (seated by a window at the front, left).
    static bool PlayerSeat(Vehicle v, int part, Vector3 s) => part == 0 && s.x < 0 && Mathf.Abs(s.z - (v.r.mode == "bus" ? .5f : .35f)) < .5f;

    void SitDown(Vehicle v, int part, int si, int variant) {
        var s = SeatsOf(v.r)[si];
        var go = PersonGo(true, variant, v.parts[part]); go.transform.localPosition = s; go.transform.localRotation = Quaternion.identity;
        v.seat[part][si] = go;
    }

    void Pax(Vehicle v) {
        var r = v.r; var seats = SeatsOf(r);
        if (v.seat == null) {
            // first shown: a share of the seats taken, more on some trips than others
            v.seat = new GameObject[v.parts.Length][];
            uint h = (uint)((r.line ?? "").GetHashCode() * 31 + v.k * 7919);
            float full = .25f + .35f * Geo.Rand(h, 1);
            if (r.train && v.d <= r.stopD[0] + 1) full = .04f; // a train standing at its first station fills up there
            for (int p = 0; p < v.parts.Length; p++) {
                v.seat[p] = new GameObject[seats.Length];
                for (int si = 0; si < seats.Length; si++)
                    if (!PlayerSeat(v, p, seats[si]) && Geo.Rand(h + (uint)(p * 101 + si), 2) < full) SitDown(v, p, si, (int)(h >> 3) + p * 37 + si * 13);
            }
        }
        // people waiting at the next stop once the vehicle is near (not at the last stop, where nobody gets on)
        int next = v.doneStop + 1;
        if (v.waitStop != next && next > 0 && next < r.stopD.Length - 1 && r.stopD[next] - v.d < 150 && r.stopD[next] - v.d > 0) {
            ClearWaiting(v); v.waitStop = next;
            uint h = (uint)((r.line ?? "").GetHashCode() * 17 + v.k * 131 + next * 977);
            int n = (int)(Geo.Rand(h, 3) * 4.99f);
            float len = Mathf.Min(r.sections * (r.sectionLen + .35f) - 2, 14), w = WidthOf(r);
            for (int q = 0; q < n; q++) {
                float u = 1 + Geo.Rand(h, 10 + q) * len, d = r.stopD[next] - u;
                var p = Surface(At(r, d), OnBridge(r, d)); var f = At(r, d + 1) - At(r, d - 1); f.y = 0; f.Normalize();
                var right = new Vector3(f.z, 0, -f.x);
                var at = p + right * (w * .5f + 1.1f + Geo.Rand(h, 20 + q) * 1.6f); at = r.train ? Surface(new Vector3(at.x, p.y, at.z), false) : GbgWorld.FindGround(at);
                var go = PersonGo(false, (int)(h >> 4) + q * 11, transform); go.transform.position = at;
                go.transform.rotation = Quaternion.LookRotation(-right + f * (Geo.Rand(h, 30 + q) - .5f));
                v.waiting.Add(go);
            }
        }
        // standing at a stop: some get off, those waiting get on
        if (v.dwellStop >= 0 && v.swapStop != v.dwellStop && v.parts.Length > 0) {
            int s = v.dwellStop; v.swapStop = s;
            uint h = (uint)((r.line ?? "").GetHashCode() * 13 + v.k * 389 + s * 701);
            float off = s == r.stopD.Length - 1 ? 1 : .12f + .2f * Geo.Rand(h, 1);
            for (int p = 0; p < v.parts.Length; p++)
                for (int si = 0; si < seats.Length; si++) {
                    if (v.seat[p][si] == null || Geo.Rand(h + (uint)(p * 53 + si), 2) > off) continue;
                    Destroy(v.seat[p][si]); v.seat[p][si] = null;
                    var part = v.parts[p]; var door = part.TransformPoint(new Vector3(WidthOf(r) * .5f + .3f, 0, seats[si].z));
                    var go = PersonGo(false, (int)h + si, transform); go.transform.position = r.train ? Beside(part, door) : GbgWorld.FindGround(door);
                    var aw = door + part.right * (4 + Geo.Rand(h, 3 + si) * 4) + part.forward * (Geo.Rand(h, 40 + si) - .5f) * 8;
                    var away = r.train ? Beside(part, aw) : GbgWorld.FindGround(aw);
                    movers.Add(new Mover { go = go, to = away, speed = 1.3f, dieAt = Time.time + 12 });
                }
            if (s == v.waitStop) {
                int nb = 0;
                foreach (var go in v.waiting) {
                    int seed = (int)(h >> 2) + 7 * nb++;
                    // walk to the nearest door (front or back half of the nearest section) and sit down
                    var part = v.parts[0]; float best = float.MaxValue;
                    foreach (var pt in v.parts) { float dd = (pt.position - go.transform.position).sqrMagnitude; if (dd < best) { best = dd; part = pt; } }
                    var local = part.InverseTransformPoint(go.transform.position);
                    float half = (r.mode == "tram" ? 10f : 12f) * .25f;
                    var door = part.TransformPoint(new Vector3(WidthOf(r) * .5f - .3f, 0, local.z > 0 ? half : -half));
                    var veh = v; int pi = System.Array.IndexOf(v.parts, part);
                    movers.Add(new Mover { go = go, to = door, speed = 1.4f, dieAt = Time.time + 20, arrive = () => {
                        if (veh.seat == null) return;
                        var free = new List<int>(); for (int si = 0; si < seats.Length; si++) if (veh.seat[pi][si] == null && !PlayerSeat(veh, pi, seats[si])) free.Add(si);
                        if (free.Count > 0) SitDown(veh, pi, free[Mathf.Abs(seed) % free.Count], seed);
                    } });
                }
                v.waiting.Clear(); v.waitStop = -1;
            }
        }
        if (r.train) TrainEnds(v, seats);
        // passed the stop without standing there (time skipped ahead): the waiting people go
        if (v.waitStop >= 0 && v.doneStop >= v.waitStop && v.dwellStop != v.waitStop) { ClearWaiting(v); v.waitStop = -1; }
    }

    /// A train at its first station: people keep coming along the platform to the doors and sitting down until just
    /// before it leaves. At its last station: everyone gets off, a few each second, and walks away along the platform.
    /// The ground beside a train at p: the terrain at the track's level (FindGround from high above found the street
    /// decks over the tracks at Stockholm C, and people got off into the air).
    /// Near the train's own level only: at Stockholm C the line runs in tunnel under the station decks, the terrain far
    /// above it. With no ground there, at the train's level (a platform).
    static Vector3 Beside(Transform part, Vector3 p) {
        float y = part.position.y;
        int n = Physics.RaycastNonAlloc(new Vector3(p.x, y + 2, p.z), Vector3.down, besideHits, 5);
        float best = float.NegativeInfinity; // the ground or a platform, never a station roof or a bridge deck
        for (int i = 0; i < n; i++) {
            var h = besideHits[i]; if (!(h.collider is TerrainCollider || h.collider.name == "platforms")) continue;
            if (h.point.y > best) best = h.point.y;
        }
        return new Vector3(p.x, float.IsNegativeInfinity(best) ? y : best, p.z);
    }
    static readonly RaycastHit[] besideHits = new RaycastHit[12];

    void TrainEnds(Vehicle v, Vector3[] seats) {
        var r = v.r; int at = AtStop(v), n = r.stopD.Length;
        if (at != 0 && at != n - 1 || Time.time < v.nextPax || v.parts.Length == 0) return;
        uint h = (uint)(v.k * 7349 + Time.frameCount * 31);
        int p = (int)(Geo.Rand(h, 1) * v.parts.Length * .999f); var part = v.parts[p];
        float side = VehicleMeshes.TrainW * .5f;
        if (at == 0) {
            if (clock > Departure(r, v.k) + r.depart[0] - 25) return;
            v.nextPax = Time.time + .6f + Geo.Rand(h, 2) * 2.4f;
            float dz = (Geo.Rand(h, 3) < .5f ? 1 : -1) * VehicleMeshes.TrainL * .3f;
            var door = part.TransformPoint(new Vector3(side + .3f, 0, dz));
            var from = Beside(part, door + part.right * (2.5f + Geo.Rand(h, 4) * 4) + part.forward * (Geo.Rand(h, 5) - .5f) * 24);
            var go = PersonGo(false, (int)(h >> 3), transform); go.transform.position = from;
            var veh = v; int seed = (int)(h >> 5);
            movers.Add(new Mover { go = go, to = Beside(part, door), speed = 1.35f, dieAt = Time.time + 25, arrive = () => {
                if (veh.seat == null || p >= veh.seat.Length) return;
                var free = new List<int>(); for (int si = 0; si < seats.Length; si++) if (veh.seat[p][si] == null && !PlayerSeat(veh, p, seats[si])) free.Add(si);
                if (free.Count > 0) SitDown(veh, p, free[Mathf.Abs(seed) % free.Count], seed);
            } });
        } else {
            v.nextPax = Time.time + .25f + Geo.Rand(h, 2) * .4f;
            if (v.seat == null) return;
            for (int q = 0; q < v.parts.Length; q++) {
                int pp = (p + q) % v.parts.Length; int si = System.Array.FindIndex(v.seat[pp], x => x != null); if (si < 0) continue;
                Destroy(v.seat[pp][si]); v.seat[pp][si] = null; part = v.parts[pp];
                var door = part.TransformPoint(new Vector3(side + .3f, 0, seats[si].z > 0 ? VehicleMeshes.TrainL * .3f : -VehicleMeshes.TrainL * .3f));
                var go = PersonGo(false, (int)h + si, transform); go.transform.position = Beside(part, door);
                var away = Beside(part, door + part.right * (3 + Geo.Rand(h, 3) * 3) - part.forward * (10 + Geo.Rand(h, 4) * 30));
                movers.Add(new Mover { go = go, to = away, speed = 1.35f, dieAt = Time.time + 30 });
                break;
            }
        }
    }

    /// While riding a train: the tiles along the next 2.5 km of track, wanted ahead of the player so they are built
    /// before the train gets there.
    readonly List<Vector3> rideAsk = new(); float rideAskAt;
    void AskAhead(Route r, float d) {
        if (Time.time < rideAskAt) return; rideAskAt = Time.time + .5f;
        var w = GbgWorld.I; foreach (var q in rideAsk) w.Want(q, false); rideAsk.Clear();
        for (float x = 0; x < 2500; x += 150) { var q = At(r, d + x); rideAsk.Add(q); w.Want(q); }
    }

    void ClearWaiting(Vehicle v) { foreach (var go in v.waiting) if (go) Destroy(go); v.waiting.Clear(); }

    void PaxGone(Vehicle v) => ClearWaiting(v);

    void MovePeople() {
        float dt = Time.deltaTime;
        for (int q = movers.Count - 1; q >= 0; q--) {
            var m = movers[q];
            if (!m.go) { movers.RemoveAt(q); continue; }
            var p = m.go.transform.position; var to = m.to; var flat = new Vector3(to.x - p.x, 0, to.z - p.z);
            bool done = flat.magnitude < .15f || Time.time > m.dieAt;
            if (!done) {
                var step = flat.normalized * Mathf.Min(flat.magnitude, m.speed * dt);
                m.go.transform.rotation = Quaternion.LookRotation(flat);
                // height without the bob kept apart: added to the last frame's height, the bob lifted people a few
                // centimetres a frame, metres into the air on a long walk
                if (float.IsNaN(m.y)) m.y = p.y;
                m.y = Mathf.Lerp(m.y, to.y, Mathf.Clamp01(step.magnitude / Mathf.Max(flat.magnitude, .01f)));
                var np = p + step; np.y = m.y + Mathf.Abs(Mathf.Sin(Time.time * 9 + q)) * .03f; // a slight bob in the step
                m.go.transform.position = np;
                continue;
            }
            m.arrive?.Invoke(); Destroy(m.go); movers.RemoveAt(q);
        }
    }
}
