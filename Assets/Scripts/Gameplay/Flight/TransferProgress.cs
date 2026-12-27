using System;
using System.Collections.Generic;
using Unity.Mathematics;

// Read flight state without changing the journal's historical impulse verification.
internal sealed class TransferProgress
{
    private readonly Dictionary<string,NBody> bodies=new();
    internal int Uploads, Departures, Planning, Transferring, InPosition, Attention;
    internal double Remaining;
    internal string FirstIssue;
    internal int Total => Uploads+Departures+Transferring+InPosition+Attention;
    internal bool Finished => Uploads+Departures+Transferring==0;

    internal static bool MeasureSlot(SimContext ctx,NBody leader,NBody body,out double meters,out double speed,
        bool maintainSpacing=false)
    {
        meters=speed=double.NaN;
        if (!ctx.BodyService.CentralBody || !FormationTransfer.Shared(ctx,leader,body,out var layout)) return false;
        double now=ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        var target=new FormationTransfer(leader,body,ctx.BodyService.CentralBody,now,layout.Definition,maintainSpacing);
        return Measure(target,leader.state.position,leader.state.velocity,body.state.position,body.state.velocity,
            out meters,out speed);
    }

    private static bool Measure(FormationTransfer target,double3 referencePosition,double3 referenceVelocity,
        double3 position,double3 velocity,out double meters,out double speed)
    {
        meters=speed=double.NaN;
        if (!target.TargetFrom(referencePosition,referenceVelocity,out var p,out var v)) return false;
        meters=math.distance(position,p)*SimulationUnits.MetersPerUnit;
        speed=math.distance(velocity,v)*SimulationUnits.MetersPerUnit;
        return double.IsFinite(meters) && double.IsFinite(speed);
    }

    // Capture once, using only the two states at this integration boundary.
    // Never reconstruct a missing measurement from today's orbit.
    internal static bool RecordArrival(SimContext ctx,ManeuverNode node,double time,int index,
        IReadOnlyList<NBody> bodies,double3[] positions,double3[] velocities)
    {
        if (index<0 || node?.leg!=1 || node.batch==null || node.moreInBatch ||
            Math.Abs(time-ManeuverBurnMath.GetBurnEndTime(node))>1e-5) return false;
        var body=bodies[index];
        var row=ctx.Uplinks.Journal.Find(node.batch,body.ScenarioId);
        if (string.IsNullOrEmpty(row?.reference) || row.arrivalRecorded || !row.Active || row.completed!=1) return false;
        for (int i=0;i<bodies.Count;i++)
        {
            var leader=bodies[i];
            if (!leader || leader.ScenarioId!=row.reference) continue;
            if (!FormationTransfer.Shared(ctx,leader,body,out var group) ||
                ctx.BodyRuntimeCoordinator.IsPendingRemoval(leader) || ctx.BodyRuntimeCoordinator.IsImpactHeld(leader))
                return false;
            var target=new FormationTransfer(leader,body,ctx.BodyService.CentralBody,time,group.Definition,true);
            if (!Measure(target,positions[i],velocities[i],positions[index],velocities[index],out var meters,out var speed))
                return false;
            row.arrivalMeters=meters;
            row.arrivalMps=speed;
            row.arrivalRecorded=true;
            return true;
        }
        return false;
    }

    internal void Update(SimContext ctx,FleetOperation op)
    {
        Uploads=Departures=Planning=Transferring=InPosition=Attention=0;
        Remaining=0;
        FirstIssue=null;
        bodies.Clear();
        foreach(var body in ctx.BodyService.Bodies)
            if (body && body.isActiveAndEnabled && !string.IsNullOrEmpty(body.ScenarioId))
                bodies[body.ScenarioId]=body;
        double now=ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        foreach(var row in op.results)
        {
            bodies.TryGetValue(row.reference ?? op.reference ?? "",out var leader);
            bodies.TryGetValue(row.body,out var body);
            if (row.Pending) { Uploads++; Remaining=double.NaN; }
            else if (row.Active)
            {
                if (row.Planning) Planning++;
                if (row.completed>0 || row.state==FleetState.Executing) Transferring++;
                else Departures++;
                // A craft can have other batches scheduled after this one.
                double end=0;
                if (body)
                    foreach(var node in ctx.ManeuverNodeManager.OrdersFor(body))
                        if (node.batch==op.id) end=Math.Max(end,ManeuverBurnMath.GetBurnEndTime(node));
                Remaining=end>now ? Math.Max(Remaining,end-now) : double.NaN;
            }
            // Maintenance reports the completed correction. Its strict arrival
            // tolerance is not a requirement to stay there for the next orbit.
            else if (op.maintainSpacing ? row.Successful :
                row.state==FleetState.Verified && MeasureSlot(ctx,leader,body,out double meters,out double speed) &&
                FormationTransfer.WithinSlot(meters,speed)) InPosition++;
            else
            {
                FirstIssue??=row.body;
                Attention++;
            }
        }
    }
}
