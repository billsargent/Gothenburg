using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

/// Going into businesses. E at a shop door builds a room for that kind of place (café tables, supermarket aisles,
/// clothes racks, hairdresser chairs, hotel lobby, church pews...) well below the street at the same spot,
/// moves the player into it, and E at the inside door brings them back out onto the pavement.
public class Interiors : MonoBehaviour {
    public static Interiors I;
    public const float Depth = -60; // rooms sit far below the terrain so the street never shows through
    public bool Claims => near != null || inside != null; // E belongs to a door now, not to boarding
    public string Hint { get; private set; } = "";
    public string Where => inside?.name;

    TileBuilder.Door near, inside; GameObject room; Vector3 exitAt;
    void Awake() { I = this; }

    void Update() {
        var w = GbgWorld.I; if (w == null || !w.Ready || !w.player || w.player.frozen) { Hint = ""; near = null; return; }
        if (Transit.I != null && Transit.I.IsRiding) { Hint = ""; near = null; return; }
        var kb = Keyboard.current; bool e = kb != null && kb.eKey.wasPressedThisFrame;
        var p = w.player.transform.position;
        if (inside != null && p.y > Depth + 20) { Cleanup(); return; } // left by teleport (number keys)
        if (inside != null) {
            bool atDoor = (p - exitAt).sqrMagnitude < 2.0f * 2.0f;
            Hint = atDoor ? "E: go out" : "";
            if (atDoor && e) Exit();
            return;
        }
        near = null; float bd = 2.3f * 2.3f;
        foreach (var d in w.Doors()) {
            float dx = d.pos.x - p.x, dz = d.pos.z - p.z, dd = dx * dx + dz * dz;
            if (dd < bd && Mathf.Abs(d.pos.y - p.y) < 2.5f) { bd = dd; near = d; }
        }
        Hint = near != null ? $"E: go into {near.name}" : "";
        if (near != null && e) Enter(near);
    }

    public void Enter(TileBuilder.Door d) {
        var w = GbgWorld.I; inside = d; near = null;
        var f = -d.n.normalized; // into the building
        var o = new Vector3(d.pos.x, Depth, d.pos.z);
        room = Build(d, o, f, out var spawn);
        exitAt = spawn - new Vector3(f.x, 0, f.y) * .9f;
        w.player.indoors = true;
        w.player.Teleport(spawn + Vector3.up * .05f, Mathf.Atan2(f.x, f.y) * Mathf.Rad2Deg);
        if (w.sun) w.sun.enabled = false;
    }

    void Cleanup() {
        var w = GbgWorld.I; inside = null; Hint = "";
        if (room) Destroy(room);
        if (w.sun) w.sun.enabled = true;
        w.player.indoors = false;
    }

    public void Exit() {
        var w = GbgWorld.I; var d = inside; Cleanup();
        w.player.Teleport(GbgWorld.FindGround(d.pos + new Vector3(d.n.x, 0, d.n.y) * .4f), Mathf.Atan2(d.n.x, d.n.y) * Mathf.Rad2Deg);
    }

    // ================================================================ rooms
    enum Cat { Food, Bar, Grocery, Fashion, Salon, Hotel, Worship, Gallery, Gym, Cinema, Shop, Office }

    static Cat CatOf(string kind) {
        string k = kind[..kind.IndexOf('=')], v = kind[(kind.IndexOf('=') + 1)..];
        switch (v) {
            case "restaurant": case "fast_food": case "cafe": case "food_court": case "ice_cream": case "bakery": case "confectionery": case "pastry": case "deli": return Cat.Food;
            case "pub": case "bar": case "nightclub": case "biergarten": return Cat.Bar;
            case "supermarket": case "convenience": case "kiosk": case "greengrocer": case "alcohol": case "beverages": case "chemist": case "pharmacy": case "variety_store": return Cat.Grocery;
            case "clothes": case "shoes": case "boutique": case "jewelry": case "bag": case "fashion_accessories": case "sports": case "outdoor": case "second_hand": case "watches": return Cat.Fashion;
            case "hairdresser": case "beauty": case "tattoo": case "massage": case "nails": case "cosmetics": case "perfumery": return Cat.Salon;
            case "hotel": case "hostel": case "guest_house": case "motel": case "apartment": return Cat.Hotel;
            case "place_of_worship": return Cat.Worship;
            case "museum": case "gallery": case "attraction": case "arts_centre": case "art": return Cat.Gallery;
            case "fitness_centre": case "sports_centre": case "dance": return Cat.Gym;
            case "cinema": case "theatre": case "concert_hall": return Cat.Cinema;
        }
        return k == "shop" ? Cat.Shop : Cat.Office;
    }

