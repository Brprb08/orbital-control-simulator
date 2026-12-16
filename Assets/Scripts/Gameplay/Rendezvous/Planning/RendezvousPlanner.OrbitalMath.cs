using System;
using Unity.Mathematics;
using Timeline = TrajectoryMatchedPredictor.EncounterTimeline;

public static partial class RendezvousPlanner
{
    private static bool TrySolveLambert(
        double3 departurePosition,
        double3 arrivalPosition,
        double mu,
        double flightTime,
        bool longWay,
        out double3 departureVelocity,
        out double3 arrivalVelocity)
    {
        departureVelocity = arrivalVelocity = default;
        double departureRadius = math.length(departurePosition);
        double arrivalRadius = math.length(arrivalPosition);
        double transferCosine = math.clamp(math.dot(departurePosition, arrivalPosition) / (departureRadius * arrivalRadius), -1, 1);
        double transferSine = Math.Sqrt(Math.Max(0, 1 - transferCosine * transferCosine)) * (longWay ? -1 : 1);
        if (Math.Abs(1 - transferCosine) < 1e-10 || Math.Abs(transferSine) < 1e-10)
            return false;
        // Universal-variable Lambert geometry; the sign selects the transfer arc.
        double geometryFactor = transferSine * Math.Sqrt(departureRadius * arrivalRadius / (1 - transferCosine));
        bool TryTimeOfFlight(double z, out double timeOfFlight, out double y)
        {
            double c = StumpffC(z), s = StumpffS(z);
            timeOfFlight = 0;
            y = 0;
            if (!(c > 0))
                return false;
            y = departureRadius + arrivalRadius + geometryFactor * (z * s - 1) / Math.Sqrt(c);
            if (!(y > 0))
                return false;
            timeOfFlight = (Math.Pow(y / c, 1.5) * s + geometryFactor * Math.Sqrt(y)) / Math.Sqrt(mu);
            return double.IsFinite(timeOfFlight);
        }

        // Scan for a flightTime-of-flight bracket, then bisect within that bracket.
        double lower = -4 * Math.PI * Math.PI;
        double upper = 4 * Math.PI * Math.PI;
        bool bracketed = false;
        double previousZ = lower;
        double previousTimeError = 0;
        bool havePrevious = false;
        for (int i = 0; i <= 256; i++)
        {
            double z = lower + (upper - lower) * i / 256.0;
            if (!TryTimeOfFlight(z, out double sampleTime, out _))
                continue;
            double timeError = sampleTime - flightTime;
            if (havePrevious && Math.Sign(timeError) != Math.Sign(previousTimeError))
            {
                lower = previousZ;
                upper = z;
                bracketed = true;
                break;
            }

            previousZ = z;
            previousTimeError = timeError;
            havePrevious = true;
        }

        if (!bracketed)
            return false;
        for (int i = 0; i < 64; i++)
        {
            double midpoint = (lower + upper) * .5;
            if (!TryTimeOfFlight(midpoint, out double sampleTime, out _))
            {
                lower = midpoint;
                continue;
            }

            if (sampleTime > flightTime)
                upper = midpoint;
            else
                lower = midpoint;
        }

        if (!TryTimeOfFlight((lower + upper) * .5, out _, out double finalY))
            return false;
        // Lagrange timeError/lagrangeG coefficients recover endpoint velocities from the arc.
        double lagrangeF = 1 - finalY / departureRadius;
        double lagrangeG = geometryFactor * Math.Sqrt(finalY / mu);
        double lagrangeGDot = 1 - finalY / arrivalRadius;
        if (Math.Abs(lagrangeG) < 1e-12)
            return false;
        departureVelocity = (arrivalPosition - lagrangeF * departurePosition) / lagrangeG;
        arrivalVelocity = (lagrangeGDot * arrivalPosition - departurePosition) / lagrangeG;
        return math.all(math.isfinite(departureVelocity)) && math.all(math.isfinite(arrivalVelocity));
    }

    private static double TransferArcPenalty(
        double3 startPosition,
        double3 transferVelocity,
        double mu,
        double flightTime,
        double targetRadius)
    {
        double endpointMaximum = Math.Max(math.length(startPosition), targetRadius);
        // Low-orbit phasing sometimes needs a visibly elliptical arc. At GEO scale,
        // the same percentage means thousands of kilometers of pointless overshoot.
        double overshootFactor = endpointMaximum > 2000 ? 1.08 : 10.0;
        double maximumAllowed = endpointMaximum * overshootFactor + 10;
        double minimumAllowed = PhysicsConstants.EarthRadiusUnits + MinimumTransferAltitudeUnits; // 20 km safety floor.
        for (int i = 1; i < 32; i++)
        {
            if (!KeplerPropagator.TryPropagateUniversal(startPosition, transferVelocity, mu, flightTime * i / 32.0, out var position, out _))
                return 1000;
            double radius = math.length(position);
            if (radius < minimumAllowed)
                return 1000 + minimumAllowed - radius;
            if (radius > maximumAllowed)
                return Math.Max(0, radius / maximumAllowed - 1);
        }

        return 0;
    }

