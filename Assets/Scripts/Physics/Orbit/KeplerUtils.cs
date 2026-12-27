using System;
using UnityEngine;

/// <summary>
/// Kepler/ECI utilities: transforms classical orbital elements into ECI position/velocity.
/// Uses the standard perifocalToEci = RotationAboutZ(raan) * RotationAboutX(inclination) * RotationAboutZ(argumentOfPerigee) rotation sequence from perifocal to ECI.
/// </summary>
public static class KeplerUtils
{
    private struct Matrix3x3
    {
        public double m00, m01, m02, m10, m11, m12, m20, m21, m22;

        public static Matrix3x3 operator *(Matrix3x3 A, Matrix3x3 B)
        {
            Matrix3x3 C;
            C.m00 = A.m00 * B.m00 + A.m01 * B.m10 + A.m02 * B.m20;
            C.m01 = A.m00 * B.m01 + A.m01 * B.m11 + A.m02 * B.m21;
            C.m02 = A.m00 * B.m02 + A.m01 * B.m12 + A.m02 * B.m22;
            C.m10 = A.m10 * B.m00 + A.m11 * B.m10 + A.m12 * B.m20;
            C.m11 = A.m10 * B.m01 + A.m11 * B.m11 + A.m12 * B.m21;
            C.m12 = A.m10 * B.m02 + A.m11 * B.m12 + A.m12 * B.m22;
            C.m20 = A.m20 * B.m00 + A.m21 * B.m10 + A.m22 * B.m20;
            C.m21 = A.m20 * B.m01 + A.m21 * B.m11 + A.m22 * B.m21;
            C.m22 = A.m20 * B.m02 + A.m21 * B.m12 + A.m22 * B.m22;
            return C;
        }
    }

    private static Vector3d Mul(Matrix3x3 A, Vector3d v) =>
        new Vector3d(A.m00 * v.x + A.m01 * v.y + A.m02 * v.z,
                     A.m10 * v.x + A.m11 * v.y + A.m12 * v.z,
                     A.m20 * v.x + A.m21 * v.y + A.m22 * v.z);

    private static Matrix3x3 RotationAboutZ(double a)
    {
        double c = Math.Cos(a);
        double s = Math.Sin(a);
        return new Matrix3x3 { m00 = c, m01 = -s, m02 = 0, m10 = s, m11 = c, m12 = 0, m20 = 0, m21 = 0, m22 = 1 };
    }

    private static Matrix3x3 RotationAboutX(double a)
    {
        double c = Math.Cos(a);
        double s = Math.Sin(a);
        return new Matrix3x3 { m00 = 1, m01 = 0, m02 = 0, m10 = 0, m11 = c, m12 = -s, m20 = 0, m21 = s, m22 = c };
    }

    private static double Deg2Rad(double d) => (d % 360.0) * Math.PI / 180.0;
    // Elliptic anomalies in radians. Mean anomaly advances uniformly in time.
    internal static double MeanFromTrue(double e, double trueAnomaly)
    {
        double eccentric = Math.Atan2(Math.Sqrt(1 - e * e) * Math.Sin(trueAnomaly),
            e + Math.Cos(trueAnomaly));
        return Wrap2Pi(eccentric - e * Math.Sin(eccentric));
    }

    internal static double TrueFromMean(double e, double meanAnomaly)
    {
        double mean = Math.IEEERemainder(meanAnomaly, 2 * Math.PI);
        // E - e sin(E) is monotone and its root lies within e of the mean.
        // Safeguard Newton steps near periapsis on very eccentric orbits.
        double low = mean - e, high = mean + e, eccentric = mean;
        for (int i = 0; i < 56; i++)
        {
            double residual = eccentric - e * Math.Sin(eccentric) - mean;
            double step = residual / (1 - e * Math.Cos(eccentric));
            if (Math.Abs(step) < 1e-14) break;
            if (residual > 0) high = eccentric;
            else low = eccentric;
            double next = eccentric - step;
            eccentric = next > low && next < high ? next : (low + high) * .5;
        }
        return Wrap2Pi(Math.Atan2(Math.Sqrt(1 - e * e) * Math.Sin(eccentric), Math.Cos(eccentric) - e));
    }

    private static double Wrap2Pi(double angle)
    {
        double fullTurn = 2 * Math.PI;
        angle %= fullTurn;
        if (angle < 0)
            angle += fullTurn;
        return angle;
    }

