using System;
using System.Collections.Generic;
using System.Linq;

// Save records contain values only. Append new states at the end to keep older saves readable.
public enum FleetState
{
    Waiting, Uploading, Onboard, Executing, Verified, Applied, Partial, Failed,
    Expired, Blocked, Withdrawn, Canceled, Interrupted, Unverified, Planning, Deferred
}

public sealed class FleetOperation
{
    public string id, title, reference;
    public double created, amount, delay, degrees, lifetime;
    public int kind, direction, timing;
    public bool ground, byDuration, preferEarlier, maintainSpacing;
    public Result[] results;

    public sealed class Result
    {
        public string body, name, group, reason, reference;
        public int plane, slot, station, completed;
        public FleetState state;
        public double acknowledged, scheduled, ended, first, second, actual;
        public bool mismatch;
        // Missing in older saves. A genuine zero error is a valid measurement.
        public bool arrivalRecorded;
        public double arrivalMeters, arrivalMps;

        internal bool ArrivalMissed => arrivalRecorded && !FormationTransfer.WithinSlot(arrivalMeters,arrivalMps);
        internal bool Successful => state==FleetState.Applied || state==FleetState.Verified && !ArrivalMissed;

        internal double Expected => first+second;
        internal bool Pending => state is FleetState.Waiting or FleetState.Uploading or FleetState.Interrupted;
        internal bool Planning => state is FleetState.Planning or FleetState.Deferred;
        internal bool Active => Pending || Planning || state is FleetState.Onboard or FleetState.Executing;
        internal bool Issue => state is FleetState.Partial or FleetState.Failed or FleetState.Expired or FleetState.Blocked or FleetState.Unverified ||
            state==FleetState.Verified && ArrivalMissed;
        internal Result Copy() => (Result)MemberwiseClone();

        internal void Plan(FleetCommand.Review review)
        {
            scheduled=review.Node?.burnTime ?? 0;
            first=review.Node?.predictedPropulsiveDeltaVMetersPerSecond ?? 0;
            second=review.Second?.predictedPropulsiveDeltaVMetersPerSecond ?? 0;
        }
    }

    internal FleetOperation Copy()
    {
        var op=(FleetOperation)MemberwiseClone();
        op.results=results.Select(r=>r.Copy()).ToArray();
        return op;
    }
}

internal sealed class FleetJournal
{
    private readonly List<FleetOperation> records=new();
    private readonly Dictionary<(string,string),FleetOperation.Result> index=new();
    internal IReadOnlyList<FleetOperation> Records => records;
    internal FleetOperation.Result Find(string batch,string body) =>
        batch!=null && index.TryGetValue((batch,body),out var row) ? row : null;

