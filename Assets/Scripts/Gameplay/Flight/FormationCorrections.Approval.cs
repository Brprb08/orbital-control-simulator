using System;
using System.Collections;
using System.Linq;
using System.IO;
using System.Runtime.Serialization;

internal sealed partial class FormationCorrections
{
    // The clearance sweep covers the surrounding fleet too. Invalidate the
    // whole review if its flight state changed while the planning clock was held.
    private Func<bool> WatchPreview()
    {
        var layout = group.Definition;
        var ground = ctx.GroundControl;
        var bodies = ctx.BodyService.Bodies.ToArray();
        var manager = ctx.ManeuverNodeManager;
        var network = ctx.Uplinks;
        var clock = ctx.BodyRuntimeCoordinator;
        // Keep the query lazy so confirmation reads the same fields again.
        var live = bodies.Select(b =>
        {
            var member = b.GetComponent<ConstellationMember>();
            return (b.state.position, b.state.velocity, b.radius, b.isActiveAndEnabled,
                b.TotalMassKilograms, b.FuelMassKilograms, b.EngineThrustNewtons,
                b.SpecificImpulseSeconds, b.ThrustScale, b.UnlimitedPropellant, b.isThrusting,
                member?.slotIndex, member?.planeIndex, member?.MaintenanceExcluded,
                clock.IsPendingRemoval(b), clock.IsImpactHeld(b), manager.NextFor(b),
                manager.CountFor(b), b.J2Scale, b.EffectiveDrag, b.DragAreaSquareUnits,
                b.ScenarioId, member?.hasDepartedIdealSlot, b.state.force);
        });
        // A node or packet can change in place while the planning clock is held.
        var orders = bodies.SelectMany(b => manager.OrdersFor(b).Select(n =>
            (b, n, n.targetBody, n.burnTime, n.duration, n.burnType, n.usesVectorDirection,
             n.vectorDirectionWorld, n.isFinalized, n.earlyCutoff, n.deliveredMps, n.batch, n.leg,
             n.moreInBatch, n.predictedBurnEndTime, n.predictedPostBurnPosition, n.predictedPostBurnVelocity,
             n.predictedPostBurnMassKg, n.predictedPostBurnFuelKg)));
        var states = live.ToArray();
        var approvedOrders = orders.ToArray();
        var stations = network.StationRevision;
        var recipients = network.Pending.Select(t => t.Body).ToArray();
        var packets = Outbox();

        // Reuse the save contract to include nested burn, prior and guidance payloads.
        // This runs only at preview and approval boundaries, never during propagation.
        byte[] Outbox()
        {
            if (network.Pending.Count == 0) return Array.Empty<byte>();
            using var stream = new MemoryStream();
            var codec = new DataContractSerializer(typeof(ScenarioData.Upload[]));
            codec.WriteObject(stream, network.Pending.Select(t => t.Data).ToArray());
            return stream.ToArray();
        }

        return () => Epoch == clock.SimulationTimeSeconds && ground == ctx.GroundControl &&
            layout.Equals(group.Definition) && bodies.SequenceEqual(ctx.BodyService.Bodies) &&
            bodies.All(b => b) && states.SequenceEqual(live) && approvedOrders.SequenceEqual(orders) &&
            stations == network.StationRevision && recipients.SequenceEqual(network.Pending.Select(t => t.Body)) &&
            packets.SequenceEqual(Outbox());
    }

    internal Result[] Recipients(Comparison comparison = null) =>
        comparison != null ? comparison.Transfers ?? Array.Empty<Result>() : Results.Where(r => r.Ready).OrderBy(r => r.Plane)
            .ThenBy(r => r.Command.Reference.GetComponent<ConstellationMember>().slotIndex).ToArray();

    internal int Approve(Result[] rows, Comparison comparison = null)
    {
        if (!Complete || rows.Length == 0 || !ctx.TimeController.IsPlanningHeld ||
            !unchanged() || !rows.SequenceEqual(Recipients(comparison))) return 0;
        foreach (var row in rows)
        {
            var order = row.Command;
            if (!row.Ready || order.Batch != null || !order.CanApply(ctx, row.Review) ||
                !FormationTransfer.Shared(ctx, order.Reference, row.Body, out var live) || live != group ||
                ctx.Uplinks.First(row.Body) != null || ctx.Uplinks.First(order.Reference) != null)
                return 0;
        }
        int sent = ctx.Uplinks.Journal.Submit(ctx, rows[0].Command, rows.Select(r => r.Review),
            rows.ToDictionary(r => r.Body, r => r.Command));
        if (sent > 0) ctx.ConstellationRegistry.Monitor.Sample(group);
        return sent;
    }

