using System;
using System.Collections.Generic;
using System.Threading;
using Unity.Mathematics;
using Work = TrajectoryMatchedPredictionWorkItem;

public static partial class RendezvousPlanner
{
    // Test a bounded set of windows for Safe and Waypoint arrivals.
    // Both approaches solve for the moving offset, including its velocity.
    private static Result TryCircularWindows(Work a, Work b, Propulsion engine, double epoch,
        double period, double targetPeriod, double radius, double targetRadius, int requestedBurnCount,
        TimingPreference preference, Settings settings, Progress progress,
        CancellationToken cancel, out double estimate)
    {
        estimate = 0;
        double horizon = settings.MaxHorizon;
        if (a.Mu != b.Mu || a.J2Scale != b.J2Scale) return null;
        bool driftOrbit = Math.Abs(radius - targetRadius) < .005 * radius;
        if (driftOrbit && (requestedBurnCount > 2 || horizon < period)) return null;
        double3 pole = math.normalizesafe(math.cross(a.StartPosition, a.StartVelocity));
        double3 otherPole = math.normalizesafe(math.cross(b.StartPosition, b.StartVelocity));
        double angle = Math.Atan2(math.dot(pole, math.cross(a.StartPosition, b.StartPosition)),
            math.dot(a.StartPosition, b.StartPosition));
        const double lead = 120;
        double speed = Math.Sqrt(a.Mu / radius) * SimulationUnits.MetersPerUnit;
        double planeCost = math.distance(pole, otherPole) * speed;
        var options = new List<Trial>();
        void CheckWindow(double departure, double flight, double3 p, double3 v, double3 guess, double limit, int count)
        {
            double arrival = departure + flight;
            if (arrival > horizon || flight < 600) return;
            double3 q = b.StartPosition, w = b.StartVelocity;
            Coast(b, ref q, ref w, arrival, b.Mass, cancel);
            if (!math.all(math.isfinite(q))) return;
            double3 target = q + settings.Goal.Offset(q, w);
            double3 targetVelocity = w + settings.Goal.OffsetVelocity(q, w, b.Mu);
            var x = new double[4 * count + 1];
            x[count * 3] = departure;
            x[count * 4 - 1] = arrival;
            // Explicit staged transfers share the orbit change across legs.
            // Include the middle impulses in the departure solve itself.
            for (int i = 1; i < count - 1; i++)
            {
                double dt = flight * i / (count - 1);
                if (!KeplerPropagator.TryPropagateUniversal(p, v + guess / SimulationUnits.MetersPerUnit,
                    a.Mu, dt, out _, out var velocity)) return;
                double3 dv = math.normalizesafe(velocity) * math.dot(guess, math.normalizesafe(v)) * .1;
                x[i * 3] = dv.x;
                x[i * 3 + 1] = dv.y;
                x[i * 3 + 2] = dv.z;
                x[count * 3 + i] = departure + dt;
            }
            if (!ShootDeparture(a, engine, p, v, target, x, ref guess,
                    out double3 finalVelocity, progress, cancel)) return;
            double3 match = (targetVelocity - finalVelocity) * SimulationUnits.MetersPerUnit;
            x[0] = guess.x;
            x[1] = guess.y;
            x[2] = guess.z;
            x[count * 3 - 3] = match.x;
            x[count * 3 - 2] = match.y;
            x[count * 3 - 1] = match.z;
            if (!BuildVectorBurns(x, engine, epoch, settings, out var burns, out double fuel,
                out double cost, out var deltaVs) || burns[count - 1].End > horizon || cost > limit) return;
            var trial = new Trial { Burns = burns, Dv = cost, Fuel = fuel, Residual = Array.Empty<double>(),
                DeltaVs = deltaVs, End = burns[count - 1].End, Parameters = x };
            if (HasMeaningfulBurns(trial)) options.Add(trial);
        }

        double n = 2 * Math.PI / period, nt = 2 * Math.PI / targetPeriod;
        double3 p = a.StartPosition, v = a.StartVelocity;
        if (driftOrbit)
        {
            progress?.SetStage("Checking phasing orbits");
            Coast(a, ref p, ref v, lead, a.Mass, cancel);
            if (!math.all(math.isfinite(p))) return null;
            double drift = angle * math.length(p) * SimulationUnits.MetersPerUnit / 3;
            estimate = Math.Sqrt(planeCost * planeCost + Math.Pow(2 * drift / horizon, 2));
            double limit = Math.Max(10, 4 * estimate);
            double laps = Math.Floor((horizon - lead - 60) / period);
            void DriftWindow(double turns, double offset)
            {
                double flight = (turns - offset) * period;
                // Include the drift the orbits would accumulate on their own.
                double gap = angle + (nt - n) * (lead + flight);
                double dv = -gap * math.length(p) * SimulationUnits.MetersPerUnit / (3 * flight);
                CheckWindow(lead, flight, p, v, math.normalizesafe(v) * dv, limit, 2);
            }
            double previousTurns = 0;
            foreach (double fraction in new[] { .25, .5, .75, 1.0 })
            {
                double turns = Math.Max(1, Math.Round(fraction * laps));
                if (turns == previousTurns) continue;
                previousTurns = turns;
                DriftWindow(turns, .1);
                DriftWindow(turns, .35);
            }
            // For a wide gap the old samples can both land on the same
            // side of the return point. Cover the rest of the last orbit.
            if (laps >= 2 && (Math.Abs(angle) > .1 || planeCost > 10))
            {
                foreach (double offset in new[] { .2, .55, .75, .9 })
                    DriftWindow(laps, offset);
                // Returning near the departure radius vector usually needs
                // less radial thrust. Account for precession accumulated over
                // the coast and bracket the return to avoid a singular solve.
                double3 q = b.StartPosition, w = b.StartVelocity;
                Coast(b, ref q, ref w, lead + laps * period, b.Mass, cancel);
                if (math.all(math.isfinite(q)))
                {
                    double turn = Math.Atan2(math.dot(pole, math.cross(p, q)), math.dot(p, q)) / (nt * period);
                    foreach (double offset in new[] { turn - .035, turn + .035 })
                        DriftWindow(laps, offset - Math.Floor(offset));
                }
            }
        }
        else
        {
            // A nominal half-ellipse can pass through the clearance zone
            // just before reaching a trailing waypoint. Also try arrivals on
            // either side of the apsis, giving a different approach angle.
            double axis = (radius + targetRadius) * .5;
            double transfer = Math.PI * Math.Sqrt(axis * axis * axis / a.Mu);
            double departure = CircularDeparture(angle, n, nt, transfer, lead);
            if (departure + .85 * transfer > horizon) return null;
            progress?.SetStage("Checking circular approaches");
            Coast(a, ref p, ref v, departure, a.Mass, cancel);
            if (!math.all(math.isfinite(p))) return null;
            double first = speed * (Math.Sqrt(2 - radius / axis) - 1);
            double second = Math.Sqrt(a.Mu / targetRadius) * SimulationUnits.MetersPerUnit *
                (1 - Math.Sqrt(2 - targetRadius / axis));
            estimate = Math.Sqrt(planeCost * planeCost + Math.Pow(first + second, 2));
            int firstCount = requestedBurnCount == 0 ? 2 : requestedBurnCount;
            int lastCount = requestedBurnCount == 0 ? 4 : requestedBurnCount;
            for (int count = firstCount; count <= lastCount; count++)
                foreach (double scale in new[] { 1.0, .92, 1.08, .85, 1.15 })
                    CheckWindow(departure, transfer * scale, p, v, math.normalizesafe(v) * first, 1.5 * estimate, count);
        }

        if (options.Count == 0) return null;
        options.Sort((x, y) => x.Dv.CompareTo(y.Dv));
        if (options.Count > 9) options.RemoveRange(9, options.Count - 9);
        // Replay actual engine duration, fuel, clearance and arrival before accepting.
        return ValidateTrials(a, b, cancel, options, preference, settings, progress, out _, phasing: true);
    }

