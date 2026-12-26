using System;
using System.Collections.Generic;
using Unity.Mathematics;

// Read flight state without changing the journal's historical impulse verification.
internal sealed class TransferProgress
{
    private readonly Dictionary<string,NBody> bodies=new();
    internal int Uploads, Departures, Transferring, InPosition, Attention;
    internal double Remaining;
    internal string FirstIssue;
    internal int Total => Uploads+Departures+Transferring+InPosition+Attention;
    internal bool Finished => Uploads+Departures+Transferring==0;

    internal static bool MeasureSlot(SimContext ctx,NBody leader,NBody body,out double meters,out double speed)
    {
        meters=speed=double.NaN;
        if (!ctx.BodyService.CentralBody || !FormationTransfer.Shared(ctx,leader,body,out var layout)) return false;
        double now=ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        var target=new FormationTransfer(leader,body,ctx.BodyService.CentralBody,now,layout.Definition);
        if (!target.Target(now,out var p,out var v)) return false;
        meters=math.distance(body.state.position,p)*SimulationUnits.MetersPerUnit;
        speed=math.distance(body.state.velocity,v)*SimulationUnits.MetersPerUnit;
        return double.IsFinite(meters) && double.IsFinite(speed);
    }

    internal void Update(SimContext ctx,FleetOperation op)
    {
        Uploads=Departures=Transferring=InPosition=Attention=0;
        Remaining=0;
        FirstIssue=null;
        bodies.Clear();
        foreach(var body in ctx.BodyService.Bodies)
            if (body && body.isActiveAndEnabled && !string.IsNullOrEmpty(body.ScenarioId))
                bodies[body.ScenarioId]=body;
        bodies.TryGetValue(op.reference ?? "",out var leader);
        double now=ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        foreach(var row in op.results)
        {
            bodies.TryGetValue(row.body,out var body);
            if (row.Pending) { Uploads++; Remaining=double.NaN; }
            else if (row.Active)
            {
                if (row.completed>0 || row.state==FleetState.Executing) Transferring++;
                else Departures++;
                // A craft can have other batches scheduled after this one.
                double end=0;
                if (body)
                    foreach(var node in ctx.ManeuverNodeManager.OrdersFor(body))
                        if (node.batch==op.id) end=Math.Max(end,ManeuverBurnMath.GetBurnEndTime(node));
                Remaining=end>now ? Math.Max(Remaining,end-now) : double.NaN;
            }
            else if (row.state==FleetState.Verified &&
                MeasureSlot(ctx,leader,body,out double meters,out double speed) &&
                FormationTransfer.WithinSlot(meters,speed)) InPosition++;
            else
            {
                FirstIssue??=row.body;
                Attention++;
            }
        }
    }
}