    internal int Submit(SimContext ctx,FleetCommand command,IEnumerable<FleetCommand.Review> reviews,
        IReadOnlyDictionary<NBody,FleetCommand> assignments=null)
    {
        command.Batch=Guid.NewGuid().ToString("N");
        var op=new FleetOperation {
            id=command.Batch, created=command.Epoch, ground=ctx.GroundControl,
            kind=(int)command.Action, direction=(int)command.Direction, timing=(int)command.Timing,
            reference=command.Reference ? command.Reference.ScenarioId : null, degrees=command.Degrees,
            maintainSpacing=command.MaintainSpacing,
            amount=command.Amount, delay=command.Delay, lifetime=command.Lifetime, byDuration=command.ByDuration, preferEarlier=command.PreferEarlier,
            title=command.MaintainSpacing ? "Station keeping" : command.Action switch {
                FleetCommand.Kind.Burn=>command.IsTransfer ? command.Timing==FleetTiming.ReferenceAltitude ?
                    "Match altitude" : command.Timing==FleetTiming.Formation ? "Restore slots" : "Match orbit" : command.Direction.ToDisplayName()+" burn",
                FleetCommand.Kind.Engine=>"Configure propulsion",
                FleetCommand.Kind.Point=>"Point "+command.Pointing.ToDisplayName(),
                _=>"Cancel burns"
            }
        };
        var rows=new List<FleetOperation.Result>();
        var recipients = new HashSet<NBody>();
        int sent=0;
        foreach(var review in reviews)
        {
            var b=review.Body;
            if (!b || review.IsLeader || review.InSlot || !recipients.Add(b)) continue;
            var order=assignments==null ? command : assignments[b];
            order.Batch=op.id;
            var member=b.GetComponent<ConstellationMember>();
            var row=new FleetOperation.Result {
                body=b.ScenarioId, name=b.name, group=member ? member.constellationName : null,
                reference=order.MaintainSpacing ? order.Reference.ScenarioId : null,
                plane=member ? member.planeIndex : -1, slot=member ? member.slotIndex : -1
            };
            rows.Add(row);
            if (!order.Apply(ctx,review))
            {
                row.state=FleetState.Blocked;
                row.reason=review.Error ?? "The plan changed before confirmation. Review a new command.";
                row.ended=command.Epoch;
                continue;
            }
            sent++;
            row.Plan(review);
            if (!op.ground) Accept(row,command.Action,0,command.Epoch);
        }
        if (rows.Count>0)
        {
            if (op.maintainSpacing && rows.Any(r=>r.reference!=op.reference)) op.reference=null;
            op.results=rows.ToArray();
            records.Insert(0,op);
            foreach(var row in rows) index[(op.id,row.body)]=row;
            Trim();
            ctx.Scenarios?.Modified();
        }
        return sent;
    }

    private static void Accept(FleetOperation.Result row,FleetCommand.Kind action,int station,double now)
    {
        row.station=station;
        row.acknowledged=now;
        row.reason=null;
        row.state=action==FleetCommand.Kind.Burn ? FleetState.Onboard : FleetState.Applied;
        if (!row.Active) row.ended=now;
    }

    internal void Transfer(GroundUplinks.Ticket ticket,FleetState state,double now,string reason=null)
    {
        var p=ticket.Data;
        var row=Find(p.batch,p.body);
        if (row==null || !row.Pending) return;
        if (state==FleetState.Onboard)
        {
            Accept(row,ticket.Action,p.station,now);
            if (p.maintainSpacing)
            {
                row.state=FleetState.Planning;
                row.scheduled=0;
            }
            return;
        }
        row.state=state;
        row.reason=reason;
        if (p.station>0) row.station=p.station;
        if (!row.Active) row.ended=now;
    }

    internal void Start(string batch,string body)
    {
        var row=Find(batch,body);
        if (row?.state==FleetState.Onboard) row.state=FleetState.Executing;
    }

    internal void Finish(ManeuverNode node,string body,double? canceledAt=null)
    {
        var row=Find(node.batch,body);
        if (row==null || row.Pending || !row.Active) return;
        if (node.leg!=row.completed) return;
        row.actual+=node.deliveredMps;
        if (canceledAt.HasValue)
        {
            row.ended=canceledAt.Value;
            row.state=FleetState.Canceled;
            return;
        }
        double target=node.leg==0 ? row.first : row.second;
        row.completed++;
        // Verify impulse separately for each leg. Errors on two burns cannot cancel out.
        double tolerance=Math.Max(.001,Math.Min(.02,target*.01));
        row.mismatch |= node.deliveredMps<=0 || Math.Abs(node.deliveredMps-target)>tolerance;
        if (node.moreInBatch) { row.state=FleetState.Onboard; return; }
        row.ended=node.CompletionTime;
        row.state=target<=0 ? FleetState.Unverified :
            !row.mismatch ? FleetState.Verified : row.actual<=0 ? FleetState.Failed : FleetState.Partial;
        if (row.state!=FleetState.Verified) row.reason=target<=0 ? "No predicted impulse was recorded." :
            row.actual<=0 ? "The burn ended without any impulse." : "Delivered impulse differed from the plan. Check the orbit and fuel before replanning.";
    }

    internal void Lost(string body,double now)
    {
        foreach(var op in records)
        {
            var row=Find(op.id,body);
            if (row==null || !row.Active) continue;
            row.state=FleetState.Failed;
            row.reason="Spacecraft removed.";
            row.ended=now;
        }
    }

