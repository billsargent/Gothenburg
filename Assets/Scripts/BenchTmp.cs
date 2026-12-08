using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;

/// TEMPORARY bench: runs only with -bench. Rides a tram at Brunnsparken, then views the spots the route audit flagged.
public class BenchTmp : MonoBehaviour {
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot() { if (System.Environment.CommandLine.Contains("-bench")) new GameObject("bench").AddComponent<BenchTmp>(); }

    string dir; StreamWriter log;
    IEnumerator Start() {
        dir = Path.Combine(Application.dataPath, "..", "AgentScripts"); Directory.CreateDirectory(dir);
        log = new StreamWriter(Path.Combine(dir, "log.txt")) { AutoFlush = true };
        Screen.SetResolution(1600, 900, FullScreenMode.Windowed);
        Application.logMessageReceived += (m, st, ty) => { if (m.StartsWith("origin moved")) log.WriteLine(m); if (ty is LogType.Error or LogType.Exception) log.WriteLine($"{ty}: {m}\n{st}"); };
        var w = GbgWorld.I; while (!w.Ready) yield return null;
        var tr = Transit.I;
        // the title screen over the river, then start at Brunnsparken
        yield return new WaitForSeconds(3);
        TitleScreen.I.Begin(0); yield return null; while (w.player.frozen) yield return null; while (w.Busy) yield return null; yield return new WaitForSeconds(2);
        yield return Shot("start_brunnsparken");
        var tf = Object.FindFirstObjectByType<Traffic>();
        tr.clock = 12 * 3600; Weather.I.kind = Weather.Kind.Clear; Weather.I.chosen = true; Weather.I.Snap();
        // floating origin: far places move the origin, coming back moves it again, a long ride crosses it
        foreach (var (n, x, z) in new[] { ("angered", 4300f, 9800f), ("saltholmen", -7799f, -4857f), ("brunnsparken", -23f, -17f) }) {
            yield return View(w, "origin_" + n, x, z, 0, 30, 25);
            var pp = w.player.transform.position;
            log.WriteLine($"{n}: unity {pp.x:0},{pp.z:0} world {pp.x + Origin.Offset.x:0},{pp.z + Origin.Offset.y:0} offset {Origin.Offset} tiles {w.Loaded} land {Ground.Land(pp.x, pp.z):0.0} street '{w.Street}' live {tr.Live().Count()}");
        }
        w.GoTo(0); yield return new WaitForSeconds(1); while (w.player.frozen || w.Busy) yield return null; yield return new WaitForSeconds(2);
        yield return Ride(w, tr, v => v.mode == "tram", 12, 100, "ride");
        { var pp = w.player.transform.position; log.WriteLine($"after ride: world {pp.x + Origin.Offset.x:0},{pp.z + Origin.Offset.y:0} offset {Origin.Offset} cars {Object.FindFirstObjectByType<Traffic>().Count}"); }
        yield return Shot("origin_after_ride");
        log.WriteLine("perf " + string.Join(", ", TileBuilder.Slowest.Select(kv => $"{kv.Key} {kv.Value:0}")));
        log.WriteLine("done"); log.Close();
        Application.Quit();
    }

