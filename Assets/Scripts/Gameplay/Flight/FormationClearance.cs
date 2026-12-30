using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Unity.Mathematics;
using Timeline = TrajectoryMatchedPredictor.EncounterTimeline;
using Result = FormationCorrections.Result;

// Sweep each live trajectory once per interval. Check both the proposed and
// unchanged paths so that dropping a recipient cannot invalidate a survivor.
internal static class FormationClearance
{
    private const double Margin = 10 / SimulationUnits.MetersPerUnit;

    internal static bool Uncertain(GroundUplinks.Ticket t) =>
        t.Action != FleetCommand.Kind.Point && !t.Data.maintainSpacing && t.Data.cancelMaintenance == null;

    private sealed class Path
    {
        internal readonly NBody Body;
        internal readonly string Name;
        private readonly ManeuverBurnPredictor.Inputs inputs;
        internal bool Perturbed => inputs.J2 != 0 || inputs.Drag != 0 && inputs.Area != 0;
        internal readonly Result Proposal;
        internal readonly double Radius;
        private readonly ManeuverNode[] orders;
        private int index;
        private CoastPath coast;
        private double origin, mass, fuel;
        private double3 p, v, from, initialVelocity, min, max, forward;

        internal Path(NBody body, ManeuverNode[] orders, double epoch, Result proposal = null)
        {
            Body = body;
            Proposal = proposal;
            Radius = body.radius;
            Name = body.name;
            inputs = new ManeuverBurnPredictor.Inputs(body);
            this.orders = orders.Select(n => new ManeuverNode {
                burnTime = n.burnTime, duration = n.duration, burnType = n.burnType,
                vectorDirectionWorld = n.vectorDirectionWorld, usesVectorDirection = n.usesVectorDirection
            }).ToArray();
            origin = epoch;
            p = body.state.position;
            v = body.state.velocity;
            mass = body.TotalMassKilograms;
            fuel = body.FuelMassKilograms;
            coast = inputs.Coast(p, v);
        }

        internal double Boundary(double now, double limit)
        {
            if (index == orders.Length || Proposal != null && !Proposal.Ready) return limit;
            var node = orders[index];
            if (now < node.burnTime) return Math.Min(limit, node.burnTime);
            return Math.Min(limit, Math.Min(now + 2, ManeuverBurnMath.GetBurnEndTime(node)));
        }

        internal bool Advance(double now, double to, double mu, double centralMass, double3 center, ManeuverBurnPredictor predictor)
        {
            from = p;
            initialVelocity = v;
            if (index == orders.Length || now < orders[index].burnTime)
                return coast.At(mu, to - origin, out p, out v);

            var node = orders[index];
            if (now == origin || now == node.burnTime) predictor.ResetDirectionCaches();
            var seed = new ManeuverNode {
                targetBody = Body, burnType = node.burnType, usesVectorDirection = node.usesVectorDirection,
                vectorDirectionWorld = node.vectorDirectionWorld, hasPredictionSeed = true,
                predictionSeedPosition = p, predictionSeedVelocity = v,
                predictionSeedMassKg = mass, predictionSeedFuelKg = fuel, predictionSeedForward = forward
            };
            var prediction = predictor.Predict(seed, inputs, centralMass, center, now, now, to - now, true, false,
                now == node.burnTime ? now - origin : 0);
            forward = prediction.Forward;
            p = prediction.Position;
            v = prediction.Velocity;
            mass = prediction.MassKg;
            fuel = prediction.FuelKg;
            if (to >= ManeuverBurnMath.GetBurnEndTime(node))
            {
                index++;
                origin = to;
                coast = inputs.Coast(p, v, mass);
            }
            return math.all(math.isfinite(p)) && math.all(math.isfinite(v)) && mass > 0;
        }

        // A cubic stays inside the bounds of its four control points. Reuse
        // those bounds across the fleet, then check close pairs exactly as before.
        internal void Bound(double dt)
        {
            var a = from + initialVelocity * (dt / 3);
            var b = p - v * (dt / 3);
            min = math.min(math.min(from, a), math.min(p, b)) - Radius;
            max = math.max(math.max(from, a), math.max(p, b)) + Radius;
        }

        internal bool Above(double floor, double dt) =>
            Timeline.ClearSegment(from, from + initialVelocity * (dt / 3), p - v * (dt / 3), p, floor + Radius, 0);

