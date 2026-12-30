using UnityEngine;
using UnityEngine.Pool;

/// <summary>Rigid spacecraft geometry in body space, independent of the current
/// viewing scale. Measure once when selecting the body or attaching an effect.</summary>
internal static class SatelliteModel
{
    internal static Bounds Measure(NBody body)
    {
        var hull = new Bounds(Vector3.zero, Vector3.zero);
        if (!body || !body.CompareTag("Satellite")) return hull;

        using var lease = ListPool<MeshFilter>.Get(out var filters);
        body.GetComponentsInChildren(false, filters);
        foreach (var filter in filters)
        {
            if (!filter.sharedMesh || filter.TryGetComponent<ProceduralLineRenderer>(out _) ||
                !filter.TryGetComponent<MeshRenderer>(out var renderer) || !renderer.enabled) continue;

            // Combining two world matrices loses the nozzle offset at GEO.
            var local = Matrix4x4.identity;
            for (var t = filter.transform; t && t != body.transform; t = t.parent)
                local = Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale) * local;
            var mesh = filter.sharedMesh.bounds;
            for (int i = 0; i < 8; i++)
                hull.Encapsulate(local.MultiplyPoint3x4(Corner(mesh, i)));
        }
        return hull;
    }

    internal static Vector3 Corner(Bounds bounds, int i)
    {
        Vector3 min = bounds.min, max = bounds.max;
        return new Vector3((i & 1) == 0 ? min.x : max.x,
                           (i & 2) == 0 ? min.y : max.y,
                           (i & 4) == 0 ? min.z : max.z);
    }

    // The model's pivot can be off center. Fit the farthest corner inside
    // the physical sphere used for contact, including deployed panels.
    internal static float Radius(Bounds hull)
    {
        float radius = Vector3.Max(-hull.min, hull.max).magnitude;
        return radius > 0 ? radius : 1;
    }
}