    IEnumerator Ride(GbgWorld w, Transit tr, System.Func<(string mode, string line, string dest, Vector3 pos, int atStop), bool> want, float speed, float maxSeconds, string tag) {
        float t0 = Time.time; tr.timeScale = 12; bool boarded = false;
        while (Time.time - t0 < 120 && !boarded) {
            var p = w.player.transform.position;
            foreach (var v in tr.Live().ToList()) {
                if (!want(v) || v.atStop < 0 || (v.pos - p).magnitude > 400) continue;
                tr.timeScale = 1;
                w.player.Teleport(GbgWorld.FindGround(v.pos + new Vector3(2.5f, 0, 0)), 0); yield return null; yield return null;
                log.WriteLine($"{tag}: found {v.mode} {v.line} to {v.dest} at stop, player {(w.player.transform.position - v.pos).magnitude:0.0} m away, hint '{tr.Hint}'");
                boarded = tr.TryBoard();
                log.WriteLine($"{tag}: boarded {boarded}");
                break;
            }
            yield return null;
        }
        if (!boarded) { tr.timeScale = 1; log.WriteLine($"{tag}: no vehicle boarded"); yield break; }
        yield return new WaitForSeconds(2); yield return Shot(tag + "_aboard");
        tr.timeScale = speed; float r0 = Time.time, next = 0; int shot = 0;
        while (tr.IsRiding && Time.time - r0 < maxSeconds && tr.RideStop != "Mölnlycke resecentrum") {
            if (Time.time - r0 >= next) {
                next += 15; var p = w.player.transform.position;
                log.WriteLine($"{tag} t={Time.time - r0:0}s pos {p.x:0},{p.y:0.0},{p.z:0} ground {Ground.At(p.x, p.z):0.0} '{tr.RideInfo}' tiles {w.Loaded} fps {1 / Time.smoothDeltaTime:0}");
                if (shot < 3 && Time.time - r0 > 20 * (shot + 1)) { yield return Shot($"{tag}_ride{shot++}"); }
            }
            yield return null;
        }
        tr.timeScale = 1;
        var e = w.player.transform.position;
        log.WriteLine($"{tag}: ride ended (riding {tr.IsRiding}) at {e.x:0},{e.z:0}, street '{w.Street}', after {Time.time - r0:0}s");
        tr.GetOff(); yield return new WaitForSeconds(3);
        yield return Shot(tag + "_off");
        log.WriteLine($"{tag}: off at {w.player.transform.position}, ground {Ground.At(w.player.transform.position.x, w.player.transform.position.z):0.0}");
    }

    // fronts of two live vehicles heading the same way closer than a section's length
    static int Overlaps(Transit tr) {
        var vs = tr.Live().ToList(); int n = 0;
        var tfs = tr.GetComponentsInChildren<Transform>().Where(t => t.parent == tr.transform).ToList();
        for (int a = 0; a < vs.Count; a++) for (int b = a + 1; b < vs.Count; b++) if ((vs[a].pos - vs[b].pos).sqrMagnitude < 6 * 6) n++;
        return n;
    }

