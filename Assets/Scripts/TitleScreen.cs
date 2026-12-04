using UnityEngine;
using UnityEngine.InputSystem;

/// Title screen and pause menu: a slow flight around the river at Lilla Bommen behind a menu of places to start
/// from. Shown at launch (unless -notitle) while the first tiles build; Esc brings it back as a pause menu.
public class TitleScreen : MonoBehaviour {
    public static TitleScreen I;
    public static bool Open => I != null && I.open;
    bool open = true, started; float t0, fade = 1; int hover = -1;
    Vector3 centre;
    GUIStyle title, sub, item, itemHi, foot, label;
    Texture2D grad, line;

    void Awake() { I = this; }

    void Start() {
        var w = GbgWorld.I;
        centre = Geo.World(GbgWorld.Places[5].lat, GbgWorld.Places[5].lon);
        t0 = Time.time;
        grad = new Texture2D(256, 1, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        for (int x = 0; x < 256; x++) { float a = Mathf.Lerp(.86f, 0, Mathf.SmoothStep(0, 1, x / 255f)); grad.SetPixel(x, 0, new Color(.02f, .05f, .1f, a)); }
        grad.Apply();
        line = Texture2D.whiteTexture;
    }

    /// Back to the menu (Esc while walking).
    public void Show() {
        if (open) return;
        open = true; t0 = Time.time; var w = GbgWorld.I; w.player.frozen = true;
        centre = w.player.transform.position; // fly around where you were
    }

    /// Leave the menu and start walking at place k (or where you were, k < 0).
    public void Begin(int k) {
        var w = GbgWorld.I; open = false; fade = 1;
        var cam = w.player.cam; cam.transform.localPosition = new Vector3(0, 1.64f, 0); cam.transform.localRotation = Quaternion.identity;
        if (k >= 0) w.GoTo(k); else w.player.frozen = false;
        started = true;
    }

    void Update() {
        var kb = Keyboard.current; var w = GbgWorld.I;
        if (w == null || !w.Ready) return;
        if (!open) {
            if (kb != null && kb.escapeKey.wasPressedThisFrame && !(Transit.I != null && Transit.I.IsRiding) && !(Interiors.I != null && Interiors.I.Where != null)) Show();
            return;
        }
        Cursor.lockState = CursorLockMode.None;
        if (kb == null) return;
        if (kb.enterKey.wasPressedThisFrame || kb.spaceKey.wasPressedThisFrame) Begin(started ? -1 : 0);
        else if (started && kb.escapeKey.wasPressedThisFrame) Begin(-1);
        for (int k = 0; k < GbgWorld.Places.Length && k < 10; k++) if (kb[k == 9 ? Key.Digit0 : (Key)((int)Key.Digit1 + k)].wasPressedThisFrame) Begin(k);
    }

    void LateUpdate() {
        if (!open) return;
        var w = GbgWorld.I; if (w == null || w.player == null) return;
        // the player stands at the centre so the streamer loads the tiles around it; the camera circles above
        if (!started) { w.player.frozen = true; var p = w.player.transform.position; if ((new Vector2(p.x - centre.x, p.z - centre.z)).sqrMagnitude > 1) w.player.Teleport(new Vector3(centre.x, Ground.Land(centre.x, centre.z) + 1, centre.z), 0); }
        float a = (Time.time - t0) * 2.2f + 200, r = 430, hgt = 135 + 15 * Mathf.Sin((Time.time - t0) * .05f);
        var c = new Vector3(centre.x, Ground.Land(centre.x, centre.z), centre.z);
        var eye = c + new Vector3(Mathf.Sin(a * Mathf.Deg2Rad) * r, hgt, Mathf.Cos(a * Mathf.Deg2Rad) * r);
        var cam = w.player.cam.transform;
        cam.position = eye; cam.rotation = Quaternion.LookRotation(c + Vector3.up * 25 - eye);
    }

    void Styles() {
        if (title != null) return;
        var white = Color.white;
        title = new GUIStyle(GUI.skin.label) { fontSize = 92, fontStyle = FontStyle.Bold }; title.normal.textColor = white;
        sub = new GUIStyle(GUI.skin.label) { fontSize = 21, wordWrap = true }; sub.normal.textColor = new Color(.86f, .9f, .96f);
        label = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold }; label.normal.textColor = new Color(.98f, .8f, .25f);
        item = new GUIStyle(GUI.skin.label) { fontSize = 22 }; item.normal.textColor = new Color(.92f, .94f, .98f);
        itemHi = new GUIStyle(item) { fontStyle = FontStyle.Bold }; itemHi.normal.textColor = white;
        foot = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true }; foot.normal.textColor = new Color(.8f, .84f, .9f, .9f);
    }

    void Shadow(Rect r, string s, GUIStyle st, float off = 2) {
        var c = st.normal.textColor; st.normal.textColor = new Color(0, 0, 0, .55f * c.a);
        GUI.Label(new Rect(r.x + off, r.y + off, r.width, r.height), s, st); st.normal.textColor = c; GUI.Label(r, s, st);
    }

    void OnGUI() {
        if (!open) {
            if (fade > 0) { fade -= Time.unscaledDeltaTime * 1.5f; GUI.color = new Color(1, 1, 1, Mathf.Clamp01(fade)); }
            else return;
        }
        GUI.depth = -10; Styles();
        float W = Screen.width, H = Screen.height, s = Mathf.Clamp(H / 900f, .7f, 1.6f);
        var m = GUI.matrix; GUI.matrix = Matrix4x4.Scale(new Vector3(s, s, 1)); W /= s; H /= s;
        var keep = GUI.color;
        GUI.DrawTexture(new Rect(0, 0, 820, H), grad);
        GUI.color = new Color(0, 0, 0, .35f * keep.a); GUI.DrawTexture(new Rect(0, H - 54, W, 54), line); GUI.color = keep;

        float x = 84, y = H * .14f;
        Shadow(new Rect(x - 4, y, 900, 110), "GÖTEBORG", title, 3);
        // the city's colours: blue and gold
        GUI.color = new Color(.12f, .38f, .78f, keep.a); GUI.DrawTexture(new Rect(x, y + 112, 170, 6), line);
        GUI.color = new Color(.98f, .78f, .18f, keep.a); GUI.DrawTexture(new Rect(x + 170, y + 112, 90, 6), line); GUI.color = keep;
        Shadow(new Rect(x, y + 132, 560, 60), "The city rebuilt from open data. Walk the streets, ride the trams and buses, step into the shops.", sub);

        y += 230;
        var w = GbgWorld.I;
        if (w == null || !w.Ready) {
            int dots = (int)(Time.time * 2) % 4;
            Shadow(new Rect(x, y, 600, 30), "Building the city" + new string('.', dots), item);
            GUI.matrix = m; GUI.color = Color.white; return;
        }
        Shadow(new Rect(x, y, 400, 22), started ? "PAUSED" : "START AT", label);
        y += 30;
        var mouse = Event.current.mousePosition; int now = -1;
        int n = GbgWorld.Places.Length + (started ? 1 : 0);
        for (int k = 0; k < n; k++) {
            bool resume = started && k == 0; int place = started ? k - 1 : k;
            string text = resume ? "Continue" : GbgWorld.Places[place].name;
            string key = resume ? "Esc" : ((place + 1) % 10).ToString();
            var r = new Rect(x - 14, y + k * 38, 360, 36);
            bool hi = r.Contains(mouse); if (hi) now = k;
            if (hi || (k == 0 && hover < 0)) { GUI.color = new Color(1, 1, 1, .1f * keep.a); GUI.DrawTexture(r, line); GUI.color = new Color(.98f, .78f, .18f, keep.a); GUI.DrawTexture(new Rect(r.x, r.y + 6, 4, 24), line); GUI.color = keep; }
            Shadow(new Rect(x + 6, r.y + 4, 40, 30), key, foot);
            Shadow(new Rect(x + 46, r.y + 2, 300, 34), text, hi ? itemHi : item);
            if (open && Event.current.type == EventType.MouseDown && Event.current.button == 0 && hi) { Event.current.Use(); Begin(resume ? -1 : place); }
        }
        hover = now;
        float qy = y + n * 38 + 14;
        var qr = new Rect(x - 14, qy, 360, 34);
        Shadow(new Rect(x + 46, qy + 2, 300, 30), "Quit", qr.Contains(mouse) ? itemHi : item);
        if (open && Event.current.type == EventType.MouseDown && qr.Contains(mouse)) { Event.current.Use(); Application.Quit(); }

        Shadow(new Rect(30, H - 44, W - 60, 40),
            "Enter to start · 1–0 pick a place · in the city: WASD move, Shift run, V fly, E board a tram or bus or enter a shop, Esc menu        " +
            "Map data © OpenStreetMap contributors (ODbL) · Elevation: Göteborgs Stad (CC0), Terrain Tiles (Mapzen, incl. Copernicus EU-DEM)", foot, 1);
        GUI.matrix = m; GUI.color = Color.white;
    }
}
