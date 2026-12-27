using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Unity.Mathematics;

internal sealed partial class FormationCorrections
{
    // A disputed plane has no individual correction targets. Only an explicit
    // comparison can explore a new common phase. It never populates Results.
    internal sealed class Comparison
    {
        internal string Issue;
        internal int Tried;
        internal Dictionary<int, string> Skipped;
        internal Result[] Transfers;
        internal double Before, Coasting, Corrected;
    }

    // Use the same layout search as a single-plane review. Keep the selected
    // layouts private until the exact combined flight paths have cleared.
    internal IEnumerator CompareAll(Comparison combined)
    {
        var skipped = combined.Skipped = new Dictionary<int, string>();
        if (!Complete || !unchanged())
        {
            combined.Issue = "Refresh the preview";
            yield break;
        }
        var candidates = Recipients().Select(r => r.ForComparison()).ToList();
        var disputed = Results.Where(r => r.Disputed).ToArray();
        for (int i = 0; i < disputed.Length; i++)
        {
            var row = disputed[i];
            var choice = new Comparison();
            string progress = $"Plane {row.Plane + 1}   /   Review {i + 1} of {disputed.Length}";
            foreach (var step in CompareLayouts(row, choice, progress)) yield return step;
            if (choice.Transfers == null) skipped.Add(row.Plane, choice.Issue);
            else candidates.AddRange(choice.Transfers);
        }

        var rows = candidates.OrderBy(r => r.Plane).ToArray();
        while (rows.Length > 0)
        {
            if (ctx.GroundControl)
            {
                Progress = "Checking shared station capacity";
                foreach (var step in UpdateReceipts(rows)) yield return step;
            }
            if (rows.All(r => r.Ready))
            {
                Progress = "Checking paths across planes";
                foreach (var step in ScreenSet(rows)) yield return step;
            }

            // Never silently trim one layout to the survivors of a conflict.
            // Dropping a plane can free a radio slot, so forecast again.
            foreach (var row in rows.Where(r => !r.Ready))
                skipped.TryAdd(row.Plane, row.Blocked);
            var remaining = rows.Where(r => !skipped.ContainsKey(r.Plane)).ToArray();
            if (remaining.Length == rows.Length)
            {
                combined.Transfers = rows;
                yield break;
            }
            rows = remaining;
        }
        combined.Issue = "No corrections cleared the combined review.";
    }

    // Independent previews can reserve the same station at the same time.
    // Re-solve only the transfers whose estimated receipt actually changed.
    private IEnumerable UpdateReceipts(Result[] rows)
    {
        var network = new GroundUplinks.Coordination(ctx.Uplinks, rows.Select(r => r.Body).ToArray());
        while (network.Step()) yield return null;
        foreach (var row in rows)
        {
            if (!network.Receipts.TryGetValue(row.Body, out double receipt))
            {
                row.RejectPath("No predicted upload within 24 h");
                continue;
            }
            var order = row.Command;
            if (order.EstimatedReceipts.TryGetValue(row.Body, out double previous) && previous == receipt) continue;
            row.Command = Command(order.Reference, network.Receipts, order.PreferEarlier);
            row.Command.WholePlane = order.WholePlane;
            row.Review = row.Command.Preview(ctx, row.Body);
            yield return null;
            if (row.Review.Error != null || row.Review.InSlot || row.Review.AwaitPass)
                row.RejectPath(row.Review.Error ?? "The upload window changed the correction");
            else if (!order.WholePlane)
            {
                var record = group.GetPlane(row.Plane);
                var plane = new Plane(this, record);
                plane.Read();
                int index = plane.Index(row.Body);
                string issue = index < 0 ? "Refresh the preview" :
                    plane.Compare(index, row.Review, out row.CheckTime, out row.CoastError, out row.CorrectedError);
                if (issue != null) row.RejectPath(issue);
            }
        }
    }

    internal IEnumerator ComparePlane(Result disputed, Comparison comparison) =>
        CompareLayouts(disputed, comparison, "Comparing plane layouts").GetEnumerator();

