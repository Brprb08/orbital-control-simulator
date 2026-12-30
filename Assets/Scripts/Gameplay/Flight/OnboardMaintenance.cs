using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Unity.Mathematics;
using Objective = ScenarioData.Maintenance;
using Result = FormationCorrections.Result;

// The uplink delivers a slot assignment. Only this scheduler can turn it into
// burns. No station, held clock or change of camera is needed after receipt.
internal sealed class OnboardMaintenance
{
    internal const int MaxAttempts = 6;
    internal const double FuelMargin = 1.05;
    private const int WaveSize = 10;
    private const double BudgetMs = 4;

    // At high warp a few frames can consume an entire departure window.
    // Include this lead in the preview so the operator sees its fuel and ETA.
    internal static double Lead(SimContext ctx, double step)
    {
        int frames = 15 + 2 * ctx.BodyService.Bodies.Count;
        if (ctx.J2Scale != 0 || !ctx.DisableDrag) frames += 80;
        return Math.Clamp(step * frames, 60, 21600);
    }

    private sealed class Job
    {
        internal NBody Body, Leader;
        internal Objective Data;
        internal FleetOperation.Result Row;
    }

    private readonly SimContext ctx;
    private readonly Dictionary<NBody, Job> jobs = new();
    private IEnumerator work;
    private int frame = -1, orbitRevision;
    internal bool UsesOrbit(HashSet<string> ids) =>
        jobs.Values.Any(j => ids.Contains(j.Data.body) || ids.Contains(j.Data.reference));

    internal bool UsesReference(NBody body, string batch, HashSet<string> ids) =>
        Has(body, batch) && ids.Contains(jobs[body].Data.reference);

    internal void OrbitEdited(HashSet<string> ids = null)
    {
        orbitRevision++;
        if (ids == null) return;
        foreach (var j in jobs.Values.Where(j => ids.Contains(j.Data.body) || ids.Contains(j.Data.reference)).ToArray())
            End(j, FleetState.Canceled, "Spacecraft or reference orbit edited.");
    }

    private double Now => ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;

    internal OnboardMaintenance(SimContext ctx) => this.ctx = ctx;

    internal bool Busy(NBody body, string receivingBatch = null) =>
        body && jobs.TryGetValue(body, out var job) && job.Data.batch != receivingBatch;

    internal bool Has(NBody body, string batch) =>
        body && jobs.TryGetValue(body, out var job) && job.Data.batch == batch;

    internal bool Accept(GroundUplinks.Ticket ticket)
    {
        var p = ticket.Data;
        var row = ctx.Uplinks.Journal.Find(p.batch, p.body);
        var b = ticket.Body;
        if (row?.Pending != true || row.reference != p.partner || Busy(b)) return false;
        var leader = ctx.BodyService.Bodies.FirstOrDefault(x => x && x.ScenarioId == p.partner);
        if (!FormationTransfer.Shared(ctx, leader, b, out _)) return false;
        var data = new Objective {
            body = p.body, reference = p.partner, batch = p.batch, nextAttempt = Now,
            delay = p.delay, wholePlane = p.wholePlane, preferEarlier = p.preferEarlier,
            fuelLimit = p.fuelLimit, estimate = p.burns
        };
        jobs.Add(b, new Job { Body = b, Leader = leader, Data = data, Row = row });
        return true;
    }

    internal Objective[] Capture() => jobs.Values.Select(j => j.Data.Copy()).ToArray();

    internal void Restore(Objective[] saved, Dictionary<string, NBody> byId)
    {
        jobs.Clear();
        work = null;
        if (saved == null) return;
        foreach (var d in saved)
        {
            if (d?.body == null || d.reference == null) continue;
            var row = ctx.Uplinks.Journal.Find(d.batch, d.body);
            if (row?.Planning != true || row.reference != d.reference ||
                !byId.TryGetValue(d.body, out var body) || !byId.TryGetValue(d.reference, out var leader) ||
                jobs.ContainsKey(body)) continue;
            jobs.Add(body, new Job { Body = body, Leader = leader, Row = row, Data = d.Copy() });
        }
    }

