using UnityEngine;

/// <summary>Temporary two-spacecraft framing. Orbit controls and the saved tracking
/// pose stay independent of the changing separation and the local horizon.</summary>
internal sealed class RendezvousView
{
    private readonly NBody ship;
    internal readonly NBody Target;
    private readonly Camera lens;
    private readonly Pose previous;
    private readonly float previousNear;
    private readonly Vector3 shipScale, targetScale, closeShipScale, closeTargetScale;
    private Vector3 side;
    internal Unity.Mathematics.double3 Center { get; private set; }
    private const float ClosestZoom = .64f, FarthestZoom = 40, PitchLimit = 80;
    private float zoom = 1;
    private float minimumZoom = ClosestZoom;
    private float yaw, pitch;

    internal RendezvousView(Camera camera, NBody controlled, NBody target, ScenarioData.PairCamera saved = null)
    {
        lens = camera;
        ship = controlled;
        Target = target;
        previous = new Pose(camera.transform.localPosition, camera.transform.localRotation);
        previousNear = camera.nearClipPlane;
        shipScale = ship.transform.localScale;
        targetScale = target.transform.localScale;
        closeShipScale = PhysicalScale(ship, shipScale);
        closeTargetScale = PhysicalScale(Target, targetScale);
        if (saved == null) return;

        yaw = saved.yaw % 360;
        pitch = Mathf.Clamp(saved.pitch, -PitchLimit, PitchLimit);
        zoom = Mathf.Clamp(saved.zoom, ClosestZoom, FarthestZoom);
        if (saved.side is { Length: 3 } s) side = new Vector3(s[0], s[1], s[2]);
    }

    // Keep the chosen side through a terminator crossing. The live separation
    // and available HUD space still determine the actual camera distance.
    internal ScenarioData.PairCamera Capture() => new()
    {
        yaw = yaw, pitch = pitch, zoom = zoom,
        side = side == Vector3.zero ? null : new[] { side.x, side.y, side.z }
    };

    internal void Restore()
    {
        if (ship) ship.transform.localScale = shipScale;
        if (Target) Target.transform.localScale = targetScale;
        if (!lens) return;
        lens.nearClipPlane = previousNear;
        lens.transform.SetLocalPositionAndRotation(previous.position, previous.rotation);
    }

    internal void Rotate(float horizontal, float vertical)
    {
        yaw = (yaw + horizontal) % 360;
        pitch = Mathf.Clamp(pitch - vertical, -PitchLimit, PitchLimit);
    }

    internal bool Zoom(float scroll)
    {
        float before = Mathf.Max(zoom, minimumZoom);
        zoom = Mathf.Clamp(before * Mathf.Exp(-1.9f * scroll), minimumZoom, FarthestZoom);
        return zoom != before;
    }

