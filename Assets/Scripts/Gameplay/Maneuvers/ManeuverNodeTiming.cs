using UnityEngine;

public static class ManeuverNodeTiming
{
    // Center the finite burn on the high or low point of the *coast*. The burn
    // itself changes that orbit. Later drafts use the preceding cutoff, including
    // its mass, just as the maneuver predictor does.
    internal static string FindApsis(ManeuverNode node, NBody earth, double now, FleetTiming apsis,
        out double center)
    {
        center = 0;
        if (!earth || node == null || !node.targetBody || node.isFinalized ||
            node.trajectorySnapshot == null || node.trajectorySnapshot.Count < 2 ||
            apsis is not (FleetTiming.Perigee or FleetTiming.Apogee))
            return "Open a burn draft first.";

        var body = node.targetBody;
        bool later = node.hasPredictionSeed;
        double epoch = later ? node.predictionSeedTime : now;
        double first = System.Math.Max(now + BodyRuntimeCoordinator.BaseSimulationStep, later ? epoch + 1 : epoch);
        double last = node.snapshotStartTime + (node.trajectorySnapshot.Count - 1) * (double)node.snapshotDeltaTime;
        double half = ScheduledDuration(node.duration) / 2;
        const string outside = "No crossing left in this draft. Move the marker or open a new draft.";
        if (first > last) return outside;

        return FleetEvents.Find(body, earth, later ? node.predictionSeedMassKg : body.TotalMassKilograms,
            (later ? node.predictionSeedPosition : body.state.position) - earth.state.position,
            (later ? node.predictionSeedVelocity : body.state.velocity) - earth.state.velocity,
            epoch, first + half, System.Math.Min(last + half, epoch + 48 * 3600), apsis, 0,
            out center, out _, out _);
    }

    internal static double ScheduledDuration(double seconds) =>
        DurationSteps(seconds) * BodyRuntimeCoordinator.BaseSimulationStep;

    public static double DurationSteps(double seconds)
    {
        double steps = seconds / BodyRuntimeCoordinator.BaseSimulationStep;
        double nearest = System.Math.Round(steps);
        // UI durations arrive as floats. Do not round an already aligned value up a second time.
        const double floatPrecision = 1.1920928955078125e-7;
        if (System.Math.Abs(steps - nearest) <= nearest * floatPrecision) steps = nearest;
        return System.Math.Max(1, System.Math.Ceiling(steps));
    }

    // A manually entered time makes a round trip through the slider's float sample index.
    // Ignore sub-millisecond noise at a step boundary, never backdate a burn into flight.
    internal static double ManualStartStep(double requested, double now)
    {
        const double step = BodyRuntimeCoordinator.BaseSimulationStep;
        double nearest = System.Math.Round(requested / step);
        double start = requested - nearest * step > .0005 ? nearest + 1 : nearest;
        return System.Math.Max(System.Math.Ceiling(now / step), start);
    }

    // Only the first uncommitted marker follows a point around the orbit. Later markers
    // have a fixed predecessor and committed commands have an absolute ignition time.
    internal static double IgnitionTime(ManeuverNode node, BodyService bodies, double now)
    {
        if (node.isFinalized || node.hasPredictionSeed || node.burnTime > now)
            return node.burnTime;
        return TryGetBoundOrbitPeriod(bodies, node.targetBody, out float period)
            ? ResolveFutureBurnTime(node.burnTime, now, period)
            : node.burnTime;
    }

    public static bool TryGetBoundOrbitPeriod(BodyService bodyService, NBody body, out float orbitalPeriod)
    {
        orbitalPeriod = 0f;

        if (body == null || bodyService == null || bodyService.CentralBody == null)
            return false;

        var central = bodyService.CentralBody;
        var orbit = OrbitalCalculations.CalculateOrbitalParameters(
            central.TotalMassKilograms,
            central.state.position,
            body.state.position,
            body.state.velocity
        );

        if (!orbit.isValid || orbit.eccentricity >= 1f || orbit.orbitalPeriod <= 0f)
            return false;

        orbitalPeriod = orbit.orbitalPeriod;
        return true;
    }

    public static double ResolveFutureBurnTime(double burnTime, double simulationTime, float orbitalPeriod)
    {
        if (!CanWrap(orbitalPeriod) || !double.IsFinite(burnTime) || !double.IsFinite(simulationTime))
            return burnTime;

        double timeToNode = burnTime - simulationTime;
        if (timeToNode > 0f)
            return burnTime;

        double wrappedTimeToNode = WrapTimeToNode(timeToNode, orbitalPeriod);
        // A node exactly at the current phase belongs to the next orbit when rescheduled.
        if (System.Math.Abs(wrappedTimeToNode) <= 1e-10)
            wrappedTimeToNode = orbitalPeriod;

        return simulationTime + wrappedTimeToNode;
    }

    public static double GetTimeToNode(double burnTime, double simulationTime, float orbitalPeriod)
    {
        if (!double.IsFinite(burnTime) || !double.IsFinite(simulationTime))
            return float.NaN;

        double timeToNode = burnTime - simulationTime;
        if (timeToNode >= 0f || !CanWrap(orbitalPeriod))
            return timeToNode;

        return WrapTimeToNode(timeToNode, orbitalPeriod);
    }

    private static double WrapTimeToNode(double timeToNode, float orbitalPeriod)
    {
        double wrapped = timeToNode % orbitalPeriod;
        if (wrapped < 0) wrapped += orbitalPeriod;
        return System.Math.Abs(wrapped - orbitalPeriod) <= 1e-10 ? 0f : wrapped;
    }

    private static bool CanWrap(float orbitalPeriod)
    {
        return float.IsFinite(orbitalPeriod) && orbitalPeriod > 0f;
    }
}