    // During a radio pass the planner can finish or the first leg can ignite.
    // A cancellation is useful only until departure, and only for its own two burns.
    internal bool CanCancel(NBody body, string batch)
    {
        if (!body || batch == null) return false;
        if (jobs.TryGetValue(body, out var job)) return job.Data.batch == batch;
        if (body.Onboard.Count != 2 || body.NextCommand.burnTime <= Now) return false;
        foreach (var order in body.Onboard)
            if (order.batch != batch) return false;
        return true;
    }

    internal bool Cancel(NBody body, string batch)
    {
        if (!CanCancel(body, batch)) return false;
        if (jobs.TryGetValue(body, out var job))
            End(job, FleetState.Canceled, "Correction canceled before ignition.");
        else ctx.ManeuverNodeManager.CancelFor(body);
        return true;
    }

    internal void RemoveBody(NBody body)
    {
        if (jobs.Count == 0) return;
        foreach (var j in jobs.Values.Where(j => j.Body == body || j.Leader == body).ToArray())
            End(j, FleetState.Failed, "Spacecraft or reference lost.");
    }

    private void End(Job j, FleetState state, string reason)
    {
        jobs.Remove(j.Body);
        j.Row.state = state;
        j.Row.reason = reason;
        if (!j.Row.Active) j.Row.ended = Now;
        if (state == FleetState.Applied) ctx.Uplinks.Complete(j.Data.batch);
        ctx.Scenarios?.Modified();
    }

    private void Retry(Job j, string reason)
    {
        if (++j.Data.attempts >= MaxAttempts)
        {
            End(j, FleetState.Failed, reason);
            return;
        }
        j.Data.nextAttempt = Now + 60 * (1 << (j.Data.attempts - 1));
        j.Row.state = FleetState.Deferred;
        j.Row.reason = reason;
        ctx.Scenarios?.Modified();
    }

    internal void Tick(float dt)
    {
        if (jobs.Count == 0) { work = null; return; }
        if (dt <= 0 || !ctx.CanCommandFleet || ctx.TimeController.IsPlanningHeld) return;
        if (UnityEngine.Application.isPlaying)
        {
            if (frame == UnityEngine.Time.frameCount) return;
            frame = UnityEngine.Time.frameCount;
        }
        if (work == null)
        {
            Job next = null;
            foreach (var j in jobs.Values)
                if (Now > j.Data.nextAttempt && (next == null || j.Data.nextAttempt < next.Data.nextAttempt))
                    next = j;
            if (next == null) return;
            work = Plan(ReadyWave(next.Data.batch), dt);
        }
        if (work.Current is Task pending && !pending.IsCompleted) return;
        long start = Stopwatch.GetTimestamp();
        do
        {
            if (!work.MoveNext()) { work = null; break; }
            if (work.Current is Task) break;
        } while (Stopwatch.GetTimestamp() - start < Stopwatch.Frequency * BudgetMs / 1000);
    }

    // Capture the batch only when work is due. A closure in Tick allocates
    // on every physics step, even when the onboard queue is empty.
    private Job[] ReadyWave(string batch)
    {
        double now = Now;
        return jobs.Values.Where(j => j.Data.batch == batch && now > j.Data.nextAttempt)
            .OrderBy(j => j.Data.nextAttempt).Take(WaveSize).ToArray();
    }

    private bool Current(Job j) => jobs.TryGetValue(j.Body, out var live) && live == j;

