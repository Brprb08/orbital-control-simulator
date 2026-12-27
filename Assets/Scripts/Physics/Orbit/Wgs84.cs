using Unity.Mathematics;
using UnityEngine;

/// Earth-relative coordinates in simulation units. Unity Y is the rotation axis.
public static class Wgs84
{
    public const double Flattening = 1.0 / 298.257223563;
    public const double AxisRatio = 1 - Flattening;
    private const double E2 = Flattening * (2 - Flattening);
    private const double A = PhysicsConstants.EarthRadiusUnits;

    // Ground station and map coordinates use the same Earth-fixed axes.
    internal static Vector3 SurfaceNormalRadians(float lon, float lat) =>
        new(-Mathf.Cos(lon) * Mathf.Cos(lat), Mathf.Sin(lat), -Mathf.Sin(lon) * Mathf.Cos(lat));

    public static double3 Normal(double3 p, double a = A)
    {
        double horizontalSq = p.x * p.x + p.z * p.z;
        if (horizontalSq == 0) return new double3(0, p.y < 0 ? -1 : 1, 0);
        // Solve for the surface normal without longitude or inverse trig.
        double y = p.y;
        for (int i = 0; i < 2; i++)
            y = p.y + a * E2 * y / math.sqrt(horizontalSq + (1 - E2) * y * y);
        return math.normalize(new double3(p.x, y, p.z));
    }

    public static double Height(double3 p, double a = A)
    {
        var n = Normal(p, a);
        return HeightAlongNormal(p, n, a);
    }

    private static double HeightAlongNormal(double3 p, double3 n, double a) =>
        math.dot(p, n) - a * math.sqrt(1 - E2 * n.y * n.y);

    // Circular map footprints approximate local curvature by a sphere while
    // retaining the correct subpoint and height. Station links use Surface directly.
    public static double3 CoverageVector(double3 p, double a)
    {
        var n = Normal(p, a);
        return n * (a + HeightAlongNormal(p, n, a));
    }

    public static double3 Surface(double3 up, double a = A)
    {
        double scale = a / math.sqrt(1 - E2 * up.y * up.y);
        return new double3(up.x, up.y * (1 - E2), up.z) * scale;
    }

    public static Vector3 Site(Vector3 up, double a) =>
        (Vector3)(float3)Surface((double3)(float3)up, a);

    // A spherical spacecraft adds its physical radius to both axes. Transform
    // points and swept paths with the same scale before testing for contact.
    internal static double ContactScaleY(double a, double padding = 0) =>
        padding == 0 ? 1 / AxisRatio : (a + padding) / (a * AxisRatio + padding);

    public static bool Inside(double3 p, double a = A, double padding = 0)
    {
        double radius = a + padding;
        if (math.lengthsq(p) > radius * radius || radius <= 0) return false;
        p.y *= ContactScaleY(a, padding);
        return math.lengthsq(p) <= radius * radius;
    }
}
