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

        // Failed after acceptance or partial execution is not a missed upload.
        internal bool MissedUpload => (state is FleetState.Expired or FleetState.Failed) &&
            actual == 0 && completed == 0 && acknowledged == 0;
        internal bool ArrivalMissed => arrivalRecorded && !FormationTransfer.WithinSlot(arrivalMeters,arrivalMps);
        internal bool Successful => state==FleetState.Applied || state==FleetState.Verified && !ArrivalMissed;

        internal double Expected => first+second;
        internal bool Pending => state is FleetState.Waiting or FleetState.Uploading or FleetState.Interrupted;
        internal bool Planning => state is FleetState.Planning or FleetState.Deferred;
        internal bool Active => Pending || Planning || state is FleetState.Onboard or FleetState.Executing;
        internal bool Issue => state is FleetState.Partial or FleetState.Failed or FleetState.Expired or FleetState.Blocked or FleetState.Unverified ||
            state==FleetState.Verified && ArrivalMissed;
        internal Result Copy() => (Result)MemberwiseClone();

        internal void Accept(FleetCommand.Kind action, int site, double now)
        {
            station = site;
            acknowledged = now;
            reason = null;
            state = action == FleetCommand.Kind.Burn ? FleetState.Onboard : FleetState.Applied;
            if (!Active) ended = now;
        }

        internal void Plan(FleetCommand.Review review)
        {
            scheduled=review.Node?.burnTime ?? 0;
            first=review.Node?.predictedPropulsiveDeltaVMetersPerSecond ?? 0;
            second=review.Second?.predictedPropulsiveDeltaVMetersPerSecond ?? 0;
        }
    }

    internal static FleetOperation Create(FleetCommand command, bool ground)
    {
        return new FleetOperation {
            id=command.Batch, created=command.Epoch, ground=ground,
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

    internal string LastBatch { get; private set; }
    internal int BatchSize { get; private set; }
    internal int Delivered { get; private set; }
    internal int Completed { get; private set; }

    // Legacy saves can carry the progress counters even after a record was trimmed.
    internal void RestoreProgress(string id, int count, int delivered, int completed)
    {
        LastBatch = id;
        BatchSize = Guid.TryParseExact(id, "N", out _) ? Math.Clamp(count, 0, SimulationLimits.MaxSatellites) : 0;
        Delivered = Math.Clamp(delivered, 0, BatchSize);
        Completed = Math.Clamp(completed, 0, Delivered);
    }

    internal void Record(FleetOperation op, int sent)
    {
        records.Insert(0, op);
        foreach (var row in op.results) index[(op.id, row.body)] = row;
        if (op.ground && op.kind == (int)FleetCommand.Kind.Burn && sent > 0)
        {
            LastBatch = op.id;
            BatchSize = sent;
            Delivered = Completed = 0;
        }
        Trim();
    }

    internal void Transfer(UplinkPacket p, FleetState state, double now, string reason = null)
    {
        var row = Find(p.batch, p.body);
        if (row is { Pending: false }) return;
        if (state == FleetState.Onboard && p.batch != null && p.batch == LastBatch && Delivered < BatchSize)
            Delivered++;
        if (row == null) return;
        if (state==FleetState.Onboard)
        {
            row.Accept((FleetCommand.Kind)p.kind, p.station, now);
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

    internal void Complete(string batch)
    {
        if (batch != null && batch == LastBatch && Completed < Delivered) Completed++;
    }

    internal void Finish(ManeuverNode node, string body, double? canceledAt = null)
    {
        var row = Find(node.batch, body);
        if (row != null && (row.Pending || !row.Active || node.leg != row.completed)) return;
        if (!canceledAt.HasValue && !node.moreInBatch) Complete(node.batch);
        if (row == null) return;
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

    internal void Restore(FleetOperation[] saved)
    {
        records.Clear();
        index.Clear();
        if (saved==null) return;
        var ids=new HashSet<string>();
        foreach(var source in saved)
        {
            if (source==null || !Guid.TryParseExact(source.id,"N",out _) || !ids.Add(source.id) ||
                !SimulationLimits.ValidText(source.title,128) || source.kind is <0 or >(int)FleetCommand.Kind.Cancel ||
                source.maintainSpacing && (source.timing!=(int)FleetTiming.Formation || source.kind!=(int)FleetCommand.Kind.Burn) ||
                !Enum.IsDefined(typeof(FleetTiming),source.timing) || !Enum.IsDefined(typeof(BurnType),source.direction) ||
                source.results==null || source.results.Length is 0 or >SimulationLimits.MaxSatellites ||
                !double.IsFinite(source.created+source.amount+source.delay+source.degrees+source.lifetime) ||
                source.results.Any(r=>r==null || !SimulationLimits.ValidText(r.body,100) || !SimulationLimits.ValidText(r.name,128) ||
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