    static readonly Color32 White = new(255, 255, 255, 255);

    /// Room for a door: o is the inside of the entrance at floor level, f the way in. Returns where the player stands.
    static GameObject Build(TileBuilder.Door d, Vector3 o, Vector2 f, out Vector3 spawn) {
        var cat = CatOf(d.kind); uint h = Geo.Hash(d.pos.x, d.pos.z); float R(int s) => Geo.Rand(h, s);
        var (W, D, H) = cat switch {
            Cat.Grocery => (14f + R(1) * 6, 18f + R(2) * 8, 4f), Cat.Hotel => (14f, 14f, 4.6f), Cat.Worship => (14f, 26f, 9f),
            Cat.Gallery => (12f, 18f, 4.6f), Cat.Gym => (12f, 16f, 4f), Cat.Cinema => (13f, 18f, 6.5f),
            Cat.Salon => (7f + R(1) * 2, 10f, 3.2f), Cat.Office => (8f + R(1) * 3, 9f + R(2) * 3, 3f),
            _ => (9f + R(1) * 4, 12f + R(2) * 5, 3.4f),
        };
        var go = new GameObject("inside " + d.name);
        var solid = new MeshBuf(); var deco = new MeshBuf();
        var right = new Vector3(f.y, 0, -f.x); var fwd = new Vector3(f.x, 0, f.y);
        Vector3 L(float x, float y, float z) => o + right * x + Vector3.up * y + fwd * z;
        void B(MeshBuf m, string mat, float x, float y, float z, float sx, float sy, float sz, Color32 col) => TileBuilder.Box(m, mat, L(x, y, z), new Vector3(sx, sy, sz), f, col);
        void S(string mat, float x, float y, float z, float sx, float sy, float sz) => B(solid, mat, x, y, z, sx, sy, sz, White);
        Color32 Rgb(int s, int lo = 40, int hi = 230) => new((byte)(lo + R(s) * (hi - lo)), (byte)(lo + R(s + 1) * (hi - lo)), (byte)(lo + R(s + 2) * (hi - lo)), 255);

        // shell: floor, ceiling, four walls; the street door is on the near wall
        string floor = cat is Cat.Food or Cat.Bar or Cat.Hotel or Cat.Fashion or Cat.Worship ? "floorwood" : "floortile";
        Color32 wallCol = cat == Cat.Bar ? new Color32(150, 110, 90, 255) : Rgb(10, 200, 250);
        S(floor, 0, -.1f, D * .5f, W + .4f, .2f, D + .4f);
        B(solid, "wallin", 0, H + .1f, D * .5f, W + .4f, .2f, D + .4f, new Color32(240, 238, 232, 255));
        B(solid, "wallin", -W * .5f - .1f, H * .5f, D * .5f, .2f, H, D, wallCol);
        B(solid, "wallin", W * .5f + .1f, H * .5f, D * .5f, .2f, H, D, wallCol);
        B(solid, "wallin", 0, H * .5f, D + .1f, W + .4f, H, .2f, wallCol);
        B(solid, "wallin", 0, H * .5f, -.1f, W + .4f, H, .2f, wallCol);
        S("frameshop", 0, 1.2f, .02f, 1.5f, 2.4f, .08f); S("vglass", 0, 1.12f, .07f, 1.1f, 2.1f, .04f);
        // exit sign over the door, the name on the far wall
        B(deco, "paint", 0, 2.75f, .08f, 1.1f, .3f, .04f, new Color32(20, 140, 60, 255));
        TileBuilder.Text(deco, L(0, 2.75f, .11f), f, "UTGÅNG", .16f, White, false);
        float nl = Mathf.Min(.45f, (W - 2) / Mathf.Max(.1f, TileBuilder.TextWidth(d.name, 1)));
        TileBuilder.Text(deco, L(0, Mathf.Min(H - .5f, 2.6f), D - .02f), -f, d.name, nl, cat == Cat.Bar ? new Color32(240, 210, 140, 255) : new Color32(40, 40, 46, 255), false);

        // furniture by kind
        switch (cat) {
            case Cat.Food: case Cat.Bar: {
                bool bar = cat == Cat.Bar;
                // counter across the back with a display and stools or a till
                S("counter", 0, .55f, D - 2.2f, W * .6f, 1.1f, .7f); B(deco, "paint", 0, 1.12f, D - 2.2f, W * .6f + .06f, .05f, .76f, new Color32(60, 46, 36, 255));
                B(deco, "vglass", -W * .15f, 1.4f, D - 2.2f, W * .2f, .5f, .5f, White);
                for (int k = 0; k < 6; k++) B(deco, "paint", -W * .3f + k * W * .12f, 2.2f, D - .25f, .5f, .9f, .3f, Rgb(40 + k * 3));
                if (bar) for (float x = -W * .27f; x <= W * .27f; x += .8f) Stool(solid, deco, L(x, 0, D - 3.1f), f);
                for (float z = 2.5f; z < D - 4f; z += 2.6f)
                    for (float x = -W * .5f + 1.6f; x <= W * .5f - 1.6f; x += 2.8f) {
                        if (Mathf.Abs(x) < 1.2f && z < 3.5f) continue; // keep the way in clear
                        Table(solid, deco, L(x, 0, z), f, bar ? .7f : .9f);
                        Chair(solid, L(x - .75f, 0, z), right); Chair(solid, L(x + .75f, 0, z), -right);
                    }
                Lamps(go.transform, L, W, D, H, bar ? new Color(1, .75f, .45f) : new Color(1, .9f, .75f), bar ? 1.6f : 2.4f);
                break;
            }
            case Cat.Grocery: {
                for (float x = -W * .5f + 2.5f; x <= W * .5f - 2.5f; x += 2.6f) Shelf(solid, deco, L(x, 0, D * .55f), fwd2(f), D * .5f, 1.8f, true, h + (uint)(x * 10));
                Shelf(solid, deco, L(-W * .5f + .35f, 0, D * .5f + 1), right, D - 5, 2.0f, false, h + 3);
                Shelf(solid, deco, L(W * .5f - .35f, 0, D * .5f + 1), -right, D - 5, 2.0f, false, h + 5);
                for (int k = 0; k < 2; k++) { S("counter", -W * .25f + k * 2.4f, .45f, 2.2f, .9f, .9f, 2.2f); B(deco, "paint", -W * .25f + k * 2.4f, 1.2f, 1.4f, .3f, .3f, .05f, new Color32(30, 30, 34, 255)); }
                Lamps(go.transform, L, W, D, H, new Color(.95f, .97f, 1), 3.2f);
                break;
            }
            case Cat.Fashion: {
                for (float z = 3f; z < D - 2f; z += 3.2f) for (int sd = -1; sd <= 1; sd += 2) Rack(solid, deco, L(sd * W * .22f, 0, z), f, 2.2f, h + (uint)(z * 7 + sd * 3));
                Shelf(solid, deco, L(-W * .5f + .3f, 0, D * .5f), right, D - 3, 2.2f, false, h + 7);
                S("counter", W * .3f, .5f, D - 1.6f, 2.4f, 1, .7f);
                B(solid, "vglass", -W * .5f + .05f, 1.3f, D - 2, .04f, 2f, 1.2f, new Color32(200, 210, 220, 255)); // mirror
                Lamps(go.transform, L, W, D, H, new Color(1, .95f, .88f), 2.6f);
                break;
            }
            case Cat.Salon: {
                for (float z = 2.5f; z < D - 1.5f; z += 2.2f) {
                    B(solid, "vglass", -W * .5f + .05f, 1.5f, z, .04f, 1.1f, .9f, new Color32(210, 220, 230, 255));
                    S("counter", -W * .5f + .3f, .8f, z, .5f, .08f, 1.2f);
                    Chair(solid, L(-W * .5f + 1.2f, 0, z), -right, new Color32(30, 30, 30, 255), .55f);
                }
                S("counter", W * .3f, .55f, 2.2f, 1.6f, 1.1f, .6f);
                for (float z = 3.5f; z < D - 2; z += 1.2f) Chair(solid, L(W * .5f - .5f, 0, z), -right, Rgb(60), .48f);
                Lamps(go.transform, L, W, D, H, new Color(1, .96f, .92f), 2.4f);
                break;
            }
            case Cat.Hotel: {
                S("counter", 0, .55f, D - 3, 5, 1.1f, .8f); B(deco, "paint", 0, 1.12f, D - 3, 5.06f, .05f, .86f, new Color32(40, 30, 24, 255));
                B(deco, "paint", 0, 2.4f, D - .2f, 6, 1.2f, .06f, new Color32(150, 120, 70, 255));
                for (int sd = -1; sd <= 1; sd += 2) { Sofa(solid, L(sd * (W * .5f - 1.4f), 0, D * .45f), sd > 0 ? -right : right, Rgb(70, 60, 160)); Plant(solid, deco, L(sd * (W * .5f - .8f), 0, 2)); }
                B(deco, "paint", 0, .05f, D * .45f, 5, .02f, 4, new Color32(110, 40, 40, 255)); // rug
                Lamps(go.transform, L, W, D, H, new Color(1, .85f, .65f), 2.4f);
                break;
            }
            case Cat.Worship: {
                for (float z = 3; z < D - 6; z += 1.3f) for (int sd = -1; sd <= 1; sd += 2) { S("counter", sd * W * .25f, .45f, z, W * .38f, .08f, .45f); S("counter", sd * W * .25f, .8f, z + .22f, W * .38f, .7f, .06f); }
                S("stone", 0, .3f, D - 3.5f, 6, .6f, 4); S("frame", 0, 1.3f, D - 3.2f, 1.6f, 1f, .8f);
                B(deco, "paint", 0, 5, D - .1f, .25f, 3.5f, .06f, new Color32(200, 170, 90, 255)); B(deco, "paint", 0, 5.8f, D - .1f, 1.6f, .25f, .06f, new Color32(200, 170, 90, 255));
                for (float z = 4; z < D - 2; z += 4) for (int sd = -1; sd <= 1; sd += 2) B(deco, "vglass", sd * (W * .5f - .02f), 5, z, .04f, 4, 1.4f, Rgb((int)z, 60, 200));
                Lamps(go.transform, L, W, D, H, new Color(1, .88f, .7f), 3);
                break;
            }
            case Cat.Gallery: {
                for (float z = 3; z < D - 1; z += 3.2f) for (int sd = -1; sd <= 1; sd += 2) {
                    B(deco, "frame", sd * (W * .5f - .04f), 1.7f, z, .05f, 1.3f, 1.7f, new Color32(60, 50, 40, 255));
                    B(deco, "paint", sd * (W * .5f - .07f), 1.7f, z, .02f, 1.1f, 1.5f, Rgb((int)z * 3 + sd, 30, 220));
                }
                for (float z = 5; z < D - 3; z += 5) S("counter", 0, .25f, z, 2.4f, .5f, .6f);
                Lamps(go.transform, L, W, D, H, new Color(1, .97f, .92f), 3);
                break;
            }
            case Cat.Gym: {
                for (float x = -W * .5f + 1.5f; x <= W * .5f - 1.5f; x += 1.6f) { S("tyre", x, .25f, D - 2.5f, .8f, .5f, 1.9f); S("pole", x, 1.1f, D - 1.8f, .6f, .6f, .1f); }
                for (float z = 3; z < D - 5; z += 2.5f) { S("pole", -2, .5f, z, 2, .06f, .06f); S("tyre", -3, .5f, z, .1f, .45f, .45f); S("tyre", -1, .5f, z, .1f, .45f, .45f); }
                B(solid, "vglass", W * .5f - .05f, 1.4f, D * .5f, .04f, 2, D - 4, new Color32(210, 220, 230, 255));
                Lamps(go.transform, L, W, D, H, new Color(.95f, .97f, 1), 3);
                break;
            }
            case Cat.Cinema: {
                B(deco, "paint", 0, 3.4f, D - .1f, W - 2, 4, .05f, new Color32(235, 235, 240, 255));
                for (int row = 0; row < 8; row++) { float z = 2.5f + row * 1.2f, y = row * .25f; S("counter", 0, y * .5f, z, W - 1, y + .01f, 1.2f); for (float x = -W * .5f + 1.2f; x <= W * .5f - 1.2f; x += .65f) Chair(solid, L(x, y, z), fwd2(f), new Color32(130, 20, 30, 255), .5f); }
                Lamps(go.transform, L, W, D, H, new Color(1, .8f, .6f), 1.2f);
                break;
            }
            case Cat.Shop: {
                Shelf(solid, deco, L(-W * .5f + .35f, 0, D * .5f + .5f), right, D - 3, 2.1f, false, h + 1);
                Shelf(solid, deco, L(W * .5f - .35f, 0, D * .5f + .5f), -right, D - 3, 2.1f, false, h + 2);
                for (float z = 3.5f; z < D - 3; z += 3) { S("counter", 0, .45f, z, 2.2f, .9f, 1.2f); for (int k = 0; k < 4; k++) B(deco, "paint", -.7f + k * .45f, .97f, z, .3f, .14f, .3f, Rgb((int)z * 5 + k)); }
                S("counter", W * .25f, .5f, D - 1.5f, 2, 1, .7f);
                Lamps(go.transform, L, W, D, H, new Color(1, .95f, .88f), 2.6f);
                break;
            }
            default: { // offices, clinics, banks, schools: a reception, waiting chairs, a plant
                S("counter", 0, .55f, D - 3, 3, 1.1f, .7f);
                for (float x = -W * .5f + 1; x < -.8f; x += .7f) Chair(solid, L(x, 0, 2.5f), fwd2(f), Rgb(90), .48f);
                Plant(solid, deco, L(W * .5f - .8f, 0, 1.4f)); Plant(solid, deco, L(-W * .5f + .8f, 0, D - 1));
                B(deco, "paint", 0, 1.6f, D - .08f, 3, 1.2f, .04f, Rgb(120, 80, 200));
                Lamps(go.transform, L, W, D, H, new Color(.97f, .98f, 1), 2.4f);
                break;
            }
        }
        solid.Build(go.transform, "room", false, true);
        deco.Build(go.transform, "decor", false);
        spawn = L(0, 0, 1.4f);
        return go;
    }