    private bool Eligible(Job j)
    {
        if (!Current(j)) return false;
        var b = j.Body;
        var leader = j.Leader;
        // Unlimited approvals carry no finite budget. Check again after each asynchronous planning step.
        if (!b.UnlimitedPropellant && j.Data.fuelLimit <= 0)
        {
            End(j, FleetState.Blocked, "No finite fuel limit was approved. Review the correction again with finite fuel.");
            return false;
        }
        if (FormationTransfer.Shared(ctx, leader, b, out _) && b.isActiveAndEnabled && leader.isActiveAndEnabled &&
            !b.GetComponent<ConstellationMember>().MaintenanceExcluded &&
            !leader.GetComponent<ConstellationMember>().MaintenanceExcluded &&
            !ctx.ManeuverNodeManager.PlanUses(b) && !ctx.ManeuverNodeManager.PlanUses(leader)) return true;
        End(j, FleetState.Failed, "The formation or flight plan changed.");
        return false;
    }

    // Reuse the reviewed vectors as a numerical seed when there is still
    // enough lead. Preview propagates both burns again from the live state.
    private static bool Seed(Job j, double earliest, List<FormationTransfer.Arc> arcs)
    {
        var burns = j.Data.estimate;
        if (burns?.Length != 2 || burns[0].start < earliest || j.Data.attempts > 0 ||
            burns.Any(b => b.vector?.Length != 3 || b.deltaVMps <= 0)) return false;
        double3 Vector(ScenarioPlan.Command b) =>
            new double3(b.vector[0], b.vector[1], b.vector[2]) * (b.deltaVMps / SimulationUnits.MetersPerUnit);
        arcs.Add(new FormationTransfer.Arc(burns[0].start + burns[0].duration / 2,
            burns[1].start + burns[1].duration / 2, Vector(burns[0]), Vector(burns[1]), 0));
        return true;
    }

    // Other spacecraft keep flying while a sweep is in progress. Natural
    // progress through a known schedule is fine. A replacement plan, edit or
    // unscheduled change of velocity invalidates the old prediction.
    private Func<bool> WatchFlight()
    {
        var manager = ctx.ManeuverNodeManager;
        var checks = new List<Func<bool>>();
        var revision = orbitRevision;
        foreach (var b in ctx.BodyService.Bodies)
        {
            if (!b || !b.isActiveAndEnabled || b.isReferenceOrbit || b.isCentralBody) continue;
            var orders = manager.OrdersFor(b).ToArray();
            var delivered = b.cumulativeDeltaVUsed;
            var fuel = b.FuelMassKilograms;
            var member = b.GetComponent<ConstellationMember>();
            var excluded = member && member.MaintenanceExcluded;
            var config = Settings(b);
            checks.Add(() =>
            {
                if (!b || !b.isActiveAndEnabled ||
                    ctx.BodyRuntimeCoordinator.IsPendingRemoval(b) || Settings(b) != config ||
                    excluded != (member && member.MaintenanceExcluded)) return false;
                if (orders.Length == 0)
                    return manager.NextFor(b) == null && !b.isThrusting && b.cumulativeDeltaVUsed == delivered &&
                           b.FuelMassKilograms == fuel;
                return manager.OrdersFor(b).SequenceEqual(orders.Where(n => ManeuverBurnMath.GetBurnEndTime(n) > Now));
            });
        }
        return () => revision == orbitRevision && checks.All(check => check()) &&
            !ctx.Uplinks.Pending.Any(FormationClearance.Uncertain);

        static (double, double, float, float, bool, double, float, double) Settings(NBody b) =>
            (b.radius, b.DryMassKilograms, b.EffectiveThrustNewtons, b.SpecificImpulseSeconds,
                b.UnlimitedPropellant, b.J2Scale, b.EffectiveDrag, b.DragAreaSquareUnits);
    }

