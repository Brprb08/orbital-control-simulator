using System;
using Unity.Mathematics;
using Timeline = TrajectoryMatchedPredictor.EncounterTimeline;

public static partial class RendezvousPlanner
{
    // Locate minima of squared separation using the sign of its derivative.
    // This inexpensive two-body scan only suggests times, never validates a pass.
    private static System.Collections.Generic.IEnumerable<double> NaturalPassTimes(
        TrajectoryMatchedPredictionWorkItem a, TrajectoryMatchedPredictionWorkItem b,
        double period, double horizon, System.Threading.CancellationToken cancel)
    {
        double Sample(double time, out double separation)
        {
            separation = double.PositiveInfinity;
            if (!KeplerPropagator.TryPropagateUniversal(a.StartPosition, a.StartVelocity, a.Mu, time,
                    out var pa, out var va) ||
                !KeplerPropagator.TryPropagateUniversal(b.StartPosition, b.StartVelocity, b.Mu, time,
                    out var pb, out var vb)) return double.NaN;
            separation = math.distance(pa, pb);
            return math.dot(pa - pb, va - vb);
        }

        const double start = 720; // Earliest departure plus minimum Lambert flight.
        double last = horizon - 61;
        int steps = Math.Clamp((int)Math.Ceiling((last - start) * 48 / period), 48, 4096);
        var passes = new System.Collections.Generic.List<(double distance, double time)>();
        double previous = start;
        double rate = Sample(previous, out _);
        for (int i = 1; i <= steps; i++)
        {
            cancel.ThrowIfCancellationRequested();
            double time = start + (last - start) * i / steps;
            double next = Sample(time, out _);
            if (rate < 0 && next >= 0)
            {
                double lo = previous, hi = time;
                while (hi - lo > .05)
                {
                    double mid = (lo + hi) * .5;
                    if (Sample(mid, out _) < 0) lo = mid;
                    else hi = mid;
                }
                double pass = (lo + hi) * .5;
                Sample(pass, out double distance);
                if (distance < .15 * Math.Min(math.length(a.StartPosition), math.length(b.StartPosition)))
                    passes.Add((distance, pass));
            }
            previous = time;
            rate = next;
        }
        passes.Sort();
        for (int i = 0; i < Math.Min(6, passes.Count); i++) yield return passes[i].time;
    }

    internal static bool TrySolveLambert(
        double3 departurePosition,
        double3 arrivalPosition,
        double mu,
        double flightTime,
        bool longWay,
        out double3 departureVelocity,
        out double3 arrivalVelocity, int laps = 0, bool secondRoot = false)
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

        // Each interval between successive zeros of C(z) adds one revolution.
        // Multi-revolution flight times have a minimum and two solution branches.
        double turn = 4 * Math.PI * Math.PI;
        double lower = laps == 0 ? -turn : turn * laps * laps;
        double upper = turn * (laps + 1) * (laps + 1);
        int divisions = laps == 0 ? 256 : 64;
        bool bracketed = false;
        double previousZ = lower;
        double previousTimeError = 0;
        bool havePrevious = false;
        for (int i = 0; i <= divisions; i++)
        {
            double z = lower + (upper - lower) * i / divisions;
            if (!TryTimeOfFlight(z, out double sampleTime, out _))
                continue;
            double timeError = sampleTime - flightTime;
            if (havePrevious && Math.Sign(timeError) != Math.Sign(previousTimeError) &&
                (laps == 0 || (timeError > 0) == secondRoot))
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

            if ((sampleTime > flightTime) == (previousTimeError < 0))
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

    // Radius alone proves clearance above the equatorial bounding sphere.
    // Within it, measure clearance along the local WGS84 normal.
    internal static double ClearanceDeficit(double3 position)
    {
        const double bound = PhysicsConstants.EarthRadiusUnits + MinimumTransferAltitudeUnits;
        return math.lengthsq(position) >= bound * bound ? 0 :
            Math.Max(0, MinimumTransferAltitudeUnits - Wgs84.Height(position));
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

        for (int i = 1; i < 32; i++)
        {
            if (!KeplerPropagator.TryPropagateUniversal(startPosition, transferVelocity, mu, flightTime * i / 32.0, out var position, out _))
                return 1000;
            double radius = math.length(position);
            double deficit = ClearanceDeficit(position);
            if (deficit > 0) return 1000 + deficit;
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
            if (ClearanceDeficit(sample.A) > 0)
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
