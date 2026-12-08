using System.Collections.Generic;
using UnityEngine;

/// Ground height anywhere in the loaded world, from the height grids of the loaded tiles.
public static class Ground {
    static readonly Dictionary<(int, int), GbgTile> tiles = new();
    public static void Add(GbgTile t) { lock (tiles) tiles[(t.i, t.j)] = t; }
    public static void Remove(int i, int j) { lock (tiles) tiles.Remove((i, j)); }
    /// The origin moved (Origin.Move): shift every loaded tile and key it again.
    public static void Shift(int di, int dj) {
        lock (tiles) {
            var all = new List<GbgTile>(tiles.Values); tiles.Clear();
            foreach (var t in all) { t.Shift(di, dj); tiles[(t.i, t.j)] = t; }
        }
    }

    /// Height at x, z; outside loaded tiles it falls back to 'home' (clamped to its edge), else 0.
    public static float At(float x, float z, GbgTile home = null) {
        GbgTile t;
        lock (tiles) tiles.TryGetValue((Mathf.FloorToInt(x / 512f), Mathf.FloorToInt(z / 512f)), out t);
        t ??= home;
        return t != null ? t.Height(x, z) : 0;
    }

    /// Height of the dry ground at x, z: next to the sea, the quay top rather than a slope down to the water.
    public static float Land(float x, float z, GbgTile home = null) {
        GbgTile t;
        lock (tiles) tiles.TryGetValue((Mathf.FloorToInt(x / 512f), Mathf.FloorToInt(z / 512f)), out t);
        t ??= home;
        return t != null ? t.LandHeight(x, z) : 0;
    }
}
