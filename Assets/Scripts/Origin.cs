using UnityEngine;

/// Floating origin. Unity floats lose precision far from 0 (3 cm steps at Stockholm, 400 km out), which makes
/// the camera and vehicles shake. So Unity coordinates are world metres minus Offset, a whole number of tiles,
/// and GbgWorld moves the origin to the player when they get Far from it.
///
/// Data read from the files (tiles, routes, Geo.World) is in world metres and is turned into Unity coordinates
/// as it is read. When the origin moves, everything already in Unity coordinates is moved by the same amount in
/// one frame: tiles and their data, trees, the player, transit and passengers; traffic starts again.
public static class Origin {
    public const float Far = 3000;
    /// World metres of the Unity origin, and the same in tiles.
    public static Vector2 Offset { get; private set; }
    public static int Ti { get; private set; }
    public static int Tj { get; private set; }

    public static Vector2 ToUnity(Vector2 world) => world - Offset;
    public static Vector2 ToWorld(Vector2 unity) => unity + Offset;

    /// Move the origin by di, dj tiles. Returns the shift in Unity metres: subtract it from every Unity position.
    public static Vector3 Move(int di, int dj) {
        Ti += di; Tj += dj; Offset = new Vector2(Ti * TileBuilder.T, Tj * TileBuilder.T);
        return new Vector3(di * TileBuilder.T, 0, dj * TileBuilder.T);
    }
}
