using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// Sun, sky, fog and the street lights, driven by the timetable clock (Transit.clock) and today's date: the sun
/// stands where it does over Göteborg (57.7° N), so a December afternoon is dark by four and a June night never is.
/// Adapted from CityWalk's day/night cycle.
public class Sky : MonoBehaviour {
    public static Sky I;
    public float Night { get; private set; }
    public float Elevation { get; private set; } // degrees
    Light sun; Material skyMat; readonly Light[] lamps = new Light[12]; float nextPool;
    static readonly int Top = Shader.PropertyToID("_CitySkyTop"), Hor = Shader.PropertyToID("_CitySkyHor"), Gnd = Shader.PropertyToID("_CityGround"),
        Ind = Shader.PropertyToID("_CityIndoorAmb"), Nig = Shader.PropertyToID("_CityNight"), Hr = Shader.PropertyToID("_CityHour"),
        SD = Shader.PropertyToID("_CitySunDir"), SC = Shader.PropertyToID("_CitySunCol");
    // colours by sun elevation in degrees: night, blue hour, sunset, low sun, day
    static readonly (float el, Color top, Color hor, Color sun)[] Keys = {
        (-14, Hex("05070F"), Hex("0B1020"), Hex("8FA6D8")),
        (-6, Hex("0A1230"), Hex("2A2A48"), Hex("8FA6D8")),
        (-1, Hex("3E4F86"), Hex("E8956A"), Hex("FF8A48")),
        (5, Hex("4C78C0"), Hex("F0C09A"), Hex("FFB27A")),
        (14, Hex("5C8CD2"), Hex("C9DDF0"), Hex("FFE9C8")),
        (30, new Color(.36f, .55f, .85f), new Color(.74f, .82f, .9f), Hex("FFF4E2")),
    };
    static Color Hex(string h) { ColorUtility.TryParseHtmlString("#" + h, out var c); return c; }

    public void Init(Light s) {
        I = this; sun = s;
        var sh = Resources.Load<Shader>("CitySky"); if (sh) { skyMat = new Material(sh); skyMat.SetFloat("_Cloud", .45f); RenderSettings.skybox = skyMat; }
        for (int i = 0; i < lamps.Length; i++) {
            var l = new GameObject("street light " + i).AddComponent<Light>(); l.transform.SetParent(transform);
            l.type = LightType.Point; l.range = 20; l.color = Hex("FFC98A"); l.shadows = LightShadows.None; l.enabled = false; lamps[i] = l;
        }
        RenderSettings.ambientMode = AmbientMode.Trilight;
        Apply();
    }

    /// Local time in hours (0-24) and the day of the year, from the timetable clock (which may run past midnight).
    public static (float hour, int day) Now() {
        double c = Transit.I != null ? Transit.I.clock : 15 * 3600;
        int extra = (int)System.Math.Floor(c / 86400); float h = (float)(c - extra * 86400.0) / 3600f;
        return (h, (System.DateTime.Today.DayOfYear - 1 + extra) % 365 + 1);
    }

    /// Sun elevation and azimuth (degrees, azimuth clockwise from north) over Göteborg.
    public static (float el, float az) SunAt(float hour, int day) {
        const float lat = 57.71f, lon = 11.97f;
        bool summer = day > 86 && day < 302; // Swedish summer time, near enough
        float g = 2 * Mathf.PI / 365f * (day - 1 + (hour - 12) / 24);
        float eot = 229.18f * (.000075f + .001868f * Mathf.Cos(g) - .032077f * Mathf.Sin(g) - .014615f * Mathf.Cos(2 * g) - .040849f * Mathf.Sin(2 * g)); // minutes
        float decl = .006918f - .399912f * Mathf.Cos(g) + .070257f * Mathf.Sin(g) - .006758f * Mathf.Cos(2 * g) + .000907f * Mathf.Sin(2 * g);
        float solar = hour - (summer ? 2 : 1) + lon / 15f + eot / 60f; // hours
        float ha = (solar - 12) * 15 * Mathf.Deg2Rad, la = lat * Mathf.Deg2Rad;
        float sinEl = Mathf.Sin(la) * Mathf.Sin(decl) + Mathf.Cos(la) * Mathf.Cos(decl) * Mathf.Cos(ha);
        float el = Mathf.Asin(sinEl);
        float az = Mathf.Atan2(Mathf.Sin(ha), Mathf.Cos(ha) * Mathf.Sin(la) - Mathf.Tan(decl) * Mathf.Cos(la)) * Mathf.Rad2Deg + 180;
        return (el * Mathf.Rad2Deg, az);
    }