    private IEnumerable CompareLayouts(Result disputed, Comparison comparison, string progress)
    {
        if (!Complete || !disputed.Disputed || !Results.Contains(disputed) ||
            Epoch != ctx.BodyRuntimeCoordinator.SimulationTimeSeconds)
        {
            comparison.Issue = "Refresh the preview";
            yield break;
        }
        var record = group.GetPlane(disputed.Plane);
        var plane = new Plane(this, record);
        var report = plane.Read();
        comparison.Before = report.SpreadDegrees;
        if (!report.NeedsReview || report.Eligible < 3 || report.Eligible != record.Members.Count)
        {
            comparison.Issue = "The whole plane needs to be available, with at least three members.";
            yield break;
        }
        // Rank candidate rotations by the sum of the shortest phase changes.
        // Keep the finite-burn comparison bounded and skip equivalent rotations.
        var anchors = plane.Anchors().ToArray();
        bool finite = record.Members.All(b => !b.UnlimitedPropellant);
        double best = double.PositiveInfinity;
        foreach (var anchor in anchors)
        {
            comparison.Tried++;
            Progress = $"{progress}   /   Layout {comparison.Tried} of {anchors.Length}";
            var targets = record.Members.Where(b => b != anchor).ToArray();
            Dictionary<NBody, double> receipts = null;
            if (ctx.GroundControl)
            {
                var network = new GroundUplinks.Coordination(ctx.Uplinks, targets);
                while (network.Step()) yield return null;
                receipts = network.Receipts;
            }

            var command = Command(anchor, receipts);
            command.WholePlane = true;
            var transfers = new List<Result>();
            string issue = null;
            double cost = 0;
            foreach (var body in targets)
            {
                var review = command.Preview(ctx, body);
                yield return null;
                if (review.InSlot) continue;
                if (review.Error != null || review.AwaitPass)
                {
                    issue = review.Error ?? "No predicted upload within 24 h";
                    break;
                }
                cost += finite ? review.Fuel : review.Cost;
                if (cost >= best) break;
                transfers.Add(new Result(disputed.Plane, body, double.NaN) { Command = command, Review = review });
            }
            if (issue != null) { comparison.Issue ??= issue; continue; }
            if (cost >= best || transfers.Count == 0) continue;
            var rows = transfers.ToArray();
            if (!plane.ImprovesSpread(rows, comparison.Before, out double coast, out double corrected))
            {
                comparison.Issue ??= "No sustained improvement in plane spacing";
                continue;
            }
            foreach (var step in FormationClearance.Screen(ctx, Epoch, rows)) yield return step;
            var blocked = rows.FirstOrDefault(r => !r.Ready);
            if (blocked != null) { comparison.Issue ??= blocked.Blocked; continue; }
            best = cost;
            comparison.Transfers = rows;
            comparison.Coasting = coast;
            comparison.Corrected = corrected;
        }
        comparison.Issue = comparison.Transfers != null ? null :
            comparison.Issue ?? "No complete plane correction found";
    }

    private sealed partial class Plane
    {
        internal IEnumerable<NBody> Anchors()
        {
            var chosen = new List<double>();
            double Distance(int i, int j) => Math.Abs(FormationSpacing.Wrap(Live[i].Phase - Live[j].Phase));
            var indices = Enumerable.Range(0, Live.Length).ToArray();
            foreach (int i in indices.OrderBy(i => indices.Sum(j => Distance(i, j))).ThenBy(i => Live[i].Slot))
            {
                if (chosen.Any(phase => Math.Abs(FormationSpacing.Wrap(phase - Live[i].Phase)) < .001)) continue;
                chosen.Add(Live[i].Phase);
                yield return bodies[i];
                if (chosen.Count == 3) yield break;
            }
        }

        // Compare all members at a common time, including those that arrived
        // earlier and any that remained on their original orbit.
        internal bool ImprovesSpread(Result[] rows, double before, out double coast, out double corrected,
            bool requireAll = true, bool partialDelivery = false)
        {
            coast = corrected = double.NaN;
            double cutoff = rows.Max(r => r.Review.Second.predictedBurnEndTime);
            double period = rows.Max(r => plan.Period(r.Review.Second));
            if (!(period > 0 && period <= 172800)) return false;
            foreach (var row in rows) row.CheckTime = cutoff + period;
            for (int pass = 0; pass < 2; pass++)
            {
                double at = cutoff + period * pass;
                if (!Coast(cutoff, at)) return false;
                var baseline = Measure(future, at);
                if (baseline.Eligible != (requireAll ? Live.Length : Live.Count(s => double.IsFinite(s.Phase)))) return false;
                coast = baseline.SpreadDegrees;
                foreach (var row in rows)
                {
                    var end = row.Review.Second;
                    int i = Index(row.Body);
                    if (i < 0) return false;
                    var path = inputs[i].Coast(end.predictedPostBurnPosition, end.predictedPostBurnVelocity,
                        end.predictedPostBurnMassKg);
                    if (!path.At(plan.mu, cutoff - end.predictedBurnEndTime, out future[i].Position, out future[i].Velocity) ||
                        pass == 1 && !path.At(plan.mu, at - end.predictedBurnEndTime, out future[i].Position, out future[i].Velocity))
                        return false;
                }
                var forecast = Measure(future, at);
                corrected = forecast.SpreadDegrees;
                if (forecast.Eligible != baseline.Eligible) return false;
                // A subset can fix its assigned slots while another member still
                // waiting for upload determines the overall spread.
                if (partialDelivery ? !(corrected <= coast + 1e-5) : !(corrected < Math.Min(before, coast))) return false;
            }
            return true;
        }
    }
}