    // tram or bus sections with a car's centre inside them
    int CarsInTransit(Transit tr, Traffic tf) {
        var cars = (System.Collections.IList)typeof(Traffic).GetField("cars", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(tf);
        var parts = tr.GetComponentsInChildren<Transform>().Where(t => t.parent != null && t.parent.parent == tr.transform && (t.parent.name.StartsWith("tram") || t.parent.name.StartsWith("bus"))).ToList(); int n = 0;
        foreach (var c in cars) {
            var p = (Vector3)c.GetType().GetField("pos").GetValue(c);
            foreach (var t in parts) { var rel = t.position - p; if (Mathf.Abs(Vector3.Dot(rel, t.forward)) < 6 && Mathf.Abs(Vector3.Dot(rel, t.right)) < 1.6f && Mathf.Abs(rel.y) < 3) {
                    n++; var cf = (Vector3)c.GetType().GetField("fwd").GetValue(c); float cv = (float)c.GetType().GetField("v").GetValue(c);
                    log.WriteLine($"   car in {t.parent.name} at {p.x:0},{p.z:0}: angle {Vector3.Angle(cf, t.forward):0}, car speed {cv:0.0}, car {Vector3.Dot(-rel, t.forward):0.0} m along, {Vector3.Dot(-rel, t.right):0.0} m to the side");
                    break;
                } }
        }
        return n;
    }

    IEnumerator RideWatch(GbgWorld w, Transit tr, System.Func<(string mode, string line, string dest, Vector3 pos, int atStop), bool> want, float seconds, string tag) {
        float t0 = Time.time; bool boarded = false;
        while (Time.time - t0 < 120 && !boarded) {
            var p = w.player.transform.position;
            foreach (var v in tr.Live().ToList()) {
                if (!want(v) || v.atStop < 0 || (v.pos - p).magnitude > 400) continue;
                w.player.Teleport(GbgWorld.FindGround(v.pos + new Vector3(2.5f, 0, 0)), 0); yield return null; yield return null;
                boarded = tr.TryBoard(); log.WriteLine($"{tag}: boarded {boarded} {v.mode} {v.line} to {v.dest}"); break;
            }
            yield return null;
        }
        if (!boarded) { log.WriteLine($"{tag}: none boarded"); yield break; }
        var last = w.player.transform.position; float maxV = 0, r0 = Time.time, stopT = -1; int jumps = 0, held = tr.HeldFrames, shot = 0; string stop = null;
        while (tr.IsRiding && Time.time - r0 < seconds) {
            yield return null;
            var p = w.player.transform.position; float sp = (p - last).magnitude / Mathf.Max(Time.deltaTime, 1e-4f); last = p;
            maxV = Mathf.Max(maxV, sp); if (sp > 22) { jumps++; log.WriteLine($"{tag}: jump {sp:0} m/s at {p.x:0},{p.z:0} t={Time.time - r0:0}"); }
            string info = tr.RideInfo; string at = info.Contains("Hållplats: ") ? info.Substring(info.IndexOf("Hållplats: ") + 11) : null;
            if (at != stop) { if (stop != null) log.WriteLine($"{tag}: stood at {stop} {Time.time - stopT:0} s"); stop = at; stopT = Time.time; }
            if (shot < 3 && Time.time - r0 > 60 * (shot + 1)) { yield return Shot($"{tag}_{shot++}"); last = w.player.transform.position; }
        }
        log.WriteLine($"{tag}: {Time.time - r0:0} s, top speed {maxV:0.0} m/s, jumps {jumps}, frames held at red {tr.HeldFrames - held}, '{tr.RideInfo}'");
        tr.GetOff(); yield return new WaitForSeconds(2);
    }

    IEnumerator View(GbgWorld w, string name, float wx, float wz, float yaw, float up, float down) {
        float x = wx - Origin.Offset.x, z = wz - Origin.Offset.y;
        w.player.frozen = false;
        w.player.Teleport(new Vector3(x, Ground.Land(x, z) + 2, z), yaw);
        float t0 = Time.time; yield return null;
        while ((!w.IsLoaded(w.player.transform.position) || w.Busy) && Time.time - t0 < 60) yield return null;
        yield return new WaitForSeconds(1.5f);
        w.player.frozen = true; x = wx - Origin.Offset.x; z = wz - Origin.Offset.y; // the origin may have moved meanwhile
        w.player.Teleport(new Vector3(x, Ground.Land(x, z) + up, z), yaw);
        w.player.cam.transform.localRotation = Quaternion.Euler(down, 0, 0);
        log.WriteLine($"{name}: at {x},{z} land {Ground.Land(x, z):0.0}");
        yield return Shot(name);
        w.player.frozen = false;
    }

    IEnumerator FollowBus(GbgWorld w, Vector3 near, string tag) {
        w.player.frozen = false; w.player.Teleport(new Vector3(near.x, Ground.Land(near.x, near.z) + 2, near.z), 0);
        float t0 = Time.time; yield return null;
        while ((!w.IsLoaded(w.player.transform.position) || w.Busy) && Time.time - t0 < 60) yield return null;
        Transit.I.timeScale = 1; float t1 = Time.time; bool found = false;
        while (Time.time - t1 < 40 && !found) {
            foreach (var v in Transit.I.Live().ToList()) if (v.mode == "bus" && (v.pos - near).magnitude < 600) { found = true; break; }
            if (!found) { Transit.I.timeScale = 20; yield return null; }
        }
        Transit.I.timeScale = 1;
        for (int k = 0; k < 4 && found; k++) {
            var bus = Transit.I.Live().Where(v => v.mode == "bus").OrderBy(v => (v.pos - near).sqrMagnitude).FirstOrDefault();
            var f = Quaternion.Euler(0, 0, 0) * Vector3.forward; // camera behind-left of the bus, looking along it
            var parts = Transit.I.GetComponentsInChildren<Transform>().Where(x => x.name.StartsWith("bus")).OrderBy(x => (x.position - bus.pos).sqrMagnitude).FirstOrDefault();
            if (parts == null) break; f = parts.forward;
            // from 8 m off its left side, a little ahead of the middle, at eye height, looking at it
            var sideL = -Vector3.Cross(Vector3.up, f).normalized; var cp = parts.position + sideL * 8 + f * 1.5f;
            var look = parts.position - cp;
            w.player.frozen = true; w.player.Teleport(new Vector3(cp.x, parts.position.y, cp.z), Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg);
            w.player.cam.transform.localRotation = Quaternion.Euler(4, 0, 0);
            log.WriteLine($"{tag}{k}: bus {bus.line} at {bus.pos} stop {bus.atStop}");
            yield return Shot($"{tag}{k}"); w.player.frozen = false;
            yield return new WaitForSeconds(6);
        }
    }

    IEnumerator NearCar(GbgWorld w, string tag) {
        var cars = GameObject.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None).Where(r => r.name.StartsWith("car ")).ToList();
        var pl = w.player.transform.position;
        var c = cars.OrderBy(r => (r.transform.position - pl).sqrMagnitude).FirstOrDefault();
        if (c == null) { log.WriteLine("no car"); yield break; }
        var f = c.transform.forward; var cp = c.transform.position + f * 7 + Vector3.Cross(Vector3.up, f) * 4;
        w.player.frozen = true; w.player.Teleport(new Vector3(cp.x, c.transform.position.y + .2f, cp.z), Mathf.Atan2(-f.x - .5f * Vector3.Cross(Vector3.up, f).x, -f.z - .5f * Vector3.Cross(Vector3.up, f).z) * Mathf.Rad2Deg);
        w.player.cam.transform.localRotation = Quaternion.Euler(8, 0, 0);
        yield return Shot(tag); w.player.frozen = false;
    }