    void Update() { Apply(); if (Time.time > nextPool) { nextPool = Time.time + .25f; Pool(); } }

    void Apply() {
        var (hour, doy) = Now(); var (el, az) = SunAt(hour, doy); Elevation = el;
        int k = 0; while (k < Keys.Length - 2 && el > Keys[k + 1].el) k++;
        float f = Mathf.Clamp01(Mathf.InverseLerp(Keys[k].el, Keys[k + 1].el, el));
        Color top = Color.Lerp(Keys[k].top, Keys[k + 1].top, f), hor = Color.Lerp(Keys[k].hor, Keys[k + 1].hor, f), sc = Color.Lerp(Keys[k].sun, Keys[k + 1].sun, f);
        Night = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(2, -7, el)); // dark once the sun is past civil twilight
        float oc = Weather.Overcast, dark = 1 - .35f * Weather.Rain, fog = Weather.I ? Weather.I.fog : 0;
        // under cloud the sky goes grey and dimmer; in fog the top fades into the horizon
        float ga = top.grayscale, gh = hor.grayscale;
        top = Color.Lerp(top, new Color(ga * .95f + gh * .3f, ga * .98f + gh * .31f, ga * 1.02f + gh * .33f) * dark, oc);
        hor = Color.Lerp(hor, new Color(gh * .88f, gh * .91f, gh * .95f) * dark, oc);
        top = Color.Lerp(top, hor, fog * .85f);
        bool day = el > -4;
        var dir = new Vector3(Mathf.Sin(az * Mathf.Deg2Rad) * Mathf.Cos(el * Mathf.Deg2Rad), Mathf.Sin(el * Mathf.Deg2Rad), Mathf.Cos(az * Mathf.Deg2Rad) * Mathf.Cos(el * Mathf.Deg2Rad));
        if (day) { var d2 = dir; d2.y = Mathf.Max(d2.y, Mathf.Sin(4 * Mathf.Deg2Rad)); sun.transform.rotation = Quaternion.LookRotation(-d2.normalized); }
        else sun.transform.rotation = Quaternion.Euler(40, az + 180, 0); // the moon, more or less opposite
        sun.color = sc;
        sun.intensity = (day ? Mathf.Lerp(0, 1.35f, Mathf.InverseLerp(-4, 18, el)) : .12f) * (1 - .75f * oc);
        sun.shadowStrength = (day ? .9f : .5f) * (1 - .8f * oc);
        Shader.SetGlobalColor(Top, top.linear); Shader.SetGlobalColor(Hor, hor.linear);
        // the sky's ground half matches the fog, so the edge of the loaded city fades out
        Shader.SetGlobalColor(Gnd, Color.Lerp(hor * .92f, Hex("0A0B12"), Night).linear);
        Shader.SetGlobalFloat(Nig, Night); Shader.SetGlobalFloat(Hr, hour);
        Shader.SetGlobalColor(Ind, Color.Lerp(new Color(.5f, .48f, .45f), new Color(.40f, .35f, .30f), Night).linear * 1.2f);
        Shader.SetGlobalVector(SD, dir); Shader.SetGlobalColor(SC, (day ? (sc * Mathf.InverseLerp(-4, 6, el)).linear : new Color(.35f, .4f, .5f) * .4f) * (1 - oc));
        Shader.SetGlobalFloat("_CityOvercast", oc);
        RenderSettings.ambientSkyColor = Color.Lerp(top, hor, .45f) * Mathf.Lerp(.95f, 1.5f, Night) * (1 + .3f * oc);
        RenderSettings.ambientEquatorColor = Color.Lerp(hor * .72f, Hex("2A2A3C"), Night);
        RenderSettings.ambientGroundColor = Color.Lerp(new Color(.34f, .33f, .31f) * .6f, Hex("1A1820"), Night);
        RenderSettings.fogColor = Color.Lerp(hor, top, .15f);
        float near = Mathf.Lerp(350, 60, Mathf.Max(fog, Weather.Rain * .5f)), far = Mathf.Lerp(1500, 380, Mathf.Max(fog, Weather.Rain * .45f));
        RenderSettings.fogStartDistance = near; RenderSettings.fogEndDistance = far;
    }

    /// The nearest street lamps (ahead of the camera first) get real lights when it is dark or gloomy.
    void Pool() {
        var w = GbgWorld.I; var cam = Camera.main; if (!w || !cam) return;
        bool on = Mathf.Max(Night, Weather.Gloom) > .2f && (Interiors.I == null || Interiors.I.Where == null);
        if (!on) { foreach (var l in lamps) l.enabled = false; return; }
        var p = cam.transform.position; var fwd = cam.transform.forward; var cand = new List<(float d, Vector3 v)>();
        foreach (var v in w.Lamps()) { float d = (v - p).sqrMagnitude; if (d < 70 * 70) cand.Add((d * (Vector3.Dot(v - p, fwd) < -4 ? 3 : 1), v)); }
        cand.Sort((a, b) => a.d.CompareTo(b.d));
        float k = Mathf.Max(Night, Weather.Gloom);
        for (int i = 0; i < lamps.Length; i++) { bool use = i < cand.Count; lamps[i].enabled = use; if (use) { lamps[i].transform.position = cand[i].v; lamps[i].intensity = 15 * k; } }
    }
}