    static Vector3 fwd2(Vector2 f) => new(f.x, 0, f.y);

    // ---------------------------------------------------------------- furniture (p is the floor point under its centre)
    static void Table(MeshBuf s, MeshBuf d, Vector3 p, Vector2 f, float size) {
        TileBuilder.Box(s, "counter", p + Vector3.up * .74f, new Vector3(size, .05f, size), f);
        TileBuilder.Box(s, "pole", p + Vector3.up * .36f, new Vector3(.08f, .72f, .08f), f);
        TileBuilder.Box(s, "pole", p + Vector3.up * .02f, new Vector3(.5f, .04f, .5f), f);
        TileBuilder.Box(d, "paint", p + Vector3.up * .8f, new Vector3(.1f, .1f, .1f), f, new Color32(240, 240, 235, 255)); // a cup
    }
    static void Chair(MeshBuf s, Vector3 p, Vector3 facing, Color32? col = null, float seat = .46f) {
        var f = new Vector2(facing.x, facing.z).normalized; var c = col ?? new Color32(70, 50, 36, 255);
        TileBuilder.Box(s, "paint", p + Vector3.up * seat, new Vector3(.44f, .05f, .44f), f, c);
        TileBuilder.Box(s, "paint", p + Vector3.up * (seat + .25f) - new Vector3(f.x, 0, f.y) * .2f, new Vector3(.44f, .45f, .04f), f, c);
        TileBuilder.Box(s, "pole", p + Vector3.up * seat * .5f, new Vector3(.05f, seat, .05f), f);
    }
    static void Stool(MeshBuf s, MeshBuf d, Vector3 p, Vector2 f) {
        TileBuilder.Box(s, "pole", p + Vector3.up * .38f, new Vector3(.05f, .76f, .05f), f);
        TileBuilder.Box(d, "paint", p + Vector3.up * .78f, new Vector3(.38f, .06f, .38f), f, new Color32(60, 30, 24, 255));
    }
    static void Sofa(MeshBuf s, Vector3 p, Vector3 facing, Color32 col) {
        var f = new Vector2(facing.x, facing.z).normalized; var fw = new Vector3(f.x, 0, f.y);
        TileBuilder.Box(s, "paint", p + Vector3.up * .22f, new Vector3(2.2f, .44f, .9f), f, col);
        TileBuilder.Box(s, "paint", p + Vector3.up * .6f - fw * .38f, new Vector3(2.2f, .5f, .18f), f, col);
    }
    static void Plant(MeshBuf s, MeshBuf d, Vector3 p) {
        TileBuilder.Box(s, "paint", p + Vector3.up * .25f, new Vector3(.45f, .5f, .45f), Vector2.up, new Color32(120, 80, 60, 255));
        TileBuilder.Box(d, "paint", p + Vector3.up * .95f, new Vector3(.7f, .9f, .7f), Vector2.up, new Color32(50, 110, 50, 255));
        TileBuilder.Box(d, "paint", p + Vector3.up * 1.2f, new Vector3(.5f, .6f, .5f), new Vector2(.7f, .7f), new Color32(60, 130, 60, 255));
    }
    /// Shelving of length len along the facing's side; double-sided gondolas stand free, wall shelves face 'facing'.
    static void Shelf(MeshBuf s, MeshBuf d, Vector3 p, Vector3 facing, float len, float hgt, bool gondola, uint h) {
        var f = new Vector2(facing.x, facing.z).normalized; var fw = new Vector3(f.x, 0, f.y); var along = new Vector3(f.y, 0, -f.x);
        float depth = gondola ? 1.0f : .5f;
        // gondolas run along 'facing' (the aisle direction); wall shelves run across it
        var axis = gondola ? fw : along; var across = gondola ? along : fw;
        var n2 = gondola ? new Vector2(along.x, along.z) : f;
        TileBuilder.Box(s, "frame", p + Vector3.up * hgt * .5f, new Vector3(len, hgt, depth), n2, new Color32(200, 200, 196, 255));
        for (float y = .35f; y < hgt - .2f; y += .45f)
            for (int side = gondola ? -1 : 1; side <= 1; side += 2)
                for (float t = -len * .5f + .2f; t < len * .5f - .15f; t += .28f) {
                    if (Geo.Rand(h, (int)(y * 100 + t * 37 + side)) < .12f) continue;
                    float ph = .18f + Geo.Rand(h, (int)(t * 91 + y * 7)) * .18f;
                    var c = p + axis * t + across * side * (depth * .5f + .1f) + Vector3.up * (y + ph * .5f);
                    int g = (int)((t + len) / 1.4f) + (int)(y * 3); // products come in runs of the same colour
                    var col = new Color32((byte)(40 + Geo.Rand(h, g * 3) * 210), (byte)(40 + Geo.Rand(h, g * 3 + 1) * 210), (byte)(40 + Geo.Rand(h, g * 3 + 2) * 210), 255);
                    TileBuilder.Box(d, "paint", c, new Vector3(.22f, ph, .2f), n2, col);
                }
    }
    static void Rack(MeshBuf s, MeshBuf d, Vector3 p, Vector2 f, float len, uint h) {
        var along = new Vector3(f.y, 0, -f.x);
        TileBuilder.Box(s, "pole", p + Vector3.up * 1.55f, new Vector3(len, .04f, .04f), f);
        TileBuilder.Box(s, "pole", p + along * len * .5f + Vector3.up * .78f, new Vector3(.04f, 1.56f, .04f), f);
        TileBuilder.Box(s, "pole", p - along * len * .5f + Vector3.up * .78f, new Vector3(.04f, 1.56f, .04f), f);
        for (float t = -len * .5f + .15f; t < len * .5f - .1f; t += .16f) {
            var col = new Color32((byte)(30 + Geo.Rand(h, (int)(t * 50)) * 220), (byte)(30 + Geo.Rand(h, (int)(t * 50) + 1) * 200), (byte)(30 + Geo.Rand(h, (int)(t * 50) + 2) * 200), 255);
            TileBuilder.Box(d, "paint", p + along * t + Vector3.up * 1.12f, new Vector3(.04f, .8f, .5f), f, col);
        }
    }
    static void Lamps(Transform parent, System.Func<float, float, float, Vector3> L, float W, float D, float H, Color col, float intensity) {
        int nx = W > 10 ? 2 : 1, nz = Mathf.Clamp(Mathf.RoundToInt(D / 7), 1, 3);
        for (int i = 0; i < nx; i++) for (int k = 0; k < nz; k++) {
            var go = new GameObject("lamp"); go.transform.SetParent(parent, false);
            go.transform.position = L(nx == 1 ? 0 : (i == 0 ? -W * .25f : W * .25f), H - .4f, D * (k + .5f) / nz);
            var l = go.AddComponent<Light>(); l.type = LightType.Point; l.color = col; l.intensity = intensity; l.range = Mathf.Max(W, D / nz) * 1.3f; l.shadows = LightShadows.None;
        }
    }
}
