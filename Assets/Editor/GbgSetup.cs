using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// Editor setup: materials, terrain layers, the scene and the player build.
public static class GbgSetup {
    const string MatDir = "Assets/Resources/Mats", LayerDir = "Assets/Resources/TerrainLayers", Scene = "Assets/Scenes/Goteborg.unity";

    static Texture2D Tex(string n) => AssetDatabase.LoadAssetAtPath<Texture2D>($"Assets/Art/Tex/{n}.jpg");
    static Color H(string h) { ColorUtility.TryParseHtmlString("#" + h, out var c); return c; }

    static Material Save(Material m, string n) {
        var path = $"{MatDir}/{n}.asset".Replace(".asset", ".mat");
        var old = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (old) { old.shader = m.shader; old.CopyPropertiesFromMaterial(m); old.shaderKeywords = m.shaderKeywords; old.renderQueue = m.renderQueue; old.enableInstancing = true; EditorUtility.SetDirty(old); return old; }
        m.name = n; m.enableInstancing = true; AssetDatabase.CreateAsset(m, path); return m;
    }

    [MenuItem("Gbg/Build Materials")]
    public static void BuildMaterials() {
        Directory.CreateDirectory(MatDir); Directory.CreateDirectory(LayerDir);
        var lit = Shader.Find("City/Lit");
        void L(string n, string tex, float meters, Color col, float smooth = .25f, float spec = .15f, float refl = 0, bool nrm = true, float wear = 0) {
            var m = new Material(lit); var t = tex != null ? Tex(tex + "_d") : null;
            if (t) { m.SetTexture("_BaseMap", t); m.SetTextureScale("_BaseMap", Vector2.one / meters); }
            var nt = tex != null ? Tex(tex + "_n") : null;
            if (nrm && nt) { m.SetTexture("_BumpMap", nt); m.SetTextureScale("_BumpMap", Vector2.one / meters); m.EnableKeyword("_NORMALMAP"); m.SetFloat("_UseNormal", 1); }
            m.SetColor("_BaseColor", col); m.SetFloat("_Smoothness", smooth); m.SetFloat("_Spec", spec); m.SetFloat("_Refl", refl); m.SetFloat("_Wear", wear);
            Save(m, n);
        }
        var W = Color.white;
        // walls
        L("plaster", "painted_plaster_wall", 3f, W, .15f, .08f);
        L("brick", "red_brick_03", 2.2f, new Color(1.2f, 1.15f, 1.1f), .2f, .1f);
        L("brickyellow", "brick_wall_006", 2.4f, new Color(1.35f, 1.2f, .85f), .2f, .1f);
        L("brick2", "dark_brick_wall", 2.2f, new Color(1.9f, 1.75f, 1.7f), .2f, .1f);
        L("sandstone", "large_sandstone_blocks_01", 3f, W, .2f, .1f);
        L("stone", "large_sandstone_blocks_01", 2f, new Color(.72f, .7f, .68f), .2f, .1f);
        L("trim", "concrete_wall_008", 2f, new Color(1.15f, 1.12f, 1.08f), .2f, .1f);
        L("planks", "white_planks_clean", 2.4f, new Color(1.1f, 1.1f, 1.1f), .25f, .1f);
        L("planks2", "weathered_plank_siding", 2.6f, new Color(1.5f, 1.45f, 1.4f), .2f, .08f);
        L("corrugated", "corrugated_iron_02", 2.4f, new Color(1.6f, 1.6f, 1.6f), .4f, .2f);
        L("factory", "factory_wall", 3f, new Color(1.25f, 1.25f, 1.25f), .3f, .15f);
        L("facade", "rectangular_facade_tiles", 3f, W, .35f, .2f);
        L("concretetile", "concrete_tile_facade", 3f, new Color(1.8f, 1.75f, 1.65f), .35f, .2f);
        L("glassgrid", null, 1, H("3A454E"), .85f, .6f, .6f);
        L("concrete", "concrete_wall_008", 3.5f, W, .2f, .1f);
        // roofs
        L("roofflat", "bitumen", 4f, H("C4C0BA"), .2f, .1f);
        L("tiles", "clay_roof_tiles_02", 2.4f, W, .2f, .08f);
        L("tilesgrey", "grey_roof_tiles_02", 2.6f, new Color(1.05f, 1.05f, 1.1f), .3f, .12f);
        L("copper", "box_profile_metal_sheet", 2.4f, new Color(.55f, .9f, .74f), .35f, .2f);
        // streets
        L("asphalt", "clean_asphalt", 7f, new Color(1.02f, 1.04f, 1.08f), .25f, .1f);
        L("asphaltold", "asphalt_02", 5f, new Color(1.25f, 1.27f, 1.32f), .2f, .08f);
        L("sidewalk", "concrete_pavement", 3f, new Color(1.25f, 1.25f, 1.28f), .2f, .1f);
        L("cobble", "pavement_02", 3f, W, .3f, .15f);
        L("ballast", "gravel_road", 3.5f, new Color(1.15f, 1.1f, 1.05f), .1f, .05f);
        L("rail", null, 1, H("8C8E92"), .75f, .5f, .3f, false, 1);
        L("paint", null, 1, H("E8E6DE"), .3f, .1f, 0, false);
        L("pole", null, 1, H("5C6066"), .6f, .4f, .2f, false, 1);
        L("signblue", null, 1, H("153A7A"), .45f, .2f, 0, false);
        L("signstop", null, 1, H("2A2D32"), .45f, .2f, 0, false);
        L("signyellow", null, 1, H("F2C230"), .45f, .2f, 0, false);
        L("frame", null, 1, H("EDEBE4"), .4f, .15f, 0, false); L("frameshop", null, 1, H("2E3236"), .5f, .25f, 0, false);
        L("water", null, 1, H("35687A"), .9f, .8f, 1f, false);
        // vehicles: white bodies tinted by vertex colour, dark glass, tyres
        L("vehicle", null, 1, W, .75f, .5f, .35f, false, 2);
        L("vglass", null, 1, H("20262C"), .92f, .7f, .7f, false);
        L("tyre", null, 1, H("1C1C1E"), .2f, .08f, 0, false, 4);
        L("lamp", null, 1, H("FFF4D8"), .5f, .2f, 0, false);
        L("siglamp", null, 1, W, .6f, .3f, 0, false); // traffic light lamps, lit: the colour comes from the vertices
        L("streetlamp", null, 1, H("FFE6BC"), .6f, .3f, 0, false); // street lamp glass: glows at night
        // interiors
        L("floorwood", "white_planks_clean", 2.4f, new Color(.78f, .56f, .38f), .45f, .25f);
        L("floortile", "rectangular_facade_tiles", 2.4f, new Color(1.12f, 1.1f, 1.05f), .55f, .3f, .15f);
        L("wallin", "beige_wall_001", 3f, W, .2f, .1f);
        L("counter", null, 1, H("6B4A34"), .55f, .3f, .1f, false);
        // glass roof over Nordstan's indoor streets: see-through
        var gl = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        gl.SetFloat("_Surface", 1); gl.SetFloat("_Blend", 0); gl.SetFloat("_Cull", 0); gl.SetFloat("_ZWrite", 0);
        gl.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha); gl.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        gl.SetColor("_BaseColor", new Color(.78f, .88f, .92f, .22f)); gl.SetFloat("_Smoothness", .95f);
        gl.EnableKeyword("_SURFACE_TYPE_TRANSPARENT"); gl.renderQueue = 3000; gl.SetOverrideTag("RenderType", "Transparent");
        Save(gl, "glassroof");
        // vehicle windows you can see out of (and into)
        var vw = new Material(gl); vw.SetColor("_BaseColor", new Color(.1f, .13f, .16f, .26f));
        // a matt tint: with full reflections URP keeps the sky's reflection at full strength and the street outside looks foggy
        vw.SetFloat("_Smoothness", .35f); vw.SetFloat("_EnvironmentReflections", 0); vw.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
        vw.SetFloat("_SpecularHighlights", 0); vw.EnableKeyword("_SPECULARHIGHLIGHTS_OFF"); Save(vw, "vwindow");
        AssetDatabase.LoadAssetAtPath<Material>($"{MatDir}/water.mat").SetFloat("_Wind", -1);
        AssetDatabase.LoadAssetAtPath<Material>($"{MatDir}/siglamp.mat").SetFloat("_Emission", 1.1f);
        AssetDatabase.LoadAssetAtPath<Material>($"{MatDir}/streetlamp.mat").SetFloat("_NightEmission", 4.5f);
        // windows
        var ws = Shader.Find("City/Window");
        var w = new Material(ws); w.SetFloat("_RoomDepth", 1.2f); Save(w, "win");
        w = new Material(ws); w.SetFloat("_RoomDepth", 2.5f); w.SetFloat("_Shop", 1); Save(w, "winshop");
        w = new Material(ws); w.SetFloat("_RoomDepth", 1.8f); Save(w, "wintower");
        // terrain: an explicit material so the URP terrain shader and its normal-map variant ship in the build
        var tm = new Material(Shader.Find("Universal Render Pipeline/Terrain/Lit")); tm.EnableKeyword("_NORMALMAP"); tm.EnableKeyword("_TERRAIN_INSTANCED_PERPIXEL_NORMAL"); Save(tm, "terrain");
        // lettering
        var tx = new Material(Shader.Find("Gbg/Text")); tx.SetFloat("_Cutoff", .5f); Save(tx, "text");

