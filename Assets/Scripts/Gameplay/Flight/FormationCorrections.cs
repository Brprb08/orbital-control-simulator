using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Unity.Mathematics;
using Status = FormationSpacing.Status;
using Sample = FormationSpacing.Sample;

// One disposable single-epoch forecast. Only the flight command owns the solver.
// No writes to the monitor, journal, queues or spacecraft during a preview.
internal sealed partial class FormationCorrections
{
    internal sealed class Result
    {
        internal readonly NBody Body;
        internal readonly int Plane;
        internal readonly double ErrorNow;
        internal string Blocked;
        internal FleetCommand Command;
        internal FleetCommand.Review Review;
        internal double CheckTime, CoastError, CorrectedError;
        internal bool Ready => Blocked == null && Review != null;
        internal bool Disputed;

        // A combined review can reject a path that is safe on its own.
        internal Result ForComparison()
        {
            var copy = (Result)MemberwiseClone();
            copy.Review = Review.Copy();
            return copy;
        }

        internal void RejectPath(string reason)
        {
            Blocked ??= reason;
            Review.Error = Blocked;
        }

        internal Result(int plane, NBody body, double error, string blocked = null)
        {
            Plane = plane;
            Body = body;
            ErrorNow = error;
            Blocked = blocked;
        }
    }

    internal readonly List<Result> Results = new();
    internal int Observing { get; private set; }
    internal int Excluded { get; private set; }
    internal int Busy { get; private set; }
    internal string Progress { get; private set; }
    internal bool Complete { get; private set; }
    internal readonly double Epoch;
    private readonly SimContext ctx;
    private readonly ConstellationRecord group;
    private readonly NBody earth;
    private readonly double mu;
    private readonly FormationSpacing spacing = new();
    private readonly double tolerance;
    private Func<bool> unchanged;
    internal ConstellationRecord Group => group;

    internal FormationCorrections(SimContext ctx, ConstellationRecord group)
    {
        this.ctx = ctx;
        this.group = group;
        earth = ctx.BodyService.CentralBody;
        mu = PhysicsConstants.GDouble * earth.TotalMassKilograms;
        Epoch = ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        tolerance = FormationSpacing.Threshold(group.Definition) * .5;
    }

    // The caller can yield between solver calls or stop simply by disposing the iterator.
    internal IEnumerator Run()
    {
        unchanged = WatchPreview();
        var targets = new List<(Plane plane, int index, Result row)>();
        foreach (var record in group.Planes)
        {
            if (record.Members.Count == 0) continue;
            var plane = new Plane(this, record);
            var report = plane.Read();
            Excluded += plane.Live.Count(s => s.Reading.State == Status.Excluded);
            Busy += plane.Live.Count(s => s.Reading.State == Status.Busy);
            Observing += report.Observing;
            if (report.NeedsReview || report.Eligible < 2)
            {
                string reason = report.NeedsReview ? "No majority agrees on the spacing" :
                    "Too few available members to establish a reference";
                Results.Add(new Result(record.PlaneIndex, null, double.NaN, reason) { Disputed = report.NeedsReview });
                continue;
            }
            if (report.Drifting == 0) continue;
            for (int i = 0; i < record.Members.Count; i++)
            {
                var reading = plane.Live[i].Reading;
                if (reading.State != Status.Drifting) continue;
                var row = new Result(record.PlaneIndex, record.Members[i], reading.ErrorDegrees);
                Results.Add(row);
                targets.Add((plane, i, row));
            }
        }

        Dictionary<NBody, double> receipts = null;
        if (ctx.GroundControl && targets.Count > 0)
        {
            Progress = "Checking station passes";
            var network = new GroundUplinks.Coordination(ctx.Uplinks, targets.Select(t => t.row.Body).ToArray());
            while (network.Step()) yield return null;
            receipts = network.Receipts;
        }
        foreach (var (plane, index, row) in targets)
        {
            Progress = "Checking slots and fuel";
            if (receipts != null && !receipts.ContainsKey(row.Body))
            {
                row.Blocked = "No predicted upload within 24 h";
                continue;
            }
            var leaders = plane.References(index).ToArray();
            foreach (bool early in new[] { false, true })
            {
                if (early && (row.Review != null || row.Body.J2Scale == 0)) break;
                foreach (var leader in leaders)
                {
                    var command = Command(leader, receipts, early);
                    var review = command.Preview(ctx, row.Body);
                    if (review.Error != null) row.Blocked ??= review.Error;
                    else if (row.Review == null || review.Cost < row.Review.Cost)
                    {
                        string issue = plane.Compare(index, review, out double until, out double coast, out double corrected);
                        if (issue != null) row.Blocked ??= issue;
                        else
                        {
                            row.Command = command;
                            row.Review = review;
                            row.CheckTime = until;
                            row.CoastError = coast;
                            row.CorrectedError = corrected;
                        }
                    }
                    yield return null;
                }
            }
            row.Blocked = row.Review != null ? null : row.Blocked ?? "No stable reference agrees with this slot";
        }

        Progress = "Checking paths and separation";
        foreach (var step in ScreenSet(Results.Where(r => r.Ready).ToArray()))
            yield return step;
        Complete = true;
    }

