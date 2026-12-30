using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unity.Mathematics;
using Coast = SatelliteContactForecast.Coast;

// All distances inside the sweep are simulation units. Both ends of a pair
// are evaluated at the same physical time, even between two warp ticks.
internal static partial class ConjunctionSweep
{
    internal const double Horizon = 45 * 60, WarningMeters = 2000;
    internal readonly struct Pass
    {
        internal readonly int A, B;
        internal readonly double Seconds, Meters;
        internal readonly double3 Offset, VelocityA, VelocityB;
        internal double Speed => math.length(VelocityA - VelocityB) * SimulationUnits.MetersPerUnit;
        internal readonly bool ClosingAtEnd;
        internal Pass(int a, int b, double time, double3 offset, double3 va, double3 vb, bool atEnd = false)
        {
            A = a; B = b; Seconds = time;
            Offset = offset; VelocityA = va; VelocityB = vb;
            Meters = math.length(offset) * SimulationUnits.MetersPerUnit;
            ClosingAtEnd = atEnd && math.dot(offset, va - vb) < 0;
        }
    }

    // Minimize squared separation on one short Hermite arc. Start with closest
    // approach on the chord, refine using both velocity and acceleration, then
    // compare the endpoints as well (including a shortened final interval).
    internal static double Closest(double3 p, double3 v, double3 q, double3 w,
        double dt, out double fraction, double limit = 1)
    {
        var d = q - p;
        double u = math.clamp(-math.dot(p, d) / math.max(1e-30, math.lengthsq(d)), 0, limit);
        var c = v * dt;
        var b = 3 * d - 2 * c - w * dt;
        var a = c + w * dt - 2 * d;
        double3 At(double t) => t == 1 ? q : ((a * t + b) * t + c) * t + p;
        for (int i = 0; i < 6; i++)
        {
            var r = At(u);
            var derivative = (3 * a * u + 2 * b) * u + c;
            double curvature = math.lengthsq(derivative) + math.dot(r, 6 * a * u + 2 * b);
            if (!(curvature > 1e-24)) break;
            double next = math.clamp(u - math.dot(r, derivative) / curvature, 0, limit);
            bool converged = Math.Abs(next - u) < 1e-12;
            u = next;
            if (converged) break;
        }
        // Near a shared endpoint the squared ranges can round to the same
        // value. Keep the interior minimum if the range rates bracket it.
        if (math.dot(p, v) >= 0 && math.lengthsq(p) <= math.lengthsq(At(u))) u = 0;
        if ((limit < 1 || math.dot(q, w) <= 0) && math.lengthsq(At(limit)) < math.lengthsq(At(u))) u = limit;
        fraction = u;
        return math.length(At(u));
    }

    private const double Interval = 30;
    internal struct Segment
    {
        internal double3 P, V, Q, W, Low, High;
        internal double Until, Radius;
        internal double3 Velocity(double dt, double u) =>
            6 * u * (1 - u) / dt * (Q - P) + (3*u*u - 4*u + 1) * V + (3*u*u - 2*u) * W;
    }

    private static void Project(Coast[] bodies, Segment[] segments, int begin, int finish,
        double mu, double earthRadius, double start, double end)
    {
        double dt = end - start;
        for (int i = begin; i < finish; i++)
        {
            ref var body = ref bodies[i];
            if (body.Radius <= 0 || body.Until <= start) { segments[i] = default; continue; }
            var p = body.Position;
            var v = body.Velocity;
            if (!body.Advance(mu, end)) { body = default; segments[i] = default; continue; }
            double until = math.min(1, (body.Until - start) / dt);
            until = math.min(until, SatelliteContactForecast.SurfaceEntry(p, v, body, dt, earthRadius));
            // The four Bezier control points bound the complete cubic path.
            var q = body.Position;
            var w = body.Velocity;
            var s = p + v * (dt / 3);
            var t = q - w * (dt / 3);
            double pad = body.Radius + WarningMeters * .5 / SimulationUnits.MetersPerUnit;
            segments[i] = new Segment {
                P = p, V = v, Q = q, W = w, Until = until, Radius = body.Radius,
                Low = math.min(math.min(p, q), math.min(s, t)) - pad,
                High = math.max(math.max(p, q), math.max(s, t)) + pad
            };
            if (until < 1) body = default;
        }
    }

    private static bool Overlap(in Segment a, in Segment b) =>
        a.Low.y <= b.High.y && a.High.y >= b.Low.y &&
        a.Low.z <= b.High.z && a.High.z >= b.Low.z &&
        a.Low.x <= b.High.x && a.High.x >= b.Low.x;