/// Göteborg weather: clear, cloudy, rain, fog or snow, picked by the month, held for a few hours of the clock,
/// blended in over half a minute. Feeds the sky, the wet streets (City/Lit), the rain or snow around the camera
/// and the sound. Y changes it. Adapted from CityWalk.
public class Weather : MonoBehaviour {
    public static Weather I; public enum Kind { Clear, Cloudy, Rain, Fog, Snow }
    public static readonly string[] Names = { "Klart", "Mulet", "Regn", "Dimma", "Snö" };
    public Kind kind; public bool chosen;
    public float overcast, rain, snowfall, fog, wet, snow, wind; float holdUntil; Mesh mesh; Material mat; Vector3 off; System.Random rng;
    AudioSource rainA, windA;
    public static float Overcast => I ? I.overcast : 0; public static float Rain => I ? I.rain : 0;
    public static float Gloom => I ? Mathf.Max(I.rain * .36f, Mathf.Max(I.fog * .28f, I.snowfall * .2f)) : 0;
    public static string Name => I ? Names[(int)I.kind] : "";

    // odds per month group, out of 100, for clear, cloudy, rain, fog and snow: Göteborg is grey and wet
    static readonly int[][] Odds = { new[] { 14, 36, 24, 10, 16 }, new[] { 34, 30, 24, 8, 4 }, new[] { 44, 30, 22, 4, 0 }, new[] { 20, 36, 32, 12, 0 } };
    static int Group(int day) => day < 60 || day > 334 ? 0 : day < 152 ? 1 : day < 244 ? 2 : 3;