    private IEnumerable ScreenSet(Result[] proposals, string receivingBatch = null)
    {
        if (proposals.Length == 0) yield break;
        double cutoff = proposals.Max(r => r.Review.Second.predictedBurnEndTime);
        double finish = cutoff + proposals.Max(r => Period(r.Review.Second));
        // In flight, the clock advances while path screening yields. Take every
        // plane's baseline at the same epoch as the clearance paths.
        var approvedRows = receivingBatch == null ? null :
            ctx.Uplinks.Journal.Records.FirstOrDefault(op => op.id == receivingBatch)?.results;
        var planes = proposals.GroupBy(r => r.Plane).Where(g => g.Count() > 1 || g.First().Command.WholePlane).Select(g =>
        {
            var plane = new Plane(this, group.GetPlane(g.Key));
            // A ground operation can contain several independent layouts.
            int approved = approvedRows?.Count(r => r.plane == g.Key) ?? 0;
            return (plane, spread: plane.Read(receivingBatch).SpreadDegrees, proposals: g, approved);
        }).ToArray();
        foreach (var step in FormationClearance.Screen(ctx, Epoch, proposals, receivingBatch, finish))
            yield return step;
        // Recheck the surviving set together after clearance has removed any
        // blocked proposals. The player approves this exact set or dismisses it.
        foreach (var (plane, spread, batch, approved) in planes)
        {
            var rows = batch.Where(r => r.Ready).ToArray();
            if (rows.Length == 0) continue;
            bool Check() => plane.CheckSet(rows, spread, receivingBatch != null, approved);
            bool improved;
            if (receivingBatch != null && plane.Perturbed)
            {
                var check = System.Threading.Tasks.Task.Run(Check);
                yield return check;
                improved = check.GetAwaiter().GetResult();
            }
            else improved = Check();
            if (!improved)
                foreach (var row in rows) row.RejectPath("Combined burns do not improve plane spacing");
        }
    }

    private FleetCommand Command(NBody leader, Dictionary<NBody, double> receipts, bool early = false) =>
        new() { Action = FleetCommand.Kind.Burn, Timing = FleetTiming.Formation, Reference = leader,
            Epoch = Epoch, Delay = ctx.GroundControl ? OnboardMaintenance.Lead(ctx, ctx.TimeController.SimulationStepSeconds) : 60,
            EstimatedReceipts = receipts, PreferEarlier = early, MaintainSpacing = true };

    private double Period(ManeuverNode end) =>
        OrbitalCalculations.OsculatingPeriod(end.predictedPostBurnPosition, end.predictedPostBurnVelocity, mu);

    private sealed partial class Plane
    {
        private readonly FormationCorrections plan;
        private readonly IReadOnlyList<NBody> bodies;
        internal readonly Sample[] Live;
        private readonly Sample[] future;
        private readonly ManeuverBurnPredictor.Inputs[] inputs;
        private readonly ConstellationDefinition layout;
        internal bool Perturbed => inputs.Any(b => b.J2 != 0 || b.Drag != 0 && b.Area != 0);

        internal Plane(FormationCorrections plan, ConstellationPlaneRecord record)
        {
            this.plan = plan;
            bodies = record.Members.ToArray();
            layout = plan.group.Definition;
            inputs = bodies.Select(b => b ? new ManeuverBurnPredictor.Inputs(b) : default).ToArray();
            Live = new Sample[bodies.Count];
            future = new Sample[bodies.Count];
        }

        internal int Index(NBody body)
        {
            for (int i = 0; i < bodies.Count; i++)
                if (ReferenceEquals(bodies[i], body)) return i;
            return -1;
        }