    // First reviewable departure for a half-ellipse between different radii.
    private static double CircularDeparture(double angle, double n, double nt, double transfer, double lead)
    {
        double departure = (Math.PI - nt * transfer - angle) / (nt - n);
        double synodic = 2 * Math.PI / Math.Abs(nt - n);
        return departure + Math.Ceiling((lead - departure) / synodic) * synodic;
    }

    private static bool ShootDeparture(Work a, Propulsion engine, double3 p, double3 v,
        double3 target, double[] x, ref double3 guess, out double3 finalVelocity,
        Progress progress, CancellationToken cancel)
    {
        double3 Endpoint(double3 impulse, out double3 velocity)
        {
            progress?.BeginEvaluation();
            double mass = a.Mass;
            double3 position = p;
            velocity = v;
            int count = (x.Length - 1) / 4;
            for (int i = 0; i < count - 1; i++)
            {
                if (i > 0) impulse = new double3(x[3 * i], x[3 * i + 1], x[3 * i + 2]);
                if (engine.Finite) mass *= Math.Exp(-math.length(impulse) / (engine.Isp * 9.80665));
                velocity += impulse / SimulationUnits.MetersPerUnit;
                double dt = x[count * 3 + i + 1] - x[count * 3 + i];
                Coast(a, ref position, ref velocity, dt, mass, cancel);
                if (!math.all(math.isfinite(position))) break;
            }
            return position;
        }

        finalVelocity = default;
        const double h = .0005; // velocity perturbation in m/s
        const int iterations = 8;
        for (int iteration = 0; iteration < iterations; iteration++)
        {
            if (!math.all(math.isfinite(guess)) || math.length(guess) > 100) break;
            double3 end = Endpoint(guess, out finalVelocity);
            double3 residual = target - end;
            if (math.length(residual) * SimulationUnits.MetersPerUnit < .03) return true;
            if (iteration == iterations - 1 || !math.all(math.isfinite(end))) break;
            // A long along-track miss creates an apparent radial error when
            // measured as a chord. Correct the radius separately, still
            // checking convergence against the actual Cartesian distance.
            if (math.dot(target, end) > 0)
            {
                double3 radial = math.normalize(end);
                residual += radial * (math.length(target) - math.dot(radial, target));
            }
            var jacobian = new double3x3(
                Endpoint(guess + new double3(h, 0, 0), out _) - end,
                Endpoint(guess + new double3(0, h, 0), out _) - end,
                Endpoint(guess + new double3(0, 0, h), out _) - end);
            if (Math.Abs(math.determinant(jacobian)) < 1e-22) break;
            guess += h * math.mul(math.inverse(jacobian), residual);
        }
        return false;
    }

    private static void Coast(Work body, ref double3 p, ref double3 v, double seconds, double mass,
        CancellationToken cancel)
    {
        while (seconds > 0)
        {
            cancel.ThrowIfCancellationRequested();
            double step = Math.Min(1800, seconds);
            NativePhysics.CoastEarth(ref p, ref v, body.Mu, step, mass,
                body.DragCoefficient, body.CrossSectionArea, body.J2Scale);
            if (!math.all(math.isfinite(p)) || !math.all(math.isfinite(v)) || Wgs84.Inside(p))
            {
                p = new double3(double.NaN);
                return;
            }
            seconds -= step;
        }
    }
}
