using System;
using Unity.Mathematics;
using UnityEngine;

public sealed class TrajectoryCentralBodyCache
{
    public const float DefaultEarthRadiusUnity = PhysicsConstants.LegacyTrajectoryEarthRadiusUnits;

    private NBody centralBody;
    private Transform centralBodyTransform;
    private float centralBodyRadiusWorld;

    public bool IsReady { get; private set; }

    public NBody CentralBody => centralBody;

    public Vector3 CenterPosition =>
        centralBodyTransform != null ? centralBodyTransform.position : Vector3.zero;

    public float RadiusWorld => centralBodyRadiusWorld;

    public TrajectoryCentralBodyCache(NBody centralBody)
    {
        Refresh(centralBody);
    }

    public void Refresh(NBody newCentralBody)
    {
        centralBody = newCentralBody;

        if (centralBody == null)
        {
            centralBodyTransform = null;
            centralBodyRadiusWorld = 0f;
            IsReady = false;
            return;
        }

        centralBodyTransform = centralBody.transform;
        centralBodyRadiusWorld = ResolveCentralBodyRadiusWorld(centralBody);
        IsReady = true;
    }

    public Vector3[] ClipTrajectorySphere(Vector3[] points)
    {
        if (points == null || points.Length < 2 || !IsReady)
            return points;

        int i = FirstSurfaceContact(points, points.Length, CenterPosition, RadiusWorld, out var hit);
        if (i < 0) return points;
        if (i == 0) return Array.Empty<Vector3>();

        var clipped = new Vector3[i + 1];
        Array.Copy(points, clipped, i);
        clipped[i] = hit;
        return clipped;
    }

    // Return the endpoint to replace, or -1 for an unobstructed path. The
    // constellation overlay can trim its own reusable buffer without a copy.
    internal static int FirstSurfaceContact(Vector3[] points, int count, Vector3 center, float radius,
        out Vector3 hit)
    {
        hit = default;
        if (count == 0 || radius <= 0) return -1;
        double scaleY = Wgs84.ContactScaleY(radius);
        double radiusSquared = (double)radius * radius;
        var b = (points[0] - center).ToDouble3();
        b.y *= scaleY;
        if (math.lengthsq(b) <= radiusSquared) return 0;

        for (int i = 1; i < count; i++)
        {
            var a = b;
            b = (points[i] - center).ToDouble3();
            b.y *= scaleY;
            var delta = b - a;
            double approach = -math.dot(a, delta);
            if (approach <= 0) continue;

            double c = math.lengthsq(a) - radiusSquared;
            double discriminant = approach * approach - math.lengthsq(delta) * c;
            if (discriminant < 0) continue;

            // The first root gives entry even if both samples are outside.
            double t = c / (approach + Math.Sqrt(discriminant));
            if (!(t >= 0 && t <= 1)) continue;
            hit = Vector3.LerpUnclamped(points[i - 1], points[i], (float)t);
            return i;
        }
        return -1;
    }

    public Vector3[] ClipToSingleOrbit(Vector3[] points, float fullTurnEpsilon, bool closeLoop = true)
    {
        if (points == null || points.Length < 3 || !IsReady)
            return points;

        Vector3 center = centralBodyTransform.position;
        Vector3 firstRadius = points[0] - center;

        if (firstRadius.sqrMagnitude < 1e-8f)
            return points;

        if (!TryComputeOrbitNormal(points, center, out Vector3 orbitNormal))
            return points;

        float threshold = Mathf.PI * 2f - fullTurnEpsilon;
        float accumulatedAngle = 0f;

        Vector3 previous = firstRadius;

        for (int i = 1; i < points.Length; i++)
        {
            Vector3 current = points[i] - center;
            float deltaAngle = SignedAngleDelta(previous, current, orbitNormal);
            float nextAccumulatedAngle = accumulatedAngle + deltaAngle;

            if (Mathf.Abs(nextAccumulatedAngle) >= threshold)
            {
                float target = Mathf.Sign(nextAccumulatedAngle) * threshold;
                float needed = target - accumulatedAngle;
                float fraction = Mathf.Clamp01(needed / deltaAngle);

                Vector3 radiusA = points[i - 1] - center;
                Vector3 radiusB = points[i] - center;

                Vector3 dirA = radiusA.normalized;
                Vector3 dirB = radiusB.normalized;

                float angleBetween = SignedAngleDelta(dirA, dirB, orbitNormal);
                Quaternion rotation = Quaternion.AngleAxis(angleBetween * fraction * Mathf.Rad2Deg, orbitNormal);
                Vector3 cutDirection = rotation * dirA;
                float cutRadius = Mathf.Lerp(radiusA.magnitude, radiusB.magnitude, fraction);

                Vector3 cutPosition = center + cutDirection * cutRadius;
                var output = new Vector3[closeLoop ? i + 2 : i + 1];
                Array.Copy(points, output, i);
                output[i] = cutPosition;
                if (closeLoop) output[i + 1] = points[0];
                return output;
            }

            accumulatedAngle = nextAccumulatedAngle;
            previous = current;
        }

        return points;
    }

    private static bool TryComputeOrbitNormal(Vector3[] points, Vector3 center, out Vector3 normal)
    {
        normal = Vector3.zero;
        Vector3? previous = null;

        for (int i = 1; i < points.Length; i++)
        {
            Vector3 a = previous ?? (points[i - 1] - center);
            Vector3 b = points[i] - center;
            Vector3 cross = Vector3.Cross(a, b);

            float magnitude = cross.magnitude;
            if (magnitude > 1e-6f)
            {
                normal = cross / magnitude;
                return true;
            }

            previous = b;
        }

        return false;
    }

    private static float SignedAngleDelta(Vector3 a, Vector3 b, Vector3 normal)
    {
        a.Normalize();
        b.Normalize();

        float sin = Vector3.Dot(normal, Vector3.Cross(a, b));
        float cos = Mathf.Clamp(Vector3.Dot(a, b), -1f, 1f);

        return Mathf.Atan2(sin, cos);
    }

    private static float ResolveCentralBodyRadiusWorld(NBody central)
    {
        SphereCollider sphereCollider = central.GetComponent<SphereCollider>();
        if (sphereCollider != null)
        {
            float maxScale = Mathf.Max(
                central.transform.lossyScale.x,
                central.transform.lossyScale.y,
                central.transform.lossyScale.z
            );

            return sphereCollider.radius * maxScale;
        }

        return central.radius;
    }
}