    IEnumerator Signal(GbgWorld w, string tag) {
        var pl = w.player.transform.position;
        var poles = GameObject.FindObjectsByType<MeshFilter>(FindObjectsSortMode.None).Where(r => r.name.StartsWith("signal pole")).ToList();
        log.WriteLine($"signal poles shown: {poles.Count}");
        var s = poles.OrderBy(r => (r.name.EndsWith("arrows") ? 0 : 1e6f) + (r.transform.position - pl).sqrMagnitude).FirstOrDefault();
        if (s == null) yield break;
        var f = s.transform.forward; var cp = s.transform.position + f * 14 + Vector3.Cross(Vector3.up, f) * 3;
        w.player.frozen = true; w.player.Teleport(new Vector3(cp.x, s.transform.position.y + .2f, cp.z), Mathf.Atan2(-f.x, -f.z) * Mathf.Rad2Deg - 10);
        w.player.cam.transform.localRotation = Quaternion.Euler(-6, 0, 0);
        yield return Shot(tag); yield return new WaitForSeconds(20); yield return Shot(tag + "2"); w.player.frozen = false;
    }

    // StopAhead from 20 m before each head near the player: the distance while the head is red, else infinity
    static string HeadTest(Traffic tf, Vector3 near) {
        var g = typeof(Traffic).GetField("g", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(tf);
        var sigs = (System.Collections.IList)g.GetType().GetField("signals").GetValue(g);
        int tested = 0, red = 0; var sb = new System.Text.StringBuilder();
        foreach (var sg in sigs) {
            var sp = (Vector3)sg.GetType().GetField("p").GetValue(sg); if ((sp - near).sqrMagnitude > 300 * 300) continue;
            var heads = (System.Collections.IList)sg.GetType().GetField("heads").GetValue(sg);
            foreach (var h in heads) {
                var t = h.GetType(); var e = t.GetField("Item2").GetValue(h); var line = (Vector3)t.GetField("Item3").GetValue(h);
                var dir = (Vector3)e.GetType().GetField("dir").GetValue(e);
                float got = tf.StopAhead(line - dir * 20, dir, 45); tested++; if (!float.IsInfinity(got)) red++;
                if (tested <= 4) sb.Append($" {got:0.0}");
            }
        }
        return $"head test: {tested} heads, {red} red now, first:{sb}";
    }

    static string Probe(Transit tr, Traffic tf) {
        var live = (System.Collections.IDictionary)typeof(Transit).GetField("live", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(tr);
        var sb = new System.Text.StringBuilder(); int n = 0, fin = 0;
        foreach (var v in live.Values) {
            var parts = (Transform[])v.GetType().GetField("parts").GetValue(v); var r = (Transit.Route)v.GetType().GetField("r").GetValue(v);
            var front = parts[0]; var f = front.forward; f.y = 0; var tip = front.position + front.forward * (r.sectionLen * .5f);
            float line = tf.StopAhead(tip, f, 200); n++; if (!float.IsInfinity(line)) fin++;
            if (n <= 6) sb.Append($"   {r.mode} {r.line} at {tip.x:0},{tip.z:0} heading {f.x:0.0},{f.z:0.0}: red line in {line:0} m, d {v.GetType().GetField("d").GetValue(v)}\n");
        }
        return $"   live {n}, red line within 200 m for {fin}\n" + sb;
    }

    IEnumerator Shot(string name) {
        yield return new WaitForSeconds(.5f); yield return new WaitForEndOfFrame();
        ScreenCapture.CaptureScreenshot(Path.Combine(dir, name + ".png")); yield return null; yield return null;
    }
}