        // terrain layers (order must match TileBuilder.Layers)
        void TL(string n, string tex, float size, Color tint) {
            var path = $"{LayerDir}/{n}.terrainlayer"; var l = AssetDatabase.LoadAssetAtPath<TerrainLayer>(path);
            bool fresh = !l; if (fresh) l = new TerrainLayer();
            l.diffuseTexture = Tex(tex + "_d"); l.normalMapTexture = Tex(tex + "_n"); l.tileSize = new Vector2(size, size);
            l.diffuseRemapMax = new Vector4(tint.r, tint.g, tint.b, 1); l.smoothness = .1f; l.metallic = 0;
            if (fresh) AssetDatabase.CreateAsset(l, path); else EditorUtility.SetDirty(l);
        }
        // the source textures are all warm and beige: the tints pull them to grey paving, green grass and grey granite
        TL("pave", "concrete_pavement", 3, new Color(.98f, 1.07f, 1.22f));
        TL("grass", "leafy_grass", 3, new Color(.6f, .95f, .62f));
        TL("cobble", "pavement_02", 3, new Color(.88f, .98f, 1.1f));
        TL("gravel", "gravel_road", 3.5f, new Color(1.05f, 1.3f, 1.6f));
        TL("sand", "coast_sand_01", 4, new Color(1.25f, 1.25f, 1.2f));
        TL("rock", "gray_rocks", 4, new Color(1.02f, 1.08f, 1.24f));
        TL("moss", "leafy_grass", 2.5f, new Color(.5f, .72f, .48f));
        AssetDatabase.SaveAssets(); AssetDatabase.Refresh();
        Debug.Log("Gbg: materials and terrain layers built");
    }

    [MenuItem("Gbg/Setup Scene")]
    public static void SetupScene() {
        var sc = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var camGo = new GameObject("Main Camera") { tag = "MainCamera" }; var cam = camGo.AddComponent<Camera>(); camGo.AddComponent<AudioListener>();
        camGo.AddComponent<UniversalAdditionalCameraData>();
        var sunGo = new GameObject("Sun"); var sun = sunGo.AddComponent<Light>(); sun.type = LightType.Directional; sun.shadows = LightShadows.Soft;
        sunGo.AddComponent<UniversalAdditionalLightData>();
        var world = new GameObject("Goteborg").AddComponent<GbgWorld>(); world.sun = sun; world.cam = cam;
        RenderSettings.sun = sun;
        // procedural sky whose ground half matches the fog, so the edge of the loaded city fades instead of showing brown
        var sky = new Material(Shader.Find("Skybox/Procedural")); sky.SetColor("_GroundColor", new Color(.62f, .68f, .74f)); sky.SetFloat("_AtmosphereThickness", .9f); sky.SetFloat("_Exposure", 1.15f);
        Directory.CreateDirectory("Assets/Settings"); var skyPath = "Assets/Settings/GbgSky.mat"; AssetDatabase.DeleteAsset(skyPath); AssetDatabase.CreateAsset(sky, skyPath); RenderSettings.skybox = sky;
        Directory.CreateDirectory("Assets/Scenes");
        EditorSceneManager.SaveScene(sc, Scene);
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(Scene, true) };
        if (GraphicsSettings.defaultRenderPipeline is UniversalRenderPipelineAsset urp) { urp.shadowDistance = 180; urp.shadowCascadeCount = 4; EditorUtility.SetDirty(urp); }
        if (QualitySettings.renderPipeline is UniversalRenderPipelineAsset q2) { q2.shadowDistance = 180; q2.shadowCascadeCount = 4; EditorUtility.SetDirty(q2); }
        PlayerSettings.productName = "Goteborg";
        AssetDatabase.SaveAssets();
        Debug.Log("Gbg: scene saved to " + Scene);
    }

    [MenuItem("Gbg/Build Player")]
    public static void BuildPlayer() {
        var opts = new BuildPlayerOptions { scenes = new[] { Scene }, locationPathName = "Builds/Goteborg/Goteborg.exe", target = BuildTarget.StandaloneWindows64, options = BuildOptions.None };
        var r = BuildPipeline.BuildPlayer(opts);
        Debug.Log($"Gbg: build {r.summary.result}, {r.summary.totalErrors} errors, {r.summary.totalSize / 1e6:0} MB");
    }
}
