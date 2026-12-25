using System;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Builds the geometric path of a bound two-body orbit directly from its state.
/// This is intended for rendering only: it avoids a time-horizon cutoff when a
/// maneuver creates a very long, otherwise ballistic ellipse.
/// </summary>
public static class TrajectoryConicSampler
{
    private const double MinimumEccentricityDirection = 1e-12;

    public static bool TrySampleBoundOrbit(
        Vector3 startPosition,
        Vector3 startVelocity,
        Vector3 centralPosition,
        double centralMass,
        int sampleCount,
        out Vector3[] points)
    {
        return TrySampleBoundOrbit(ToDouble3(startPosition), ToDouble3(startVelocity),
            ToDouble3(centralPosition), centralMass, sampleCount, out points);
    }

    public static bool TrySampleBoundOrbit(double3 startPosition, double3 startVelocity,
        double3 centralPosition, double centralMass, int sampleCount, out Vector3[] points,
        double minimumPeriapsis = 0, Vector3[] reuse = null)
    {
        points = Array.Empty<Vector3>();

        double mu = PhysicsConstants.GDouble * centralMass;
        if (!(mu > 0d))
            return false;

        double3 center = centralPosition;
        double3 r = startPosition - center;
        double3 v = startVelocity;
        if (!math.all(math.isfinite(r)) || !math.all(math.isfinite(v)) ||
            !math.all(math.isfinite(center)) || !double.IsFinite(mu)) return false;
        double rMagnitude = math.length(r);
        double hMagnitude = math.length(math.cross(r, v));
        if (!(rMagnitude > 1e-6d) || !(hMagnitude > 1e-10d))
            return false;

        double speedSquared = math.lengthsq(v);
        double inverseSemiMajorAxis = 2d / rMagnitude - speedSquared / mu;
        if (!(inverseSemiMajorAxis > 0d))
            return false;

        double semiMajorAxis = 1d / inverseSemiMajorAxis;
        double3 normal = math.normalize(math.cross(r, v));
        double3 radialDirection = r / rMagnitude;
        double3 eccentricityVector = math.cross(v, math.cross(r, v)) / mu - radialDirection;
        double eccentricity = math.length(eccentricityVector);
        if (!(eccentricity >= 0d) || eccentricity >= 1d - 1e-7d)
            return false;
        // h²/(mu*(1+e)) avoids subtracting nearly equal values for elongated orbits.
        if (hMagnitude * hMagnitude / (mu * (1d + eccentricity)) <= minimumPeriapsis)
            return false;

        double3 periapsisDirection = eccentricity > MinimumEccentricityDirection
            ? eccentricityVector / eccentricity
            : radialDirection;
        double3 transverseDirection = math.normalize(math.cross(normal, periapsisDirection));
        if (math.lengthsq(transverseDirection) < 1e-12d)
            return false;

        double cosTrueAnomaly = math.clamp(math.dot(periapsisDirection, radialDirection), -1d, 1d);
        double sinTrueAnomaly = math.clamp(math.dot(transverseDirection, radialDirection), -1d, 1d);
        double eccentricAnomaly;

        if (eccentricity <= MinimumEccentricityDirection)
        {
            eccentricAnomaly = Math.Atan2(sinTrueAnomaly, cosTrueAnomaly);
        }
        else
        {
            double denominator = 1d + eccentricity * cosTrueAnomaly;
            if (!(denominator > 1e-10d))
                return false;

            double cosE = (eccentricity + cosTrueAnomaly) / denominator;
            double sinE = Math.Sqrt(Math.Max(0d, 1d - eccentricity * eccentricity)) *
                          sinTrueAnomaly / denominator;
            eccentricAnomaly = Math.Atan2(sinE, cosE);
        }

        int count = Mathf.Clamp(sampleCount, 64, 2048);
        points = reuse?.Length == count + 1 ? reuse : new Vector3[count + 1];
        double semiMinorAxis = semiMajorAxis * Math.Sqrt(Math.Max(0d, 1d - eccentricity * eccentricity));

        // Redistribute eccentric anomaly toward the tight periapsis bend. This is
        // a geometric parameter, never an elapsed time or an integration step.
        double bias = 1d - Math.Sqrt(1d - eccentricity);
        double low = -Math.PI, high = Math.PI;
        for (int i = 0; i < 48; i++)
        {
            double mid = (low + high) * 0.5;
            if (mid - bias * Math.Sin(mid) < eccentricAnomaly) low = mid;
            else high = mid;
        }
        double start = (low + high) * 0.5;
        for (int i = 1; i < count; i++)
        {
            double u = start + 2d * Math.PI * i / count;
            double anomaly = u - bias * Math.Sin(u);
            double3 offset =
                periapsisDirection * (semiMajorAxis * (Math.Cos(anomaly) - eccentricity)) +
                transverseDirection * (semiMinorAxis * Math.Sin(anomaly));
            double3 position = center + offset;
            points[i] = new Vector3((float)position.x, (float)position.y, (float)position.z);
        }

        // Avoid a tiny numerical seam at the maneuver/current-state point.
        points[0] = new Vector3((float)startPosition.x, (float)startPosition.y, (float)startPosition.z);
        points[^1] = points[0];
        return true;
    }

    private static double3 ToDouble3(Vector3 value)
    {
        return new double3(value.x, value.y, value.z);
    }
}