    public void Init() {
        I = this; rng = new System.Random(System.Environment.TickCount);
        Roll(); Snap();
        const int N = 3600; var v = new Vector3[N * 4]; var u = new Vector2[N * 4]; var t = new int[N * 6]; var r = new System.Random(4);
        for (int i = 0; i < N; i++) {
            var s = new Vector3((float)r.NextDouble(), (float)r.NextDouble(), (float)r.NextDouble());
            for (int k = 0; k < 4; k++) { v[i * 4 + k] = s; u[i * 4 + k] = new(k > 1 ? 1 : 0, k == 1 || k == 2 ? 1 : 0); }
            int b = i * 4; t[i * 6] = b; t[i * 6 + 1] = b + 1; t[i * 6 + 2] = b + 2; t[i * 6 + 3] = b; t[i * 6 + 4] = b + 2; t[i * 6 + 5] = b + 3;
        }
        mesh = new Mesh { vertices = v, uv = u, triangles = t, bounds = new Bounds(Vector3.zero, Vector3.one * 5000) };
        var sh = Resources.Load<Shader>("CityPrecip"); if (sh) mat = new Material(sh) { renderQueue = 3030 };
        AudioSource S(string n, AudioClip c) { var g = new GameObject(n); g.transform.SetParent(transform); var a = g.AddComponent<AudioSource>(); a.clip = c; a.loop = true; a.volume = 0; a.spatialBlend = 0; a.Play(); return a; }
        rainA = S("rain", Synth.Rain()); windA = S("wind", Synth.Wind());
    }
    void Roll() {
        var o = Odds[Group(Sky.Now().day)]; int q = rng.Next(100); kind = Kind.Clear;
        for (int i = 0; i < o.Length; i++) { q -= o[i]; if (q < 0) { kind = (Kind)i; break; } }
        holdUntil = (float)(Transit.I != null ? Transit.I.clock : 0) / 3600f + 2.5f + (float)rng.NextDouble() * 4.5f;
    }
    public void Cycle() { chosen = true; kind = (Kind)(((int)kind + 1) % Names.Length); }
    void Targets(out float oc, out float ra, out float sf, out float fo, out float wi) {
        oc = kind switch { Kind.Clear => 0, Kind.Cloudy => .65f, Kind.Fog => .75f, _ => .9f };
        ra = kind == Kind.Rain ? .7f : 0; sf = kind == Kind.Snow ? 1 : 0; fo = kind == Kind.Fog ? 1 : 0;
        wi = kind == Kind.Rain ? .35f : kind == Kind.Snow ? .4f : kind == Kind.Cloudy ? .2f : .1f;
    }
    public void Snap() { Targets(out overcast, out rain, out snowfall, out fog, out wind); wet = rain > 0 ? 1 : 0; snow = snowfall; }

    void Update() {
        float dt = Time.deltaTime;
        if (!chosen && Transit.I != null && Transit.I.clock / 3600f > holdUntil) Roll();
        if (Controls.Down(Act.Weather)) Cycle();
        Targets(out var oc, out var ra, out var sf, out var fo, out var wi);
        overcast = Mathf.MoveTowards(overcast, oc, dt / 14); bool ready = overcast > oc - .3f;
        rain = Mathf.MoveTowards(rain, ready ? ra : 0, dt / 10); snowfall = Mathf.MoveTowards(snowfall, ready ? sf : 0, dt / 10);
        fog = Mathf.MoveTowards(fog, fo, dt / 16); wind = Mathf.MoveTowards(wind, wi, dt / 10);
        wet = Mathf.MoveTowards(wet, rain > .05f ? 1 : snow > .05f && snowfall < .05f ? .6f : 0, dt / (rain > .05f ? 18 : 75));
        snow = Mathf.MoveTowards(snow, snowfall > .1f ? 1 : 0, dt / (snowfall > .1f ? 45 : rain > .1f ? 20 : 80));
        Shader.SetGlobalFloat("_CityWet", wet); Shader.SetGlobalFloat("_CityRain", rain); Shader.SetGlobalFloat("_CitySnow", snow); Shader.SetGlobalFloat("_CityWind", 1 + wind * 3);
        bool inside = Interiors.I != null && Interiors.I.Where != null; float k = 1 - Mathf.Exp(-3 * dt);
        rainA.volume = Mathf.Lerp(rainA.volume, rain * (inside ? .18f : .5f), k); windA.volume = Mathf.Lerp(windA.volume, Mathf.Max(0, wind - .15f) * (inside ? .06f : .45f), k);
        bool sn = snowfall > rain; float amt = sn ? snowfall : rain; var cam = Camera.main; if (amt <= .01f || !cam || !mat || inside) return;
        var vel = sn ? new Vector3(.5f + wind, -1.5f, .3f) : new Vector3(wind * 2.4f, -11f, wind * 1.1f); off += vel * dt;
        Shader.SetGlobalVector("_PrecipOff", new Vector4(off.x, off.y, off.z, sn ? amt : amt * .95f)); Shader.SetGlobalVector("_PrecipVel", new Vector4(vel.x, vel.y, vel.z, sn ? 1 : 0));
        Shader.SetGlobalFloat("_PrecipNear", Transit.I != null && Transit.I.IsRiding ? 2.5f : .5f);
        Graphics.DrawMesh(mesh, Matrix4x4.identity, mat, 0, null, 0, null, false, false);
    }
}

