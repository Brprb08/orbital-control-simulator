using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// The simulator lives in Earth-centred coordinates. For a shot a few hundred
/// metres across, submit the scene relative to the focus instead. Only the
/// flight camera draw sees those coordinates. Physics, saves, picking and
/// other cameras keep their normal world space.
/// </summary>
internal sealed class CloseUpFrame
{
    // Outside 40 km, even GEO float spacing is a small fraction of a pixel.
    private const float MaxRange = 40 / SimulationUnits.KilometersPerUnit;
    private readonly List<(Transform body, Vector3 local)> saved = new();
    private Transform pivot;
    private Camera lens;
    internal Vector3 Eye { get; private set; }
    private double3 origin;

    internal bool Active => pivot != null;

    internal void Focus(Camera camera, Transform focus, double3 center)
    {
        if (!camera || camera.transform.parent != focus) return;
        var offset = focus.TransformVector(camera.transform.localPosition);
        if (offset.sqrMagnitude >= MaxRange * MaxRange) return;
        pivot = focus;
        lens = camera;
        origin = center;
        Eye = offset;
    }

    internal void Clear()
    {
        Restore();
        pivot = null;
        lens = null;
    }

    internal Vector3 Relative(double3 world) => Active ? (world - origin).ToVector3() : world.ToVector3();

    // Matching projection for labels and vectors, prepared before camera culling.
    internal Vector3 Viewport(Camera camera, double3 world)
    {
        if (!Active) return camera.WorldToViewportPoint(world.ToVector3());
        return RelativeViewport(camera, Relative(world));
    }

    internal Vector3 RelativeViewport(Camera camera, Vector3 point)
    {
        var view = camera.transform.InverseTransformDirection(point - Eye);
        var clip = camera.projectionMatrix * new Vector4(view.x, view.y, -view.z, 1);
        if (clip.w == 0) return default;
        return new Vector3(.5f + .5f * clip.x / clip.w, .5f + .5f * clip.y / clip.w, view.z);
    }

    internal void Begin(IReadOnlyList<NBody> bodies, Transform environment = null)
    {
        if (!Active || !lens || bodies == null || saved.Count != 0) return;
        SaveAndMove(pivot, Vector3.zero);
        if (environment) SaveAndMove(environment, Relative(environment.position.ToDouble3()));
        // A translated parent can still lose precision in Unity's inverse
        // hierarchy, even with the pivot at zero. Build the view in one step.
        var view = Matrix4x4.TRS(Eye, lens.transform.rotation, Vector3.one).inverse;
        view.SetRow(2, -view.GetRow(2));
        lens.worldToCameraMatrix = view;
        for (int i = 0; i < bodies.Count; i++)
        {
            var body = bodies[i];
            if (body) SaveAndMove(body.transform, Relative(body.RenderPositionDouble));
        }
    }

    private void SaveAndMove(Transform item, Vector3 position)
    {
        saved.Add((item, item.localPosition));
        item.position = position;
    }

    internal void Restore()
    {
        if (saved.Count == 0) return;
        if (lens) lens.ResetWorldToCameraMatrix();
        for (int i = saved.Count - 1; i >= 0; i--)
        {
            var (body, local) = saved[i];
            if (body) body.localPosition = local;
        }
        saved.Clear();
    }
}