    // Keep live orders regardless of age. Bound the archive by both batch and craft count.
    private void Trim()
    {
        int batches=0,rows=0;
        for(int i=0;i<records.Count;i++)
        {
            var op=records[i];
            if (op.results.Any(r=>r.Active)) continue;
            rows+=op.results.Length;
            if (++batches<=32 && rows<=2000) continue;
            foreach(var row in op.results) index.Remove((op.id,row.body));
            records.RemoveAt(i--);
        }
    }

    internal FleetOperation[] Capture()
    {
        Trim();
        return records.Select(op=>op.Copy()).ToArray();
    }

    // A two-burn transfer can be restored before departure or during the coast.
    // The remaining legs must be consecutive and start at the next unflown leg.
    private bool ValidOnboard(string body, ScenarioPlan.Command[] nodes)
    {
        for (int i = 0; i < nodes.Length; i++)
        {
            var node = nodes[i];
            if (node.batch == null) continue;
            if (node.leg is < 0 or > 1) return false;
            var row = Find(node.batch, body);
            if (row != null && (row.state is not (FleetState.Onboard or FleetState.Executing) ||
                node.leg != row.completed)) return false;
            // There are at most four commands per spacecraft.
            for (int j = 0; j < i; j++)
                if (nodes[j].batch == node.batch) return false;
            if (!node.moreInBatch) continue;
            if (node.leg != 0 || i + 1 == nodes.Length) return false;
            var arrival = nodes[++i];
            if (arrival.batch != node.batch || arrival.leg != 1 || arrival.moreInBatch) return false;
        }
        return true;
    }

    // Validation can drop invalid packets or schedules independently of history.
    // Never recreate flight orders from a history row or leave that row waiting forever.
    internal static void Reconcile(ScenarioData data,List<string> issues)
    {
        var comm=data.communications;
        if (comm == null) return;
        var journal=new FleetJournal();
        journal.Restore(comm.operations);
        if (journal.Records.Count != (comm.operations?.Length ?? 0)) issues.Add("Invalid or excess fleet history skipped.");
        var onboard=new HashSet<(string,string,int)>();
        foreach(var craft in data.satellites)
        {
            bool tracked = data.plan?.body == craft.id;
            var nodes = tracked ? data.plan.burns : craft.orders;
            if (nodes==null) continue;
            if (!journal.ValidOnboard(craft.id, nodes))
            {
                // Later burns depend on the earlier trajectory. Keep other spacecraft intact.
                if (tracked) data.plan = null;
                else craft.orders = null;
                issues.Add($"Conflicting fleet orders on {craft.name}. Schedule skipped.");
                continue;
            }
            foreach(var n in nodes) if (n.batch!=null) onboard.Add((n.batch,craft.id,n.leg));
        }
        // Packet IDs identify transmissions. A fleet approval authorizes only one delivery
        // per spacecraft, even if the file contains another copy with a different packet ID.
        var packets=new Dictionary<(string,string),ScenarioData.Upload>();
        if (comm.outbox != null)
        {
            var perBody = new Dictionary<string,int>();
            comm.outbox = comm.outbox.Where(p =>
            {
                if (p.batch != null && (journal.Find(p.batch, p.body) is { Pending: false } ||
                    onboard.Contains((p.batch, p.body, 0)) || onboard.Contains((p.batch, p.body, 1)) ||
                    packets.ContainsKey((p.batch, p.body))))
                {
                    issues.Add("Duplicate or already processed fleet upload skipped.");
                    return false;
                }
                // Rejected copies must not occupy a slot ahead of a genuine order.
                perBody.TryGetValue(p.body, out int count);
                if (count >= GroundUplinks.MaxPending)
                {
                    issues.Add("Excess uplink skipped.");
                    return false;
                }
                perBody[p.body] = count + 1;
                if (p.batch != null) packets.Add((p.batch, p.body), p);
                return true;
            }).ToArray();
        }
        var objectives=new HashSet<string>();
        if (comm.maintenance!=null)
        {
            var ids=data.satellites.Select(b=>b.id).ToHashSet();
            comm.maintenance=comm.maintenance.Where(m=>
            {
                if (m!=null && m.body!=null && m.reference!=null && m.body!=m.reference &&
                    m.attempts>=0 && m.attempts<OnboardMaintenance.MaxAttempts &&
                    m.nextAttempt>=0 && double.IsFinite(m.nextAttempt) && m.fuelLimit>=0 &&
                    double.IsFinite(m.fuelLimit) && m.delay>=0 && m.delay<=172800 &&
                    ids.Contains(m.body) && ids.Contains(m.reference) &&
                    (m.estimate==null || m.estimate.Length==2 &&
                     new ScenarioPlan {body=m.body,burns=m.estimate}.Valid(ids,0)) &&
                    journal.Find(m.batch,m.body) is {Planning:true} row && row.reference==m.reference &&
                    journal.Records.Any(op=>op.id==m.batch && op.maintainSpacing) &&
                    !onboard.Any(key=>key.Item2==m.body) && objectives.Add(m.body))
                    return true;
                issues.Add("Invalid station keeping objective skipped.");
                return false;
            }).ToArray();
        }
        foreach(var op in journal.Records)
            foreach(var r in op.results)
            {
                if (!r.Active) continue;
                if (r.Planning && objectives.Contains(r.body) &&
                    comm.maintenance.Any(m=>m.batch==op.id && m.body==r.body)) continue;
                if (r.Pending && packets.TryGetValue((op.id,r.body),out var packet))
                {
                    if (packet.station==0 && r.state==FleetState.Uploading) r.state=FleetState.Interrupted;
                    continue;
                }
                if (!r.Pending && !r.Planning && onboard.Contains((op.id,r.body,r.completed))) continue;
                r.state=FleetState.Unverified;
                r.reason="The saved command is missing or invalid. Check the flight plan before issuing another order.";
                r.ended=data.simulationSeconds;
            }
        if (comm.operations != null) comm.operations=journal.Capture();
    }