/// Background sound made in code, so the build carries no audio files: the city's hum, birds by day, gulls near the
/// water, crickets on summer nights. Rain and wind are played by Weather. Adapted from CityWalk.
public class Ambience : MonoBehaviour {
    AudioSource city, birds, gulls, crick; float nextWater; float water;
    AudioSource S(AudioClip c) { var a = gameObject.AddComponent<AudioSource>(); a.clip = c; a.loop = true; a.volume = 0; a.playOnAwake = false; a.Play(); return a; }
    public void Init() { city = S(Synth.CityBed()); birds = S(Synth.Birds()); gulls = S(Synth.Gulls()); crick = S(Synth.Crickets()); }
    void Update() {
        var cam = Camera.main; if (!cam) return; var p = cam.transform.position;
        if (Time.time > nextWater) { // how much open water is around: 16 samples out to 120 m
            nextWater = Time.time + 1; int n = 0;
            for (int i = 0; i < 16; i++) { float a = i * Mathf.PI / 8, r = 40 + 80 * (i % 2); if (Ground.At(p.x + Mathf.Cos(a) * r, p.z + Mathf.Sin(a) * r) < .15f) n++; }
            water = n / 16f;
        }
        bool inside = Interiors.I != null && Interiors.I.Where != null; float night = Sky.I ? Sky.I.Night : 0, dry = 1 - Weather.Rain;
        var (_, day) = Sky.Now(); bool summer = day > 140 && day < 250;
        float k = 1 - Mathf.Exp(-3 * Time.deltaTime); void V(AudioSource a, float v) => a.volume = Mathf.Lerp(a.volume, v, k);
        V(city, inside ? .1f : .38f * (1 - .4f * night)); V(birds, inside ? 0 : .3f * (1 - night) * dry * (summer ? 1 : .35f));
        V(gulls, inside ? 0 : .45f * Mathf.Clamp01(water * 2.5f) * (1 - night) * dry); V(crick, inside || !summer ? 0 : .25f * night * dry);
    }
}

