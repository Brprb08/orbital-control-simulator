using System;
using System.Collections.Generic;
using System.Threading;
using Unity.Mathematics;
using Coast = SatelliteContactForecast.Coast;

// All distances inside the sweep are simulation units. Both ends of a pair
// are evaluated at the same physical time, even between two warp ticks.
internal static class ConjunctionSweep
{
    internal const double Horizon = 45 * 60, WarningMeters = 2000;
    internal readonly struct Pass
    {
        internal readonly int A, B;
        internal readonly double Seconds, Meters;
        internal readonly double3 Offset, VelocityA, VelocityB;
        internal double Speed => math.length(VelocityA - VelocityB) * SimulationUnits.MetersPerUnit;
        internal Pass(int a, int b, double time, double3 offset, double3 va, double3 vb)
        {
            A = a; B = b; Seconds = time;
            Offset = offset; VelocityA = va; VelocityB = vb;
            Meters = math.length(offset) * SimulationUnits.MetersPerUnit;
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
        double3 At(double t) => ((a * t + b) * t + c) * t + p;
        for (int i = 0; i < 6; i++)
        {
            var r = At(u);
            var derivative = (3 * a * u + 2 * b) * u + c;
            double curvature = math.lengthsq(derivative) + math.dot(r, 6 * a * u + 2 * b);
            if (!(curvature > 1e-24)) break;
            double next = math.clamp(u - math.dot(r, derivative) / curvature, 0, limit);
            if (Math.Abs(next - u) < 1e-12) break;
            u = next;
        }
        if (math.lengthsq(p) <= math.lengthsq(At(u))) u = 0;
        if (math.lengthsq(At(limit)) < math.lengthsq(At(u))) u = limit;
        fraction = u;
        return math.length(At(u));
    }

    private struct Segment : IComparable<Segment>
    {
        internal int Index;
        internal double3 P, V, Q, W, Low, High;
        internal double Until, Radius;
        public int CompareTo(Segment other) => Low.x.CompareTo(other.Low.x);
        internal double3 Velocity(double dt, double u) =>
            6 * u * (1 - u) / dt * (Q - P) + (3*u*u - 4*u + 1) * V + (3*u*u - 2*u) * W;
    }

    // The caller owns the snapshots. Workers never inspect scene objects.
    // For an inspection return the closest point even when a burn clears the warning.
    internal static List<Pass> Find(Coast[] bodies, double mu, double earthRadius, double horizon,
        CancellationToken token, bool inspect = false)
    {
        var hits = new List<Pass>();
        var segments = new Segment[bodies.Length];
        double closest = double.PositiveInfinity;
        for (double start = 0; start < horizon;)
        {
            token.ThrowIfCancellationRequested();
            double end = Math.Min(horizon, start + 30), dt = end - start;
            int count = 0;
            for (int i = 0; i < bodies.Length; i++)
            {
                ref var body = ref bodies[i];
                if (body.Radius <= 0 || body.Until <= start) continue;
                var p = body.Position;
                var v = body.Velocity;
                if (!body.Advance(mu, end)) { body = default; continue; }
                double until = math.min(1, (body.Until - start) / dt);
                until = math.min(until, SatelliteContactForecast.SurfaceEntry(p, v, body, dt, earthRadius));
                // The four Bezier control points bound the complete cubic path.
                var q = body.Position;
                var w = body.Velocity;
                var s = p + v * (dt / 3);
                var t = q - w * (dt / 3);
                double pad = body.Radius + WarningMeters * .5 / SimulationUnits.MetersPerUnit;
                segments[count++] = new Segment {
                    Index = i, P = p, V = v, Q = q, W = w, Until = until, Radius = body.Radius,
                    Low = math.min(math.min(p, q), math.min(s, t)) - pad,
                    High = math.max(math.max(p, q), math.max(s, t)) + pad
                };
                if (until < 1) body = default;
            }
            if (count < 2) break;
            if (!inspect) Array.Sort(segments, 0, count);
            for (int i = 0; i < count; i++)
            {
                ref var a = ref segments[i];
                for (int j = i + 1; j < count; j++)
                {
                    ref var b = ref segments[j];
                    if (!inspect && b.Low.x > a.High.x) break;
                    if (!inspect && (math.any(a.Low > b.High) || math.any(b.Low > a.High))) continue;
                    var p = a.P - b.P;
                    var v = a.V - b.V;
                    var q = a.Q - b.Q;
                    var w = a.W - b.W;
                    double last = math.min(a.Until, b.Until);
                    double distance = Closest(p, v, q, w, dt, out double u, last);
                    if (inspect)
                    {
                        if (distance >= closest) continue;
                        closest = distance;
                        hits.Clear();
                    }
                    else
                    {
                        if (distance * SimulationUnits.MetersPerUnit > WarningMeters &&
                            distance > a.Radius + b.Radius) continue;
                        if (u == last && (last < 1 || math.dot(q, w) < 0)) continue;
                        if (u == 0 && (start > 0 || math.dot(p, v) >= 0)) continue;
                    }
                    hits.Add(new Pass(a.Index, b.Index, start + dt * u,
                        BodyPhysicsStepper.Hermite(p, v, q, w, dt, u), a.Velocity(dt,u), b.Velocity(dt,u)));
                }
            }
            start = end;
        }
        return hits;
    }

    internal static Pass? After(ManeuverNode node, NBody other, NBody earth, double epoch, double horizon)
    {
        if (node == null || !node.hasPredictedPostBurnState || node.predictedBurnEndTime <= epoch) return null;
        double elapsed = node.predictedBurnEndTime - epoch;
        double mu = PhysicsConstants.GDouble * earth.TotalMassKilograms;
        var coast = new Coast(other, earth, epoch);
        if (elapsed >= horizon || elapsed >= coast.Until || !coast.Advance(mu, elapsed)) return null;
        var pair = new[] { new Coast(node, earth), new Coast(coast.Position, coast.Velocity, other, coast.Until - elapsed) };
        var passes = Find(pair, mu, earth.radius, horizon - elapsed, default, true);
        if (passes.Count == 0) return null;
        var p = passes[0];
        return new Pass(0, 1, elapsed + p.Seconds, p.Offset, p.VelocityA, p.VelocityB);
    }
}