    /// <summary>
    /// Computes ECI state from classical orbital elements (elliptic only).
    /// </summary>
    /// <param name="a">Semi-major axis (m).</param>
    /// <param name="e">Eccentricity (0 ≤ e &lt; 1).</param>
    /// <param name="iDeg">Inclination (deg).</param>
    /// <param name="raanDeg">Right ascension of the ascending node (deg).</param>
    /// <param name="argpDeg">Argument of perigee (deg).</param>
    /// <param name="trueAnomDeg">True anomaly (deg).</param>
    /// <param name="mu">Gravitational parameter μ (m³/s²).</param>
    /// <returns>(rECI [m], vECI [m/s]).</returns>
    /// <exception cref="ArgumentException">Thrown for non-elliptic or invalid elements.</exception>
    public static (Vector3d r, Vector3d v) FromElements(
        double a, double e, double iDeg, double raanDeg, double argpDeg, double trueAnomDeg, double mu)
    {
        if (!double.IsFinite(a) || !double.IsFinite(e) || !double.IsFinite(mu) ||
            !double.IsFinite(iDeg) || !double.IsFinite(raanDeg) || !double.IsFinite(argpDeg) ||
            !double.IsFinite(trueAnomDeg) || mu <= 0 || e < 0 || iDeg < 0 || iDeg > 180)
            throw new ArgumentException("Orbital elements must be finite; inclination must be 0–180 degrees.");
        if (e >= 1.0) throw new ArgumentException("Only elliptical orbits supported (e < 1).");
        if (a <= 0) throw new ArgumentException("Semi-major axis must be > 0.");

        double inclination = Deg2Rad(iDeg);
        double raan = Deg2Rad(raanDeg);
        double argumentOfPerigee = Deg2Rad(argpDeg);
        double trueAnomaly = Deg2Rad(trueAnomDeg);

        // Handle circular/equatorial degeneracies by absorbing angles consistently
        if (Math.Abs(e) < 1e-8)
        {
            trueAnomaly = Wrap2Pi(argumentOfPerigee + trueAnomaly);
            argumentOfPerigee = 0.0;
        }
        if (Math.Abs(Math.Sin(inclination)) < 1e-8)
        {
            argumentOfPerigee = Wrap2Pi(raan + argumentOfPerigee);
            raan = 0;
        }

        // Semi-latus rectum sets radius and velocity in the orbital plane.
        double p = a * (1 - e * e);
        double cosTrueAnomaly = Math.Cos(trueAnomaly);
        double sinTrueAnomaly = Math.Sin(trueAnomaly);
        double radiusMagnitude = p / (1 + e * cosTrueAnomaly);

        var perifocalPosition = new Vector3d(radiusMagnitude * cosTrueAnomaly, radiusMagnitude * sinTrueAnomaly, 0);
        var perifocalVelocity = new Vector3d(-Math.Sqrt(mu / p) * sinTrueAnomaly, Math.Sqrt(mu / p) * (e + cosTrueAnomaly), 0);

        // Rotate from the orbital plane to ECI: Rz(RAAN) * Rx(inclination) * Rz(perigee argument).
        var perifocalToEci = Mul(RotationAboutZ(raan), Mul(RotationAboutX(inclination), RotationAboutZ(argumentOfPerigee)));
        var rEci = Mul(perifocalToEci, perifocalPosition);
        var vEci = Mul(perifocalToEci, perifocalVelocity);

        if (!double.IsFinite(rEci.x) || !double.IsFinite(rEci.y) || !double.IsFinite(rEci.z) ||
            !double.IsFinite(vEci.x) || !double.IsFinite(vEci.y) || !double.IsFinite(vEci.z))
            throw new ArgumentException("Orbital elements produced a non-finite state.");
        return (rEci, vEci);
    }

    private static Matrix3x3 Mul(Matrix3x3 A, Matrix3x3 B) => A * B;
}

/// <summary>
/// Minimal double-precision 3D vector for orbital math (implicit cast to Unity's Vector3).
/// </summary>
public struct Vector3d
{
    public double x, y, z;

    public Vector3d(double x, double y, double z) { this.x = x; this.y = y; this.z = z; }

    public double magnitude => Math.Sqrt(x * x + y * y + z * z);

    public static Vector3d operator *(double s, Vector3d v) => new Vector3d(s * v.x, s * v.y, s * v.z);

    public static implicit operator Vector3(Vector3d v) => new Vector3((float)v.x, (float)v.y, (float)v.z);
}
