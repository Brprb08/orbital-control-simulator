using System;
using Unity.Mathematics;

public static class KeplerPropagator
{
    private const double Small = 1e-10;
    private const int MaxIterations = 32;

    public static bool TryPropagateUniversal(
        double3 position,
        double3 velocity,
        double mu,
        double deltaTime,
        out double3 propagatedPosition,
        out double3 propagatedVelocity)
    {
        propagatedPosition = position;
        propagatedVelocity = velocity;

        if (!(mu > 0.0) || !IsFinite(deltaTime))
            return false;

        if (Math.Abs(deltaTime) < 1e-9)
            return true;

        double initialRadius = math.length(position);
        double initialSpeedSquared = math.lengthsq(velocity);
        if (!(initialRadius > Small) || !(initialSpeedSquared > Small))
            return false;

        double sqrtMu = Math.Sqrt(mu);
        double radialVelocity0 = math.dot(position, velocity) / initialRadius;
        // Reciprocal semi-major axis; negative values describe hyperbolic motion.
        double alpha = 2.0 / initialRadius - initialSpeedSquared / mu;
        double universalAnomaly = InitialUniversalAnomaly(alpha, sqrtMu, deltaTime, initialRadius, radialVelocity0);

        if (!IsFinite(universalAnomaly))
            return false;

        // On an ellipse, sqrt(alpha) * chi is the change in eccentric anomaly.
        // It differs from the change in mean anomaly by e * (sin E1 - sin E0),
        // bounded by two radians. Keep Newton inside this bracket near periapsis.
        double low = double.NegativeInfinity, high = double.PositiveInfinity;
        if (alpha > 0)
        {
            double center = sqrtMu * alpha * deltaTime;
            double halfWidth = 2 / Math.Sqrt(alpha);
            low = center - halfWidth;
            high = center + halfWidth;
            if (universalAnomaly < low || universalAnomaly > high) universalAnomaly = center;
        }

        // Newton correction solves the universal-variable time-of-flight equation.
        for (int i = 0; i < MaxIterations; i++)
        {
            double z = alpha * universalAnomaly * universalAnomaly;
            double c = StumpffC(z);
            double s = StumpffS(z);

            double timeResidual =
                initialRadius * radialVelocity0 / sqrtMu * universalAnomaly * universalAnomaly * c +
                (1.0 - alpha * initialRadius) * universalAnomaly * universalAnomaly * universalAnomaly * s +
                initialRadius * universalAnomaly -
                sqrtMu * deltaTime;

            double timeDerivative =
                initialRadius * radialVelocity0 / sqrtMu * universalAnomaly * (1.0 - z * s) +
                (1.0 - alpha * initialRadius) * universalAnomaly * universalAnomaly * c +
                initialRadius;

            if (Math.Abs(timeDerivative) < Small)
                return false;

            double correction = timeResidual / timeDerivative;
            double next = universalAnomaly - correction;
            if (Math.Abs(correction) < 1e-9 || next == universalAnomaly)
            {
                universalAnomaly = next;
                break;
            }
            if (alpha > 0)
            {
                if (timeResidual > 0) high = universalAnomaly;
                else low = universalAnomaly;
                if (!(next > low && next < high)) next = (low + high) * .5;
                if (i == MaxIterations - 1 && high - low > 1e-9) return false;
            }
            universalAnomaly = next;
        }

        double finalZ = alpha * universalAnomaly * universalAnomaly;
        double finalC = StumpffC(finalZ);
        double finalS = StumpffS(finalZ);

        // Lagrange coefficients map the initial state onto the propagated state.
        double lagrangeF = 1.0 - universalAnomaly * universalAnomaly / initialRadius * finalC;
        double lagrangeG = deltaTime - universalAnomaly * universalAnomaly * universalAnomaly * finalS / sqrtMu;
        double3 finalPosition = lagrangeF * position + lagrangeG * velocity;
        double finalRadius = math.length(finalPosition);

        if (!(finalRadius > Small))
            return false;

        double lagrangeFDot = sqrtMu / (finalRadius * initialRadius) * (alpha * universalAnomaly * universalAnomaly * universalAnomaly * finalS - universalAnomaly);
        double lagrangeGDot = 1.0 - universalAnomaly * universalAnomaly / finalRadius * finalC;
        double3 finalVelocity = lagrangeFDot * position + lagrangeGDot * velocity;

        if (!IsFinite(finalPosition) || !IsFinite(finalVelocity))
            return false;

        propagatedPosition = finalPosition;
        propagatedVelocity = finalVelocity;
        return true;
    }

    private static double InitialUniversalAnomaly(
        double alpha,
        double sqrtMu,
        double deltaTime,
        double initialRadius,
        double radialVelocity0)
    {
        if (Math.Abs(alpha) > 1e-8)
            return sqrtMu * Math.Abs(alpha) * deltaTime;

        double denom = initialRadius * Math.Max(1e-8, Math.Abs(radialVelocity0));
        return sqrtMu * deltaTime / denom;
    }

    private static double StumpffC(double z)
    {
        if (z > 1e-8)
        {
            double sqrtZ = Math.Sqrt(z);
            return (1.0 - Math.Cos(sqrtZ)) / z;
        }

        if (z < -1e-8)
        {
            double sqrtNegZ = Math.Sqrt(-z);
            return (Math.Cosh(sqrtNegZ) - 1.0) / -z;
        }

        // Series near zero avoids cancellation in the trigonometric form.
        return 0.5 - z / 24.0 + z * z / 720.0 - z * z * z / 40320.0;
    }

    private static double StumpffS(double z)
    {
        if (z > 1e-8)
        {
            double sqrtZ = Math.Sqrt(z);
            return (sqrtZ - Math.Sin(sqrtZ)) / (sqrtZ * sqrtZ * sqrtZ);
        }

        if (z < -1e-8)
        {
            double sqrtNegZ = Math.Sqrt(-z);
            return (Math.Sinh(sqrtNegZ) - sqrtNegZ) / (sqrtNegZ * sqrtNegZ * sqrtNegZ);
        }

        // Series near zero avoids cancellation in the trigonometric form.
        return 1.0 / 6.0 - z / 120.0 + z * z / 5040.0 - z * z * z / 362880.0;
    }

    private static bool IsFinite(double value)
    {
        return !(double.IsNaN(value) || double.IsInfinity(value));
    }

    private static bool IsFinite(double3 value)
    {
        return IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);
    }
}
