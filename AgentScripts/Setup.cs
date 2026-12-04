public static class AgentSetup {
    public static string All() {
        GbgSetup.BuildMaterials();
        GbgSetup.SetupScene();
        int mats = UnityEditor.AssetDatabase.FindAssets("t:Material", new[] { "Assets/Resources/Mats" }).Length;
        int layers = UnityEditor.AssetDatabase.FindAssets("t:TerrainLayer", new[] { "Assets/Resources/TerrainLayers" }).Length;
        return $"materials {mats}, terrain layers {layers}";
    }
    public static string Build() { GbgSetup.BuildPlayer(); return "built"; }
}