        internal bool ClearOf(Path other, double dt)
        {
            if (min.x > other.max.x + Margin || other.min.x > max.x + Margin ||
                min.y > other.max.y + Margin || other.min.y > max.y + Margin ||
                min.z > other.max.z + Margin || other.min.z > max.z + Margin) return true;
            var start = from - other.from;
            var end = p - other.p;
            return Timeline.ClearSegment(start, start + (initialVelocity - other.initialVelocity) * (dt / 3),
                end - (v - other.v) * (dt / 3), end, Radius + other.Radius + Margin, 0);
        }
    }

    internal static IEnumerable Screen(SimContext ctx, double epoch, Result[] rows, string receivingBatch = null,
        double until = 0)
    {
        if (rows.Length == 0) yield break;
        var earth = ctx.BodyService.CentralBody;
        double mu = PhysicsConstants.GDouble * earth.TotalMassKilograms;
        double floor = earth.radius + SimulationLimits.MinimumTransferAltitudeUnits;
        double finish = Math.Max(until, rows.Max(r => r.CheckTime));
        void Stop(string reason)
        {
            foreach (var row in rows) row.RejectPath(reason);
        }

        var paths = new List<Path>();
        foreach (var body in ctx.BodyService.Bodies)
        {
            if (!body || body == earth || body.isReferenceOrbit || !body.isActiveAndEnabled ||
                ctx.BodyRuntimeCoordinator.IsPendingRemoval(body)) continue;
            var orders = ctx.ManeuverNodeManager.OrdersFor(body).ToArray();
            // A scheduled burn has a known cutoff. Start the segment from the
            // live mass and velocity even when ignition was before this sweep.
            bool firing = orders.Length > 0 && orders[0].burnTime <= epoch &&
                ManeuverBurnMath.GetBurnEndTime(orders[0]) > epoch;
            if (body.isThrusting && !firing ||
                ctx.Uplinks.Pending.Any(t => t.Body == body && Uncertain(t)))
            {
                Stop($"Cannot predict the path of {body.name}");
                yield break;
            }
            if (orders.Length > 0 && orders[0].burnTime < epoch && !firing)
            {
                Stop($"Wait for {body.name} to finish burning");
                yield break;
            }
            paths.Add(new Path(body, orders, epoch));
        }
        int count = paths.Count;
        foreach (var row in rows)
            paths.Add(new Path(row.Body, new[] { row.Review.Node, row.Review.Second }, epoch, row));

        var sweep = Sweep(paths, count, epoch, finish, floor, mu, earth.TotalMassKilograms, earth.state.position, Stop);
        if (receivingBatch != null && paths.Any(p => p.Perturbed))
        {
            var check = System.Threading.Tasks.Task.Run(() => { foreach (var _ in sweep) { } });
            yield return check;
            check.GetAwaiter().GetResult();
        }
        else foreach (var step in sweep) yield return step;
    }

    // All integration inputs and burn directions belong to this sweep. No
    // Unity object is queried while a spacecraft flies on the main thread.
    private static IEnumerable Sweep(List<Path> paths, int count, double epoch, double finish, double floor,
        double mu, double centralMass, double3 center, Action<string> stop)
    {
        var predictor = new ManeuverBurnPredictor();
        for (double now = epoch; now < finish;)
        {
            double to = Math.Min(now + 20, finish);
            foreach (var path in paths) to = path.Boundary(now, to);
            if (!(to > now)) { stop("Invalid burn interval"); yield break; }
            foreach (var path in paths)
            {
                if (path.Proposal != null && !path.Proposal.Ready) continue;
                if (path.Advance(now, to, mu, centralMass, center, predictor))
                {
                    path.Bound(to - now);
                    continue;
                }
                if (path.Proposal == null) { stop($"Cannot predict the path of {path.Name}"); yield break; }
                path.Proposal.RejectPath("Cannot predict the correction path");
            }
            bool any = false;
            for (int i = count; i < paths.Count; i++)
            {
                var path = paths[i];
                if (!path.Proposal.Ready) continue;
                if (!path.Above(floor, to - now))
                {
                    path.Proposal.RejectPath("Below the 20 km altitude margin");
                    continue;
                }
                for (int j = 0; j < i; j++)
                {
                    var other = paths[j];
                    if (ReferenceEquals(other.Body, path.Body) || other.Proposal != null && !other.Proposal.Ready ||
                        path.ClearOf(other, to - now)) continue;
                    path.Proposal.RejectPath($"Too close to {other.Name}");
                    other.Proposal?.RejectPath($"Too close to {path.Name}");
                    break;
                }
                any |= path.Proposal.Ready;
            }
            if (!any) yield break;
            now = to;
            yield return null;
        }
    }
}