/// Procedural sound loops (from CityWalk).
public static class Synth {
    const int R = 22050;
    static AudioClip Make(string n, float sec, System.Func<int, float> f, int fade = 2000) {
        int N = (int)(sec * R); var d = new float[N + fade]; for (int i = 0; i < d.Length; i++) d[i] = f(i);
        var o = new float[N]; for (int i = 0; i < N; i++) o[i] = d[i]; for (int i = 0; i < fade; i++) { float k = i / (float)fade; o[i] = d[i] * k + d[N + i] * (1 - k); }
        var c = AudioClip.Create(n, N, 1, R, false); c.SetData(o, 0); return c;
    }
    public static AudioClip Rain() { var r = new System.Random(5); float a = 0, b = 0, drop = 0; return Make("rain", 7, i => { float w = (float)r.NextDouble() * 2 - 1; a += (w - a) * .55f; b += (w - b) * .04f; if (r.NextDouble() < .004) drop = (float)r.NextDouble() * .35f; drop *= .93f; return (a - b) * .22f + b * .5f + drop * w; }, 6000); }
    public static AudioClip Wind() { var r = new System.Random(6); float a = 0, b = 0; return Make("wind", 11, i => { float t = i / (float)R; float w = (float)r.NextDouble() * 2 - 1; float g = .5f + .3f * Mathf.Sin(t * 2 * Mathf.PI / 11 * 3) + .2f * Mathf.Sin(t * 2 * Mathf.PI / 11 * 7); a += (w - a) * (.02f + .05f * g); b += (a - b) * .2f; return b * 2.6f * g; }, 8000); }
    public static AudioClip CityBed() { var r = new System.Random(2); float a = 0, b = 0; return Make("city", 12, i => { float t = i / (float)R; float w = (float)r.NextDouble() * 2 - 1; a += (w - a) * .012f; b += (w - b) * .11f; float sw = .6f + .25f * Mathf.Sin(t * 2 * Mathf.PI / 6) + .15f * Mathf.Sin(t * 2 * Mathf.PI / 4); return a * 2.6f * sw + b * .05f; }, 8000); }
    public static AudioClip Crickets() => Make("crickets", 4, i => { float t = i / (float)R; float g = Mathf.Clamp01(Mathf.Sin(t * 2 * Mathf.PI * 1.5f) * 2 - .6f) * (.5f + .5f * Mathf.Sin(t * 2 * Mathf.PI * 32)); return Mathf.Sin(t * 2 * Mathf.PI * 4200) * g * .06f; }, 200);
    public static AudioClip Birds() {
        var r = new System.Random(3); int N = 14 * R; var o = new float[N];
        for (int k = 0; k < 26; k++) {
            int s = r.Next(N - R); int n = r.Next(2, 6); float f = 2300 + r.Next(2400);
            for (int j = 0; j < n; j++) {
                int st = s + j * (1500 + r.Next(900)), len = 900 + r.Next(900); float f0 = f + r.Next(-200, 200), f1 = f + r.Next(-700, 900), v = .05f + .12f * (float)r.NextDouble(), ph = 0;
                for (int i = 0; i < len && st + i < N; i++) { float q = i / (float)len; ph += 2 * Mathf.PI * Mathf.Lerp(f0, f1, q) / R; o[st + i] += Mathf.Sin(ph) * Mathf.Sin(q * Mathf.PI) * v; }
            }
        }
        var c = AudioClip.Create("birds", N, 1, R, false); c.SetData(o, 0); return c;
    }
    public static AudioClip Gulls() {
        var r = new System.Random(22); int N = 18 * R; var o = new float[N];
        for (int k = 0; k < 11; k++) {
            int s = r.Next(N - 2 * R); int n = r.Next(1, 4); float base0 = 1250 + r.Next(500); float v = .25f + .22f * (float)r.NextDouble();
            for (int j = 0; j < n; j++) {
                int st = s + j * (int)(R * (.28f + .12f * (float)r.NextDouble())); int len = (int)(R * (.22f + .1f * (float)r.NextDouble())); float ph = 0;
                for (int i = 0; i < len && st + i < N; i++) {
                    float q = i / (float)len; float f = base0 * (1.25f - .45f * q) * (1 + .02f * Mathf.Sin(i * .02f)); ph += 2 * Mathf.PI * f / R;
                    float env = Mathf.Sin(Mathf.Min(1, q * 6) * Mathf.PI * .5f) * Mathf.Pow(1 - q, 1.4f);
                    o[st + i] += (Mathf.Sin(ph) + .45f * Mathf.Sin(2 * ph + .4f) + .25f * Mathf.Sign(Mathf.Sin(3 * ph))) * .5f * env * v;
                }
            }
        }
        var c = AudioClip.Create("gulls", N, 1, R, false); c.SetData(o, 0); return c;
    }
}