        internal FormationSpacing.PlaneReading Read(string receivingBatch = null)
        {
            var monitor = plan.ctx.ConstellationRegistry.Monitor;
            for (int i = 0; i < bodies.Count; i++)
            {
                var body = bodies[i];
                Live[i] = body && body.TryGetComponent<ConstellationMember>(out var member)
                    ? monitor.Read(body, member, receivingBatch) : new Sample { Slot = -1 };
            }
            return Measure(Live, plan.Epoch);
        }

        private FormationSpacing.PlaneReading Measure(Sample[] samples, double at) =>
            plan.spacing.Measure(samples, samples.Length, layout, plan.mu, at);

        private double Error(int index, double at, double3 p, double3 v)
        {
            future[index].Position = p;
            future[index].Velocity = v;
            Measure(future, at);
            return future[index].Reading.ErrorDegrees;
        }

        // Try nearby coasting anchors against the same physical slot. A member at
        // the right angle in a different orbital plane is not a valid reference.
        internal IEnumerable<NBody> References(int index)
        {
            var normals = new List<double3>();
            var candidates = new List<int>();
            for (int i = 0; i < Live.Length; i++)
            {
                var s = Live[i];
                if (s.Reading.State != Status.Nominal) continue;
                normals.Add(math.normalizesafe(math.cross(s.Position, s.Velocity)));
                if (Math.Abs(s.Reading.ErrorDegrees) <= plan.tolerance) candidates.Add(i);
            }
            int tried = 0;
            foreach (int i in candidates.OrderBy(j => Math.Abs(Live[j].Reading.ErrorDegrees)).ThenBy(j => Live[j].Slot))
            {
                var s = Live[i];
                var normal = math.normalizesafe(math.cross(s.Position, s.Velocity));
                if (normals.Count(n => math.dot(normal, n) >= .9999996) <= normals.Count / 2) continue;
                var transfer = new FormationTransfer(bodies[i], bodies[index], plan.earth, plan.Epoch, plan.group.Definition, true);
                Array.Copy(Live, future, Live.Length);
                if (!transfer.Target(plan.Epoch, out var p, out var v) ||
                    !(Math.Abs(Error(index, plan.Epoch, p, v)) <= plan.tolerance)) continue;
                yield return bodies[i];
                if (++tried == 3) yield break;
            }
        }

        private bool Coast(double cutoff, double at)
        {
            Array.Copy(Live, future, Live.Length);
            for (int i = 0; i < Live.Length; i++)
            {
                if (!double.IsFinite(Live[i].Phase)) { future[i].Slot = -1; continue; }
                var path = inputs[i].Coast(Live[i].Position, Live[i].Velocity);
                if (!path.At(plan.mu, cutoff - plan.Epoch, out future[i].Position, out future[i].Velocity) ||
                    at > cutoff && !path.At(plan.mu, at - plan.Epoch, out future[i].Position, out future[i].Velocity))
                    return false;
            }
            return true;
        }

        // Re-measure the constellation in both futures. Testing distance to the
        // chosen leader alone can hide drift of that leader away from its peers.
        internal string Compare(int index, FleetCommand.Review review, out double until,
            out double coast, out double corrected)
        {
            coast = corrected = double.NaN;
            var end = review.Second;
            var p = end.predictedPostBurnPosition;
            var v = end.predictedPostBurnVelocity;
            double period = plan.Period(end);
            until = end.predictedBurnEndTime + period;
            if (!(period > 0 && period <= 172800)) return "Cannot check a full orbit after cutoff";
            for (int pass = 0; pass < 2; pass++)
            {
                double at = pass == 0 ? end.predictedBurnEndTime : until;
                if (!Coast(end.predictedBurnEndTime, at)) return "Cannot forecast the plane";
                Measure(future, at);
                coast = future[index].Reading.ErrorDegrees;
                if (pass == 1 && !inputs[index].Coast(p, v, end.predictedPostBurnMassKg)
                    .At(plan.mu, period, out p, out v)) return "Cannot forecast the coast after cutoff";
                corrected = Error(index, at, p, v);
                if (!double.IsFinite(coast) || !double.IsFinite(corrected))
                    return "The plane loses its common spacing during the forecast.";
                if (Math.Abs(corrected) > plan.tolerance || Math.Abs(corrected) >= Math.Abs(coast))
                    return pass == 0 ? "No improvement at cutoff" : "No lasting improvement after one orbit";
            }
            return null;
        }
    }
}
