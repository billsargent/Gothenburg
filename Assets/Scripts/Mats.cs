using System.Collections.Generic;
using UnityEngine;

/// Materials by name. They are built by the editor menu Gbg > Build Materials into Resources/Mats.
public static class Mats {
    static Dictionary<string, Material> d;
    static Material missing;
    public static Material Get(string n) {
        if (d == null) { d = new(); foreach (var m in Resources.LoadAll<Material>("Mats")) d[m.name] = m; }
        if (d.TryGetValue(n, out var r)) return r;
        Debug.LogWarning("no material " + n);
        if (!missing) { missing = new Material(Shader.Find("Universal Render Pipeline/Unlit")); missing.color = Color.magenta; }
        return d[n] = missing;
    }

    /// Built-in font for street signs; all glyphs we use are requested up front so the atlas never rebuilds under existing meshes.
    static Font font;
    public const int FontSize = 64;
    public static Font Font {
        get {
            if (font) return font;
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var sb = new System.Text.StringBuilder();
            for (char ch = ' '; ch <= '~'; ch++) sb.Append(ch);
            sb.Append("ÅÄÖåäöÉéÜüØøÆæ–—’´");
            font.RequestCharactersInTexture(sb.ToString(), FontSize, FontStyle.Bold);
            var tm = Get("text"); tm.mainTexture = font.material.mainTexture;
            Font.textureRebuilt += f => { if (f == font) { tm.mainTexture = font.material.mainTexture; glyphs.Clear(); } };
            return font;
        }
    }

    /// Glyph metrics for the sign font, cached: the native lookup is slow enough to show when a tile letters hundreds of signs.
    static readonly System.Collections.Generic.Dictionary<char, (bool ok, CharacterInfo ci)> glyphs = new();
    public static bool Glyph(char ch, out CharacterInfo ci) {
        if (!glyphs.TryGetValue(ch, out var g)) { g.ok = Font.GetCharacterInfo(ch, out g.ci, FontSize, FontStyle.Bold); glyphs[ch] = g; }
        ci = g.ci; return g.ok;
    }
}
