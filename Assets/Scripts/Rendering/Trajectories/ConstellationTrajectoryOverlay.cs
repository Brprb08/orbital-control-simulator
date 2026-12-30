using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

[DefaultExecutionOrder(100)]
public sealed class ConstellationTrajectoryOverlay : MonoBehaviour
{
    [SerializeField, Min(24)] private int samplesPerPlane = 192;
    [SerializeField] private Color planeColor = new(0.16f, 0.72f, 1f, 1f);
    [SerializeField, Min(0.0001f)] private float lineWidth = 0.08f;

    private sealed class Path
    {
        internal ProceduralLineRenderer line;
        internal NBody body;
        internal Vector3[] points;
        internal double delivered;
        internal double3 position, velocity;
        internal float nextRefresh;
        internal bool valid;
    }

    private readonly List<Path> paths = new();
    private SimContext ctx;
    private Camera viewer;

    public void Initialize(SimContext context)
    {
        ctx = context;
        viewer = Camera.main;
    }

    private void OnDisable() => HideFrom(0);

    private void HideFrom(int first)
    {
        for (int i = first; i < paths.Count; i++)
        {
            var path = paths[i];
            if (!path.line || ReferenceEquals(path.body, null)) continue;
            path.line.SetVisibility(false);
            path.body = null;
        }
    }

    internal void LateUpdate()
    {
        if (ctx == null) return;
        if (!viewer) viewer = Camera.main;
        var selected = CameraVisibilityPolicy.SelectedBody(ctx.CameraTracker);
        var earth = ctx.BodyService.CentralBody;
        int used = 0;
        if (earth && ctx.TrajectoryRenderer && ctx.UIRoot?.HideCurrentOrbit != true &&
            CameraVisibilityPolicy.IsTrackedOrbitVisible(ctx.CameraTracker, viewer, selected,
                ctx.TrajectoryRenderer.lineDisableDistance) &&
            CameraVisibilityPolicy.TryGetSelectedConstellation(ctx.CameraTracker, ctx.ConstellationRegistry,
                out var group, out _))
        {
            // The selected member already has a full trajectory in TrajectoryRenderer.
            foreach (var plane in group.Planes)
            foreach (var body in plane.Members)
            {
                if (!body || body == selected || !body.isActiveAndEnabled ||
                    ctx.BodyRuntimeCoordinator?.IsPendingRemoval(body) == true) continue;
                Refresh(used++, body, earth);
            }
        }
        HideFrom(used);

        // Keep reusable lines when the camera changes, but release their meshes,
        // materials and GPU buffers once the fleet can no longer use them.
        if (used == paths.Count || !ctx.ConstellationRegistry) return;
        int keep = Mathf.Max(used, ctx.ConstellationRegistry.MemberCount - 1);
        while (paths.Count > keep)
        {
            int last = paths.Count - 1;
            var line = paths[last].line;
            paths.RemoveAt(last);
            if (!line) continue;
            if (Application.isPlaying) Destroy(line.gameObject);
            else DestroyImmediate(line.gameObject);
        }
    }

    internal void Refresh(int index, NBody body, NBody earth)
    {
        if (index == paths.Count)
        {
            var go = new GameObject($"Constellation orbit {index + 1}") { layer = gameObject.layer };
            go.transform.SetParent(transform, false);
            var line = go.AddComponent<ProceduralLineRenderer>();
            line.SetLineWidth(lineWidth);
            line.SetScreenSpaceLineWidth(1.75f);
            line.SetLineColor("#" + ColorUtility.ToHtmlStringRGB(planeColor));
            line.GetComponent<MeshRenderer>().sortingOrder = -2 - index;
            paths.Add(new Path { line = line });
        }
        var path = paths[index];
        var r = body.state.position;
        var v = body.state.velocity;
        // Delivered impulse catches burns that begin and end between rendered frames.
        if (path.body == body && path.delivered == body.DeliveredDeltaVMetersPerSecond &&
            ((!body.isThrusting && Time.unscaledTime < path.nextRefresh) ||
             (math.all(path.position == r) && math.all(path.velocity == v)))) return;

        path.body = body;
        path.delivered = body.DeliveredDeltaVMetersPerSecond;
        path.position = r;
        path.velocity = v;
        path.nextRefresh = Time.unscaledTime + .18f + .012f * (index % 7);
        var center = earth.state.position;
        int count = Mathf.Clamp(samplesPerPlane, 64, 2048);
        if (TrajectoryConicSampler.TrySampleBoundOrbit(r, v, center, earth.TotalMassKilograms,
            count, out var points, earth.radius, path.points))
        {
            path.points = points;
            path.line.UpdateLine(points, smoothClosedLoop: true);
            path.valid = true;
        }
        else
        {
            // Escape and impact paths have no closed loop.
            path.points ??= new Vector3[count + 1];
            double mu = PhysicsConstants.GDouble * earth.TotalMassKilograms;
            int n = 0;
            var coast = new CoastPath(r - center, v, body);
            while (n < path.points.Length && coast.At(mu, n * 30d, out var p) &&
                   math.length(p) <= SimulationLimits.MaxBodyDistanceUnits)
            {
                path.points[n++] = (p + center).ToVector3();
                if (Wgs84.Inside(p, earth.radius)) break;
            }
            int entry = TrajectoryCentralBodyCache.FirstSurfaceContact(
                path.points, n, center.ToVector3(), earth.radius, out var hit);
            if (entry >= 0)
            {
                path.points[entry] = hit;
                n = entry + 1;
            }
            path.valid = n > 1;
            if (path.valid) path.line.UpdateLine(path.points, n);
        }
        path.line.SetVisibility(path.valid);
    }
}