    internal bool Position(NBody earth, Transform pivot, Light sun, Rect? viewport = null)
    {
        if (!ship || !Target || !Target.isActiveAndEnabled || !ship.isActiveAndEnabled || !lens)
            return false;

        var start = ship.RenderPositionDouble;
        var end = Target.RenderPositionDouble;
        Center = (start + end) * .5;
        var center = Center.ToVector3();
        var delta = (end - start).ToVector3();
        float separation = delta.magnitude;
        var radial = (start - (earth ? earth.RenderPositionDouble : default)).ToVector3();
        var up = radial.sqrMagnitude > .0001f ? radial.normalized : Vector3.up;
        var axis = delta.normalized;
        var cross = Vector3.Cross(up, axis);
        if (cross.sqrMagnitude < 1e-6f)
            cross = Vector3.ProjectOnPlane(side, up);
        if (cross.sqrMagnitude < 1e-6f)
            cross = Vector3.Cross(up, ship.state.velocity.ToVector3());
        if (cross.sqrMagnitude < 1e-6f)
            cross = Vector3.Cross(up, Mathf.Abs(up.y) > .9f ? Vector3.forward : Vector3.up);
        // Choose a sunlit side initially, then keep it through radial crossings.
        var preferred = side == Vector3.zero && sun ? -sun.transform.forward : side;
        side = Vector3.Dot(cross, preferred) < 0 ? -cross.normalized : cross.normalized;
        float radius = earth ? earth.radius : 0;
        float wide = radius > 0 ? Mathf.SmoothStep(0, 1, separation / radius) : 0;
        float horizon = radius > 0 && radial.magnitude > radius ? Mathf.Acos(radius / radial.magnitude) : 0;
        float tilt = Mathf.Clamp(horizon - .12f, .07f, .52f);
        // A slight oblique view exposes the solar panels at short range.
        var bearing = Quaternion.AngleAxis(26, up) * side;
        var close = bearing * Mathf.Cos(tilt) + up * Mathf.Sin(tilt);
        // A radial view from the pair's midpoint can hide a low satellite
        // behind Earth when the other one is in GEO. Look broadside instead.
        var across = Vector3.ProjectOnPlane(side + Vector3.ProjectOnPlane(up, axis) * 1.35f, axis).normalized;
        var eye = Vector3.Slerp(close, across, wide).normalized;

        // The orbit-scale models are deliberately enlarged. Use the physical
        // radii here so that nearby spacecraft do not visually interpenetrate.
        if (ship.transform.localScale != closeShipScale) ship.transform.localScale = closeShipScale;
        if (Target.transform.localScale != closeTargetScale) Target.transform.localScale = closeTargetScale;
        float halfExtent = separation * .5f + Mathf.Max(ship.radius, Target.radius);
        float halfFov = Mathf.Tan(lens.fieldOfView * .5f * Mathf.Deg2Rad);
        // Reserve room for the two instrument columns and the flight strip.
        float columnGap = Mathf.Lerp(.36f, .42f, Mathf.InverseLerp(1.33f, 1.77f, lens.aspect));
        float width = Mathf.Clamp(lens.aspect * columnGap, .2f, .85f);
        float range = Mathf.Max(.001f, halfExtent / (halfFov * width * .8f));
        if (earth && separation > .01f && wide < 1)
        {
            var position = center + eye * range;
            if (CameraVisibilityPolicy.IsOccludedByCentralBody(position, start.ToVector3(), earth) ||
                CameraVisibilityPolicy.IsOccludedByCentralBody(position, end.ToVector3(), earth))
                eye = across;
        }
        if (earth && eye == across)
        {
            range = Mathf.Max(range, HorizonDistance(radial, delta * .5f, eye, radius));
            range = Mathf.Max(range, HorizonDistance(radial + delta, -delta * .5f, eye, radius));
        }
        var rotation = Quaternion.LookRotation(-eye, up) * Quaternion.Euler(pitch, yaw, 0);
        // The nearer spacecraft sweeps farther across the screen when orbiting
        // the pair. Keep both hulls clear of the planner, even at maximum zoom.
        var area = viewport ?? new Rect(0, 0, 1, 1);
        const float margin = .015f;
        area.xMin = Mathf.Min(.45f, area.xMin + margin);
        area.xMax = Mathf.Max(.55f, area.xMax - margin);
        area.yMin = Mathf.Min(.45f, area.yMin + margin);
        // Reserve the upper flight strip only in a view that has a HUD.
        area.yMax = Mathf.Clamp(area.yMax - margin, .55f, viewport.HasValue ? .85f : 1);
        var half = Quaternion.Inverse(rotation) * delta * .5f;
        float required = Mathf.Max(CameraCalculations.RangeToFit(lens, -half, ship.radius, area),
            CameraCalculations.RangeToFit(lens, half, Target.radius, area));
        minimumZoom = Mathf.Clamp(required / range, ClosestZoom, 1);
        range = Mathf.Max(range * zoom, required);
        pivot.position = center;
        lens.nearClipPlane = Mathf.Min(previousNear, range * .12f);
        var offset = rotation * Vector3.back * range;
        lens.transform.SetLocalPositionAndRotation(pivot.InverseTransformVector(offset),
            Quaternion.Inverse(pivot.rotation) * rotation);
        return true;
    }

    // For a camera normal to the baseline, each line of sight is at least
    // the camera range long. Keep both outside the tangent cone to Earth.
    private static float HorizonDistance(Vector3 point, Vector3 toCenter, Vector3 eye, float radius)
    {
        float horizon = Mathf.Sqrt(Mathf.Max(0, point.sqrMagnitude - radius * radius));
        return -Vector3.Dot(point, toCenter) / Mathf.Max(.01f, horizon + Vector3.Dot(point, eye)) * 1.01f;
    }

    private static Vector3 PhysicalScale(NBody body, Vector3 normal)
    {
        float modelRadius = normal.x * SatelliteModel.Radius(SatelliteModel.Measure(body));
        return modelRadius > 0 ? normal * Mathf.Clamp01(body.radius / modelRadius) : normal;
    }
}