    private static bool TimelineWithinTransferBounds(Timeline timeline, double end)
    {
        double controlledInitial = 0, controlledMaximum = 0, targetMaximum = 0;
        for (int i = 0; i <= 128; i++)
        {
            if (!timeline.TrySample(end * i / 128.0, out var sample))
                return false;
            controlledMaximum = Math.Max(controlledMaximum, math.length(sample.A));
            targetMaximum = Math.Max(targetMaximum, math.length(sample.B));
            if (i == 0)
                controlledInitial = math.length(sample.A);
            if (math.length(sample.A) < PhysicsConstants.EarthRadiusUnits + MinimumTransferAltitudeUnits)
                return false;
        }

        double endpointMaximum = Math.Max(controlledInitial, targetMaximum);
        double overshootFactor = endpointMaximum > 2000 ? 1.08 : 10.0;
        return controlledMaximum <= endpointMaximum * overshootFactor + 10;
    }

    private static double StumpffC(double z)
    {
        if (z > 1e-8)
        {
            double q = Math.Sqrt(z);
            return (1 - Math.Cos(q)) / z;
        }

        if (z < -1e-8)
        {
            double q = Math.Sqrt(-z);
            return (Math.Cosh(q) - 1) / (-z);
        }

        // Series near zero avoids cancellation in the trigonometric form.
        return .5 - z / 24 + z * z / 720 - z * z * z / 40320;
    }

    private static double StumpffS(double z)
    {
        if (z > 1e-8)
        {
            double q = Math.Sqrt(z);
            return (q - Math.Sin(q)) / (q * q * q);
        }

        if (z < -1e-8)
        {
            double q = Math.Sqrt(-z);
            return (Math.Sinh(q) - q) / (q * q * q);
        }

        // Series near zero avoids cancellation in the trigonometric form.
        return 1.0 / 6 - z / 120 + z * z / 5040 - z * z * z / 362880;
    }

    private static double VectorBudget(double[] x)
    {
        int count = (x.Length - 1) / 4;
        double total = 0;
        for (int i = 0; i < count; i++)
            total += Math.Sqrt(x[i * 3] * x[i * 3] + x[i * 3 + 1] * x[i * 3 + 1] + x[i * 3 + 2] * x[i * 3 + 2]);
        return total;
    }

    private static bool TryGetOrbitNormal(double3 position, double3 velocity, out double3 normal)
    {
        normal = double3.zero;
        if (!math.all(math.isfinite(position)) || !math.all(math.isfinite(velocity)))
            return false;

        double radius = math.length(position), speed = math.length(velocity);
        if (!double.IsFinite(radius) || !double.IsFinite(speed) || !(radius > 0) || !(speed > 0))
            return false;

        // Unit directions make the degeneracy threshold independent of orbit size and speed.
        double3 plane = math.cross(position / radius, velocity / speed);
        double planeMagnitudeSquared = math.lengthsq(plane);
        if (!double.IsFinite(planeMagnitudeSquared) || planeMagnitudeSquared <= 1e-20)
            return false;

        normal = plane / Math.Sqrt(planeMagnitudeSquared);
        return math.all(math.isfinite(normal));
    }

    private static bool Orbit(
        TrajectoryMatchedPredictionWorkItem body,
        out double axis,
        out double period,
        out double eccentricity)
    {
        axis = period = eccentricity = 0;
        // Vis-viva gives the semi-major axis; only bound orbits have a period.
        double radius = math.length(body.StartPosition);
        double inverseSemiMajorAxis = 2 / radius - math.lengthsq(body.StartVelocity) / body.Mu;
        if (!(inverseSemiMajorAxis > 0) || !double.IsFinite(inverseSemiMajorAxis))
            return false;
        axis = 1 / inverseSemiMajorAxis;
        period = 2 * Math.PI * Math.Sqrt(axis * axis * axis / body.Mu);
        double3 angularMomentum = math.cross(body.StartPosition, body.StartVelocity);
        eccentricity = math.length(math.cross(body.StartVelocity, angularMomentum) / body.Mu - body.StartPosition / radius);
        return double.IsFinite(period) && double.IsFinite(eccentricity);
    }
}