    internal void Restore(FleetOperation[] saved)
    {
        records.Clear();
        index.Clear();
        if (saved==null) return;
        var ids=new HashSet<string>();
        foreach(var source in saved)
        {
            if (source==null || !Guid.TryParseExact(source.id,"N",out _) || !ids.Add(source.id) ||
                !ScenarioData.TextOK(source.title,128) || source.kind is <0 or >(int)FleetCommand.Kind.Cancel ||
                source.maintainSpacing && (source.timing!=(int)FleetTiming.Formation || source.kind!=(int)FleetCommand.Kind.Burn) ||
                !Enum.IsDefined(typeof(FleetTiming),source.timing) || !Enum.IsDefined(typeof(BurnType),source.direction) ||
                source.results==null || source.results.Length is 0 or >SimulationLimits.MaxSatellites ||
                !double.IsFinite(source.created+source.amount+source.delay+source.degrees+source.lifetime) ||
                source.results.Any(r=>r==null || !ScenarioData.TextOK(r.body,100) || !ScenarioData.TextOK(r.name,128) ||
                    r.reason?.Length>512 || r.group?.Length>100 || r.reference?.Length>100 || r.actual<0 || r.first<0 || r.second<0 ||
                    !Enum.IsDefined(typeof(FleetState),r.state) || r.completed is <0 or >2 ||
                    !double.IsFinite(r.actual+r.first+r.second+r.ended+r.scheduled+r.acknowledged)) ||
                source.results.Select(r=>r.body).Distinct().Count()!=source.results.Length) continue;
            var op=source.Copy();
            foreach(var row in op.results)
            {
                if (op.maintainSpacing && row.arrivalRecorded && row.completed==2 &&
                    row.arrivalMeters>=0 && row.arrivalMps>=0 && double.IsFinite(row.arrivalMeters+row.arrivalMps)) continue;
                row.arrivalRecorded=false;
                row.arrivalMeters=row.arrivalMps=0;
            }
            records.Add(op);
            foreach(var row in op.results) index[(op.id,row.body)]=row;
        }
        Trim();
    }
}