    private static void Compare(int first, int second, in Segment a, in Segment b, double start,
        double dt, List<Pass> hits, bool inspect, ref double closest)
    {
        var p = a.P - b.P;
        var v = a.V - b.V;
        var q = a.Q - b.Q;
        var w = a.W - b.W;
        if (!inspect)
        {
            double limit = math.max(a.Radius + b.Radius, WarningMeters / SimulationUnits.MetersPerUnit);
            if (BodyPhysicsStepper.ArcClearsSphere(p, v, q, w, dt, limit)) return;
        }
        double last = math.min(a.Until, b.Until);
        double distance = Closest(p, v, q, w, dt, out double u, last);
        if (inspect)
        {
            if (distance >= closest) return;
            closest = distance;
            hits.Clear();
        }
        else
        {
            if (distance * SimulationUnits.MetersPerUnit > WarningMeters &&
                distance > a.Radius + b.Radius) return;
            if (u == last && (last < 1 || math.dot(q, w) < 0)) return;
            // A closing sample at the join was excluded at the
            // end of the previous arc. This arc owns the turn.
            if (u == 0 && math.dot(p, v) >= 0) return;
        }
        hits.Add(new Pass(first, second, start + dt * u,
            BodyPhysicsStepper.Hermite(p, v, q, w, dt, u), a.Velocity(dt,u), b.Velocity(dt,u), inspect && u == last));
    }

    // Publish only completed, pass-free intervals. The mutable arcs and
    // encounter list stay with the worker until the entire job has finished.
    internal sealed class ClearPrefix
    {
        private double through;
        internal void Publish(double seconds) => Volatile.Write(ref through, seconds);
        internal bool Covers(double endOfStep) => endOfStep + Horizon < Volatile.Read(ref through);
    }

    // The caller owns the snapshots. Workers never inspect scene objects.
    // For an inspection return the closest point even when a burn clears the warning.
    internal static List<Pass> Find(Coast[] bodies, double mu, double earthRadius, double horizon,
        CancellationToken token, bool inspect = false, CoastWindow window = null, ClearPrefix clear = null)
    {
        var hits = new List<Pass>();
        var segments = window == null ? new Segment[bodies.Length] : null;
        // Sort compact keys, never the full position/velocity records.
        var keys = new double[bodies.Length];
        var order = new int[bodies.Length];
        double closest = double.PositiveInfinity;
        // Project independent spacecraft into matching 30 s arcs. Retain one
        // ordered sweep for every encounter, including cross-partition pairs.
        int workers = SatelliteContactForecast.WorkerCount(bodies.Length);
        var options = workers < 2 ? null :
            new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = token };
        double start = 0, end = 0;
        void ProjectRange(int i) => Project(bodies, segments, i * bodies.Length / workers,
            (i + 1) * bodies.Length / workers, mu, earthRadius, start, end);
        Action<int> project = options != null ? ProjectRange : null;
        for (; start < horizon; start = end)
        {
            token.ThrowIfCancellationRequested();
            end = Math.Min(horizon, start + Interval);
            if (window != null) segments = window.Row(start);
            double dt = end - start;
            if (options == null) Project(bodies, segments, 0, bodies.Length, mu, earthRadius, start, end);
            else Parallel.For(0, workers, options, project);
            int count = 0;
            for (int i = 0; i < bodies.Length; i++)
            {
                if (segments[i].Radius <= 0) continue;
                keys[count] = segments[i].Low.x;
                order[count++] = i;
            }
            if (count < 2 && window == null) break;
            if (!inspect) Array.Sort(keys, order, 0, count);
            for (int i = 0; i < count; i++)
            {
                ref var a = ref segments[order[i]];
                for (int j = i + 1; j < count; j++)
                {
                    ref var b = ref segments[order[j]];
                    if (!inspect && b.Low.x > a.High.x) break;
                    if (!inspect && !Overlap(a, b)) continue;
                    Compare(order[i], order[j], a, b, start, dt, hits, inspect, ref closest);
                }
            }
            if (hits.Count == 0 && !inspect) clear?.Publish(end);
        }
        return hits;
    }

    internal static Pass? After(ManeuverNode node, NBody other, NBody earth, double epoch, double horizon)
    {
        if (!AtCutoff(node, other, earth, epoch, out var a, out var b)) return null;
        double elapsed = node.predictedBurnEndTime - epoch;
        if (elapsed >= horizon) return null;
        double mu = PhysicsConstants.GDouble * earth.TotalMassKilograms;
        var passes = Find(new[] { a, b }, mu, earth.radius, horizon - elapsed, default, true);
        if (passes.Count == 0) return null;
        var p = passes[0];
        return new Pass(0, 1, elapsed + p.Seconds, p.Offset, p.VelocityA, p.VelocityB, p.ClosingAtEnd);
    }

    internal static bool AtCutoff(ManeuverNode node, NBody other, NBody earth, double epoch, out Coast a, out Coast b)
    {
        a = b = default;
        if (node == null || !node.hasPredictedPostBurnState || node.predictedBurnEndTime <= epoch) return false;
        double elapsed = node.predictedBurnEndTime - epoch;
        double mu = PhysicsConstants.GDouble * earth.TotalMassKilograms;
        var coast = new Coast(other, earth, epoch);
        if (elapsed >= coast.Until || !coast.Advance(mu, elapsed)) return false;
        a = new Coast(node, earth);
        b = new Coast(coast.Position, coast.Velocity, other, coast.Until - elapsed);
        return true;
    }
}