    // Recheck the newly solved two-burn transfer against the live fleet.
    internal static string CheckDelivery(SimContext ctx, FleetCommand order, FleetCommand.Review review, out Result row,
        out Func<string> forecast)
    {
        row = null;
        forecast = null;
        var body = review.Body;
        if (review.Second == null || review.Count != 0 ||
            !FormationTransfer.Shared(ctx, order.Reference, body, out var group) ||
            !ctx.ConstellationRegistry.TryGetPlaneForBody(body, out _, out var record))
            return "The formation or flight plan changed.";
        var plan = new FormationCorrections(ctx, group);
        var plane = new Plane(plan, record);
        var report = plane.Read(order.Batch);
        int index = plane.Index(body), leader = plane.Index(order.Reference);
        if (index < 0 || leader < 0 || !double.IsFinite(plane.Live[index].Phase) ||
            !double.IsFinite(plane.Live[leader].Phase))
            return "Spacecraft or reference no longer available for maintenance.";
        row = new Result(record.PlaneIndex, body, plane.Live[index].Reading.ErrorDegrees)
            { Command = order, Review = review };
        // Whole-plane reviews are checked as a set after path screening. Only
        // a partial upload must also improve each recipient in isolation.
        if (order.WholePlane) return null;
        var result = row;
        if (report.NeedsReview || !double.IsFinite(row.ErrorNow) ||
            Math.Abs(row.ErrorNow) <= plan.tolerance) return "Drift is no longer confirmed.";
        string Check() => plane.Compare(index, review, out result.CheckTime, out result.CoastError, out result.CorrectedError);
        if (!plane.Perturbed) return Check();
        forecast = Check;
        return null;
    }

    internal static IEnumerable ScreenDelivery(SimContext ctx, Result[] rows)
    {
        var command = rows[0].Command;
        if (!FormationTransfer.Shared(ctx, command.Reference, rows[0].Body, out var group))
        {
            foreach (var row in rows) row.RejectPath("Constellation unavailable");
            yield break;
        }
        var plan = new FormationCorrections(ctx, group);
        foreach (var step in plan.ScreenSet(rows, command.Batch)) yield return step;
    }

    private sealed partial class Plane
    {
        // A partial upload can leave the widest gap unchanged. Require this
        // spacecraft to improve relative to the approved anchor without increasing
        // the spread of the remaining coasting members at either checkpoint.
        internal bool CheckSet(Result[] rows, double spread, bool receiving, int approved)
        {
            bool layout = rows[0].Command.WholePlane;
            bool partial = receiving && (!layout || rows.Length != approved);
            if (partial && layout)
            {
                foreach (var row in rows)
                {
                    int i = Index(row.Body), leader = Index(row.Command.Reference);
                    if (i < 0 || leader < 0 || !ImprovesSlot(i, leader, row))
                        row.RejectPath("The partial correction would not improve spacing.");
                }
                rows = rows.Where(r => r.Ready).ToArray();
            }
            bool whole = layout && !partial;
            return rows.Length < 2 && !whole || ImprovesSpread(rows, spread, out _, out _,
                requireAll: whole, partialDelivery: partial);
        }

        private bool ImprovesSlot(int index, int leader, Result row)
        {
            var end = row.Review.Second;
            double period = plan.Period(end);
            if (!(period > 0 && period <= 172800)) return false;
            double cutoff = end.predictedBurnEndTime;
            row.CheckTime = cutoff + period;
            var p = end.predictedPostBurnPosition;
            var v = end.predictedPostBurnVelocity;
            double Distance() => Math.Abs(FormationSpacing.Wrap(future[index].Phase - future[leader].Phase));
            for (int pass = 0; pass < 2; pass++)
            {
                double at = pass == 0 ? cutoff : row.CheckTime;
                if (!Coast(cutoff, at)) return false;
                var baseline = Measure(future, at);
                double before = Distance();
                if (pass == 1 && !inputs[index].Coast(p, v, end.predictedPostBurnMassKg)
                    .At(plan.mu, period, out p, out v)) return false;
                future[index].Position = p;
                future[index].Velocity = v;
                var forecast = Measure(future, at);
                if (!(Distance() < before && forecast.SpreadDegrees <= baseline.SpreadDegrees + 1e-5)) return false;
            }
            return true;
        }
    }
}
