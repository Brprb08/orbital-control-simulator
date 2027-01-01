using System;
using Unity.Mathematics;
using Burn = TrajectoryMatchedPredictor.EncounterBurn;

public sealed partial class RendezvousPlanner
{
    private enum SearchKind { Tangential, Vector, Phasing }

    private sealed class Trial
    {
        public Burn[] Burns;
        public double[] Residual = Array.Empty<double>();
        public double Cost, Fuel, Dv, End;
        public double[] DeltaVs;
        public double[] Parameters;
    }

    // A tangential seed has one signed impulse per burn. A vector seed has three
    // components per burn, followed by centers, optional intercept time and a route tag.
    // Filtering checks the same constraints without allocating a schedule for every seed.
    private bool TryBuildBurns(double[] x, SearchKind kind, Trial trial = null)
    {
        bool vector = kind != SearchKind.Tangential;
        bool intercept = settings.Goal.Mode == ArrivalMode.Intercept;
        int count = vector ? (x.Length - 1) / 4 : x.Length / 2;
        if (count < (intercept ? 1 : 2) || count > 4) return false;
        if (vector && x.Length != count * 4 + (intercept ? 2 : 1)) return false;

        int centers = vector ? count * 3 : count;
        if (trial != null)
        {
            trial.Burns = new Burn[count];
            trial.DeltaVs = new double[count];
        }
        double used = 0, totalDv = 0, previousEnd = 0;
        const double g0 = PhysicsConstants.StandardGravityMetersPerSecondSquared;
        double exhaustSpeed = engine.Isp * g0;
        double mass = engine.DryMass + engine.FuelMass;
        for (int i = 0; i < count; i++)
        {
            double3 impulse = vector ? new double3(x[i * 3], x[i * 3 + 1], x[i * 3 + 2]) : default;
            double requested = vector ? math.length(impulse) : Math.Abs(x[i]);
            if (!(requested > 1e-4) || requested > settings.MaxBurnDeltaV)
                return false;
            // Invert the rocket equation to find propellant for the requested delta-v.
            double consumed = engine.Finite ? mass * (1 - Math.Exp(-requested / exhaustSpeed)) : 0;
            if (consumed > engine.FuelMass - used)
                return false;
            double duration = engine.Finite ? consumed * engine.Isp * g0 / engine.Thrust : requested * mass / engine.Thrust;
            if (!(duration > 0) || duration > settings.MaxBurnDuration)
                return false;
            double start = x[centers + i] - duration * .5;
            // Use the same double-precision absolute boundaries as live flight.
            double absoluteStart = epoch + start, absoluteEnd = absoluteStart + duration;
            if (!double.IsFinite(absoluteStart) || !double.IsFinite(absoluteEnd))
                return false;
            if (absoluteEnd <= absoluteStart)
                return false;
            start = absoluteStart - epoch;
            duration = absoluteEnd - absoluteStart;
            if (start < 10 || (i > 0 && start < previousEnd + 10))
                return false;
            consumed = engine.Finite ? duration * engine.Thrust / exhaustSpeed : 0;
            if (consumed > engine.FuelMass - used)
                return false;
            double deltaV = engine.Finite ? exhaustSpeed * Math.Log(mass / (mass - consumed))
                : duration * engine.Thrust / mass;
            if (!double.IsFinite(deltaV) || deltaV > settings.MaxBurnDeltaV || duration > settings.MaxBurnDuration)
                return false;

            if (trial != null)
            {
                trial.DeltaVs[i] = deltaV;
                trial.Burns[i] = vector
                    ? new Burn(start, duration, impulse, engine.Thrust, engine.DryMass, engine.FuelMass, engine.Isp, engine.Finite)
                    : new Burn(start, duration, x[i] >= 0 ? BurnType.Prograde : BurnType.Retrograde,
                        engine.Thrust, engine.DryMass, engine.FuelMass, engine.Isp, engine.Finite);
            }
            previousEnd = start + duration;
            totalDv += deltaV;
            used += consumed;
            mass -= consumed;
        }

        if (totalDv > settings.MaxVectorDeltaV) return false;
        if (trial != null)
        {
            trial.Parameters = x;
            trial.Dv = totalDv;
            trial.Fuel = used;
            trial.End = intercept ? x[x.Length - 2] : previousEnd;
        }
        return true;
    }

    private Trial Evaluate(double[] x, SearchKind kind, float coastStep = 2f, double[] bias = null)
    {
        cancel.ThrowIfCancellationRequested();
        progress?.BeginEvaluation();
        var trial = new Trial();
        if (!TryBuildBurns(x, kind, trial) || !double.IsFinite(trial.End) || trial.End > planningHorizon ||
            trial.End < trial.Burns[trial.Burns.Length - 1].End ||
            (kind == SearchKind.Tangential && trial.End < 60)) return null;
        if (!TrajectoryMatchedPredictor.TryPropagatePairToTime(a, b, trial.End, cancel,
            out var state, trial.Burns, coastStep)) return null;

        double[] residual = ArrivalResidual(state, settings.Goal, b.Mu);
        // Only vector seeds have a route tag. A negative tag constrains intermediate waypoints too.
        if (kind == SearchKind.Vector && x[x.Length - 1] < 0)
        {
            int route = (int)-x[x.Length - 1];
            int count = trial.Burns.Length;
            Array.Resize(ref residual, 6 + 3 * (count - 2));
            for (int stage = 1; stage < count - 1; stage++)
            {
                double time = x[count * 3 + stage];
                if (!TrajectoryMatchedPredictor.TryPropagatePairToTime(a, b, time, cancel,
                    out var waypoint, trial.Burns, coastStep)) return null;
                double3 offset = RouteOffset(route, stage, count, waypoint.B, waypoint.VB);
                double3 error = (waypoint.A - waypoint.B - offset) * SimulationUnits.MetersPerUnit;
                int index = 6 + 3 * (stage - 1);
                residual[index] = error.x;
                residual[index + 1] = error.y;
                residual[index + 2] = error.z;
            }
        }

        trial.Residual = residual;
        for (int i = 0; i < residual.Length; i++)
        {
            if (bias != null && i < bias.Length) residual[i] += bias[i];
            trial.Cost += residual[i] * residual[i];
        }
        return trial;
    }
}
