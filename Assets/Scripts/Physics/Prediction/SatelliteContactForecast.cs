using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unity.Mathematics;
using UnityEngine;

// Compare both spacecraft at the same epoch. The tracked orbit and the
// fleet-wide sweep use the same coasts, surface cutoff and worker budget.
internal static class SatelliteContactForecast
{
    internal struct Coast
    {
        internal double3 Position, Velocity;
        internal readonly double Radius, Until;
        private CoastPath path;

        internal Coast(NBody body, NBody earth, double epoch)
            : this(body.state.position - earth.state.position, body.state.velocity - earth.state.velocity,
                body, (body.NextCommand?.burnTime ?? double.PositiveInfinity) - epoch) { }

        internal Coast(ManeuverNode node, NBody earth)
            : this(node.predictedPostBurnPosition - earth.state.position, node.predictedPostBurnVelocity - earth.state.velocity,
                node.targetBody, double.PositiveInfinity, node.predictedPostBurnMassKg) { }

        internal Coast(double3 position, double3 velocity, NBody body, double until, double? mass = null)
        {
            Position = position;
            Velocity = velocity;
            Radius = body.radius;
            Until = until;
            path = new CoastPath(Position, Velocity, body, mass);
        }

        internal bool Advance(double mu, double seconds) =>
            path.At(mu, seconds, out Position, out Velocity);
    }

    internal readonly struct Hit
    {
        internal readonly int Index;
        internal readonly double Seconds;
        internal readonly Vector3[] Points;

        internal Hit(int index, double seconds, Vector3[] points)
        {
            Index = index;
            Seconds = seconds;
            Points = points;
        }
    }

    // Both contact forecasts can run together. Leave capacity for the
    // renderer and mission planning, and keep small fleets on one worker.
    internal static int WorkerCount(int tracks) =>
        Math.Clamp(Math.Min(Environment.ProcessorCount / 3, tracks / 16), 1, 4);

    // Only value snapshots enter the worker. The array belongs to this pass.
    internal static Hit Predict(Coast ship, Coast[] others, double3 center, double mu,
        double earthRadius, double horizon, CancellationToken cancel)
    {
        horizon = Math.Min(horizon, ship.Until);
        if (!(horizon > 0) || !(mu > 0) || others.Length == 0) return default;

        // Independent target ranges use the same ship epochs.
        int workers = WorkerCount(others.Length);
        if (workers < 2)
            return PredictRange(ship, others, 0, others.Length, center, mu, earthRadius, horizon, cancel);
        var hits = new Hit[workers];
        var options = new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = cancel };
        Parallel.For(0, workers, options, i =>
        {
            hits[i] = PredictRange(ship, others, i * others.Length / workers, (i + 1) * others.Length / workers,
                center, mu, earthRadius, horizon, cancel);
        });
        // Registration order wins exact ties, independent of worker completion.
        Hit first = default;
        foreach (var hit in hits)
            if (hit.Points != null && (first.Points == null || hit.Seconds < first.Seconds)) first = hit;
        return first;
    }

    private static Hit PredictRange(Coast ship, Coast[] others, int start, int end, double3 center,
        double mu, double earthRadius, double horizon, CancellationToken cancel)
    {
        var points = new List<Vector3>(512) { (center + ship.Position).ToVector3() };
        double maxStep = Math.Max(30, horizon / 2048);
        for (double t = 0; t < horizon;)
        {
            cancel.ThrowIfCancellationRequested();
            double3 p = ship.Position, v = ship.Velocity;
            double r = math.length(p);
            double speed = Math.Max(math.length(v), Math.Sqrt(mu / r));
            // Limit angular travel near periapsis, including very eccentric orbits.
            double next = Math.Min(horizon, t + Math.Min(maxStep, .02 * r / speed));
            if (!(next > t) || !ship.Advance(mu, next)) return default;
            double dt = next - t;
            double earthEntry = SurfaceEntry(p, v, ship, dt, earthRadius);
            double first = earthEntry;
            int target = -1;
            for (int i = start; i < end; i++)
            {
                ref Coast other = ref others[i];
                if (other.Radius <= 0 || other.Until <= t) continue;
                double3 q = other.Position, w = other.Velocity;
                if (!other.Advance(mu, next)) { other = default; continue; }
                double limit = SurfaceEntry(q, w, other, dt, earthRadius);
                if (ContactGeometry.RelativeContact(p - q, v - w,
                    ship.Position - other.Position, ship.Velocity - other.Velocity,
                    dt, ship.Radius + other.Radius, out double entry) &&
                    entry < first && entry < limit && t + entry * dt < other.Until)
                {
                    first = entry;
                    target = i;
                }
                if (limit <= 1) other = default;
            }
            if (target >= 0)
            {
                if (t == 0 && first == 0)
                    return new Hit(target, 0, Array.Empty<Vector3>());
                var contact = ContactGeometry.Hermite(p, v, ship.Position, ship.Velocity, dt, first);
                points.Add((center + contact).ToVector3());
                return new Hit(target, t + first * dt, points.ToArray());
            }
            if (earthEntry <= 1 || math.lengthsq(ship.Position) >
                (double)SimulationLimits.MaxBodyDistanceUnits * SimulationLimits.MaxBodyDistanceUnits)
                return default;
            points.Add((center + ship.Position).ToVector3());
            t = next;
        }
        return default;
    }

    internal static double SurfaceEntry(double3 p, double3 v, in Coast end, double dt, double radius)
    {
        var scale = new double3(1, Wgs84.ContactScaleY(radius, end.Radius), 1);
        return ContactGeometry.RelativeContact(p * scale, v * scale,
            end.Position * scale, end.Velocity * scale, dt, radius + end.Radius, out double entry)
            ? entry : double.PositiveInfinity;
    }
}