    private IEnumerator Plan(Job[] ready, double dt)
    {
        var rows = new List<Result>(ready.Length);
        var members = ctx.BodyService.MembershipVersion;
        var unchanged = WatchFlight();
        double waveStart = Now;
        foreach (var j in ready)
        {
            if (!Eligible(j)) continue;
            j.Row.state = FleetState.Planning;
            j.Row.reason = null;
            var d = j.Data;
            var b = j.Body;
            double start = Now;
            // Leave room for the sweep to finish at high warp. A missed
            // departure is always replanned, never shifted or backdated.
            double lead = Math.Min(21600, Lead(ctx, dt) * (1 + d.attempts));
            double earliest = Math.Max(j.Row.acknowledged + d.delay, waveStart - dt + lead);
            var arcs = new List<FormationTransfer.Arc>();
            if (!Seed(j, Math.Max(start + .02, earliest), arcs))
            {
                earliest = start + Math.Max(d.delay, lead);
                FormationTransfer.Shared(ctx, j.Leader, b, out var group);
                var transfer = new FormationTransfer(j.Leader, b, ctx.BodyService.CentralBody, start, group.Definition, true);
                foreach (var step in transfer.SearchSteps(b.state.position, b.state.velocity, start, earliest,
                             b.TotalMassKilograms, b.FuelMassKilograms, d.preferEarlier, arcs))
                    yield return null;
            }
            if (!Eligible(j)) continue;
            var order = new FleetCommand {
                Action = FleetCommand.Kind.Burn, Timing = FleetTiming.Formation, MaintainSpacing = true,
                Batch = d.batch, Reference = j.Leader, WholePlane = d.wholePlane, PreparedArcs = arcs,
                Epoch = Now, Delay = Math.Max(.02, earliest - Now), PreferEarlier = d.preferEarlier
            };
            // The expensive J2/drag propagation runs on one worker at a time.
            // Only the simulation thread reads live bodies or commits orders.
            Task solving = null;
            if (b.J2Scale != 0 || b.EffectiveDrag != 0 || j.Leader.EffectiveDrag != 0)
                order.DispatchFormation = solve => solving = Task.Run(solve);
            var review = order.Preview(ctx, b, receiving: true);
            if (solving != null)
            {
                yield return solving;
                solving.GetAwaiter().GetResult();
                if (!Eligible(j)) continue;
            }
            if (review.InSlot)
            {
                j.Row.Plan(review);
                End(j, FleetState.Applied, "Already in slot. No burn needed.");
            }
            else if (review.Error != null) Retry(j, review.Error);
            else if (!b.UnlimitedPropellant && review.Fuel > d.fuelLimit + 1e-8)
                End(j, FleetState.Blocked, "Correction exceeds the approved fuel limit.");
            else
            {
                string issue = FormationCorrections.CheckDelivery(ctx, order, review, out var result, out var forecast);
                if (forecast != null)
                {
                    var check = Task.Run(forecast);
                    yield return check;
                    issue = check.GetAwaiter().GetResult();
                    if (!Eligible(j)) continue;
                }
                if (issue == null) rows.Add(result);
                else Retry(j, issue);
            }
            yield return null;
        }

        rows.RemoveAll(r => !Has(r.Body, r.Command.Batch));
        if (rows.Count == 0) yield break;
        var proposals = rows.ToArray();
        foreach (var step in FormationCorrections.ScreenDelivery(ctx, proposals))
        {
            yield return step;
            if (members != ctx.BodyService.MembershipVersion) break;
        }
        bool valid = members == ctx.BodyService.MembershipVersion && unchanged();
        // If a layout loses a recipient during screening, retry that plane.
        // Other planes in the same upload wave were also screened against its coast.
        bool CanStart(Result row) => row.Review.Node.burnTime > Now &&
            row.Command.Blocked(ctx, row.Body, receiving: true) == null;
        var retryPlanes = proposals.Where(r => valid && r.Command.WholePlane && r.Ready &&
            (!Has(r.Body, r.Command.Batch) || !CanStart(r))).Select(r => r.Plane).ToHashSet();
        foreach (var row in proposals)
        {
            if (!Has(row.Body, row.Command.Batch)) continue;
            var j = jobs[row.Body];
            if (!Eligible(j)) continue;
            if (!valid || retryPlanes.Contains(row.Plane) || !CanStart(row))
                Retry(j, "Flight conditions changed during planning.");
            else if (!row.Ready) Retry(j, row.Blocked);
            else
            {
                row.Command.Execute(ctx, row.Review);
                j.Row.Plan(row.Review);
                End(j, FleetState.Onboard, null);
            }
        }
    }
}
