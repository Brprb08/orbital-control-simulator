using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unity.Mathematics;
using UnityEngine;

// The normal orbit is a coast. Compare both spacecraft at the same epoch,
// leaving the timed maneuver samples and the planned transfer line alone.
internal sealed class SatelliteContactForecast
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
                if (BodyPhysicsStepper.RelativeContact(p - q, v - w,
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
                var contact = BodyPhysicsStepper.Hermite(p, v, ship.Position, ship.Velocity, dt, first);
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
        return BodyPhysicsStepper.RelativeContact(p * scale, v * scale,
            end.Position * scale, end.Velocity * scale, dt, radius + end.Radius, out double entry)
            ? entry : double.PositiveInfinity;
    }

    private readonly List<(NBody body, double delivered)> targets = new();
    private Task<Hit> task;
    private CancellationTokenSource cancellation;
    private int revision = -1;
    private NBody tracked;
    private double requestedSeconds;
    private bool single;
    private double epoch, delivered, contactTime;
    private float nextRefresh;
    private (NBody body, double delivered) partner;
    internal Vector3[] Line { get; private set; }

    internal void Reset()
    {
        cancellation?.Cancel();
        cancellation?.Dispose();
        cancellation = null;
        task = null;
        targets.Clear();
        revision = -1;
        tracked = null;
        Line = null;
        partner = default;
    }

    private static bool CanCoast(NBody body, BodyRuntimeCoordinator runtime) =>
        body && body.isActiveAndEnabled && !body.isCentralBody && !body.isReferenceOrbit &&
        body.radius > 0 && !body.isThrusting && !runtime.IsPendingRemoval(body);

    private static bool Unchanged((NBody body, double delivered) source, BodyRuntimeCoordinator runtime, double end) =>
        CanCoast(source.body, runtime) && source.body.DeliveredDeltaVMetersPerSecond == source.delivered &&
        (source.body.NextCommand == null || source.body.NextCommand.burnTime > end);

    internal void Update(NBody ship, BodyService service, BodyRuntimeCoordinator runtime,
        TrajectoryPredictionRequest request, bool singleOrbit)
    {
        double horizon = request.Steps * (double)request.DeltaTime;
        if (!(horizon > 0) || !service || !service.CentralBody || !runtime || !CanCoast(ship, runtime))
        {
            Reset();
            return;
        }

        double now = runtime.SimulationTimeSeconds;
        if (revision != service.CoastRevision || tracked != ship || now < epoch ||
            single != singleOrbit || (now == epoch && requestedSeconds != horizon) ||
            delivered != ship.DeliveredDeltaVMetersPerSecond ||
            (Line != null && (now > contactTime || !Unchanged(partner, runtime, contactTime) ||
                !Unchanged((ship, delivered), runtime, contactTime))))
            Reset();

        if (task != null)
        {
            if (!task.IsCompleted) return;
            if (task.IsFaulted) Debug.LogException(task.Exception);
            var hit = task.Status == TaskStatus.RanToCompletion ? task.Result : default;
            task = null;
            cancellation.Dispose();
            cancellation = null;
            Line = null;
            partner = default;
            if (hit.Points != null && epoch + hit.Seconds >= now &&
                Unchanged(targets[hit.Index], runtime, epoch + hit.Seconds) &&
                Unchanged((ship, delivered), runtime, epoch + hit.Seconds))
            {
                partner = targets[hit.Index];
                contactTime = epoch + hit.Seconds;
                Line = hit.Points;
            }
            targets.Clear();
        }

        // Don't rescan a paused fleet. At high warp, a half-second of wall
        // time can move the craft a substantial fraction of an orbit.
        if (revision >= 0 && (now == epoch || (Time.unscaledTime < nextRefresh && now - epoch < 300))) return;
        revision = service.CoastRevision;
        tracked = ship;
        single = singleOrbit;
        requestedSeconds = horizon;
        epoch = now;
        delivered = ship.DeliveredDeltaVMetersPerSecond;
        nextRefresh = Time.unscaledTime + .5f;
        var earth = service.CentralBody;
        var bodies = service.Bodies;
        for (int i = 0; i < bodies.Count; i++)
        {
            var other = bodies[i];
            if (other != ship && CanCoast(other, runtime))
                targets.Add((other, other.DeliveredDeltaVMetersPerSecond));
        }
        if (targets.Count == 0) return;
        if (singleOrbit)
        {
            double period = OrbitalCalculations.TryParams(ship, service).orbitalPeriod;
            if (period > 0) horizon = Math.Min(horizon, period);
        }
        var others = new Coast[targets.Count];
        for (int i = 0; i < others.Length; i++)
            others[i] = new Coast(targets[i].body, earth, now);

        var source = new Coast(ship, earth, now);
        var center = earth.state.position;
        double mu = PhysicsConstants.GDouble * earth.TotalMassKilograms;
        double radius = earth.radius;
        cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        task = Task.Run(() => Predict(source, others, center, mu, radius, horizon, token), token);
    }
}
