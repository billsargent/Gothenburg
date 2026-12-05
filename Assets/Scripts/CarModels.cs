using UnityEngine;

/// The car models baked by Gbg > Build Models (Resources/Models), with a random body colour. Falls back to the
/// generated box car when the models have not been built.
public static class CarModels {
    static readonly string[] names = { "Hatchback", "SUV", "Pickup", "Prius_Hybrid" };
    static readonly string[] wheels = { "wheelsA", "wheelsB", "wheelsC", "wheelsA" };
    static readonly float[] odds = { .32f, .26f, .1f, .32f };
    static Mesh[] meshes;

    public static void Preload() { meshes ??= System.Array.ConvertAll(names, n => Resources.Load<Mesh>("Models/car_" + n)); Mats.Get("vglass"); }

    public static GameObject Spawn(Transform parent) {
        Preload();
        float r = Random.value; int k = 0; while (k < odds.Length - 1 && r > odds[k]) { r -= odds[k]; k++; }
        int paint = Random.Range(0, 10);
        if (!meshes[k]) {
            var col = VehicleMeshes.CarColours[paint % VehicleMeshes.CarColours.Length]; int variant = Random.value < .12f ? 2 : Random.value < .4f ? 1 : 0;
            return VehicleMeshes.Spawn($"car {variant} {col.r}{col.g}{col.b}", b => VehicleMeshes.Car(b, variant, col), parent);
        }
        var go = new GameObject("car " + names[k]); go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = meshes[k];
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterials = new[] { Mats.Get($"car_{names[k]}_{paint}"), Mats.Get("car_" + wheels[k]), Mats.Get("vglass"), Mats.Get("car_interior") };
        mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off; mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        return go;
    }
}
