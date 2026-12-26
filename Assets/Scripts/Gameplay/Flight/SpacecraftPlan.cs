using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// The foreground maneuver editor owns its visible nodes. All other queues travel with the
// spacecraft. A transfer between owners never changes absolute burn times or consumes fuel.
public partial class NBody
{
    internal readonly Queue<ManeuverNode> Onboard = new();
    internal readonly Queue<string> CommandHistory = new();
    internal Vector3 CommandVelocity = Vector3.right, CommandNormal = Vector3.up;
    internal ManeuverNode NextCommand => Onboard.Count == 0 ? null : Onboard.Peek();
    // Only actual impulse from the solver triggers feedback, including burns shorter than a frame.
    internal float LastImpulseTime { get; private set; } = float.NegativeInfinity;

    internal bool RecentImpulse => Time.unscaledTime-LastImpulseTime<.45f;
    internal void CompleteBatch(ManeuverNode node)
    {
        _ctx?.Uplinks.Journal.Finish(node,ScenarioId);
        if (!node.moreInBatch) _ctx?.Uplinks.Complete(node.batch);
    }

    internal void CancelBatch(ManeuverNode node)
    {
        if (node.batch!=null) _ctx?.Uplinks.Journal.Finish(node,ScenarioId,_ctx.BodyRuntimeCoordinator.SimulationTimeSeconds);
    }
    internal void RecordImpulse()
    {
        LastImpulseTime=Time.unscaledTime;

    }
    internal void LogCommand(string message,double? epoch=null)
    {
        while (CommandHistory.Count >= 32) CommandHistory.Dequeue();
        CommandHistory.Enqueue($"T+{epoch ?? _ctx?.BodyRuntimeCoordinator?.SimulationTimeSeconds ?? 0:F1}s   {message}");
        _ctx?.Scenarios?.Modified();
    }

    internal void ClearOnboard()
    {
        if (Onboard.Count==0) return;
        foreach(var n in Onboard) CancelBatch(n);
        Onboard.Clear();
        isThrusting=false;
        if (TryGetComponent<AttitudeController>(out var attitude)) attitude.lockNormalParity=false;
        LogCommand("Schedule canceled");
    }

    internal void FinishDueCommands(double time)
    {
        while (Onboard.Count>0 && time>=ManeuverBurnMath.GetBurnEndTime(Onboard.Peek()))
        {
            var node=Onboard.Dequeue();
            isThrusting=false;
            if (TryGetComponent<AttitudeController>(out var attitude)) attitude.lockNormalParity=false;
            node.RecordCompletion();
            _ctx?.TrajectoryRenderer?.NotifyNodeFinished(this);
        }
    }

    internal ScenarioPlan.Command[] CaptureOnboard() => Onboard.Count==0 ? null :
        Onboard.Select(n=>new ScenarioPlan.Command {
            start=n.burnTime, duration=n.duration, type=(int)n.burnType, batch=n.batch,
            vector=n.usesVectorDirection ? ScenarioSnapshot.Vec(n.vectorDirectionWorld) : null,
            leg=n.leg, moreInBatch=n.moreInBatch, deliveredMps=n.deliveredMps,
            deltaVMps=n.predictedPropulsiveDeltaVMetersPerSecond, marker=ScenarioSnapshot.Vec(n.pinnedWorldPosition)
        }).ToArray();

    internal void LoadOnboard(ScenarioData.Craft data)
    {
        if (data.history!=null)
            foreach (string item in data.history) CommandHistory.Enqueue(item);
        if (data.orders!=null)
            foreach (var c in data.orders) Onboard.Enqueue(ScenarioPlan.ManualNode(this,c));
    }
}

public partial class ManeuverNodeManager
{
    internal ManeuverNode NextFor(NBody body) =>
        CurrentNode?.isFinalized==true && CurrentNode.targetBody==body ? CurrentNode : body.NextCommand;

    internal int CountFor(NBody body) => CurrentNode?.targetBody==body ?
        (HasRendezvousPlan ? RendezvousBurnsRemaining : ScheduledManualCount) : body.Onboard.Count;

    internal IEnumerable<ManeuverNode> OrdersFor(NBody body)
    {
        if (CurrentNode?.isFinalized==true && CurrentNode.targetBody==body)
        {
            yield return CurrentNode;
            foreach (var n in HasRendezvousPlan ? rendezvousQueue : manualQueue) yield return n;
        }
        foreach (var n in body.Onboard) yield return n;
    }

    internal bool CanAppend(NBody b) => b && !b.isThrusting && !b.MissionEngineLocked &&
        !(HasRendezvousPlan && (b==rendezvousBody || b==rendezvousTarget)) &&
        !(EditingNode?.targetBody==b && !EditingNode.isFinalized) && CountFor(b)<MaxManualNodes;

    internal void AppendFleetNode(ManeuverNode node)
    {
        var b=node.targetBody;
        if (CurrentNode?.targetBody==b)
        {
            manualQueue.Enqueue(node);
            ShowRestoredNode(node,true);
        }
        else
        {
            b.Onboard.Enqueue(node);
            if (trajectoryRenderer && trajectoryRenderer.trackedBody==b) AttachSchedule(b);
        }
        b.LogCommand($"Queued {(node.usesVectorDirection ? "Vector" : node.burnType.ToDisplayName())} at T+{node.burnTime:F1}s for {node.duration:F3}s");
        RefreshSetupNodeButtonState();
    }

    internal void CancelFor(NBody b)
    {
        if (CurrentNode?.targetBody==b) ClearNode();
        else b.ClearOnboard();
    }

    private void ParkSchedule()
    {
        if (HasRendezvousPlan || CurrentNode?.isFinalized!=true || !CurrentNode.targetBody) return;
        var b=CurrentNode.targetBody;
        if (context?.IsMission==true || bodyRuntimeCoordinator?.IsPendingRemoval(b)==true) return;
        b.Onboard.Enqueue(CurrentNode);
        foreach (var n in manualQueue) b.Onboard.Enqueue(n);
        transferring=true;
        try { ClearNode(); }
        finally { transferring=false; }
    }

    private bool transferring;
    private void AttachSchedule(NBody b)
    {
        if (!b || HasNode || HasRendezvousPlan || b.Onboard.Count==0) return;
        b.FinishDueCommands(bodyRuntimeCoordinator.SimulationTimeSeconds);
        ManeuverNode previous=null;
        while (b.Onboard.Count>0)
        {
            var n=b.Onboard.Dequeue();
            if (previous==null) CurrentNode=n;
            else
            {
                SeedAfter(n,previous);
                manualQueue.Enqueue(n);
            }
            ShowRestoredNode(n,b.Onboard.Count==0);
            previous=n;
        }
        uiController?.SetEditingEnabled(false);
        RefreshSetupNodeButtonState();
        uiRoot?.RefreshFlightUi();
    }

    internal static void SeedAfter(ManeuverNode node,ManeuverNode previous)
    {
        node.hasPredictionSeed=previous.hasPredictedPostBurnState;
        node.predictionSeedTime=previous.predictedBurnEndTime;
        node.predictionSeedPosition=previous.predictedPostBurnPosition;
        node.predictionSeedVelocity=previous.predictedPostBurnVelocity;
        node.predictionSeedMassKg=previous.predictedPostBurnMassKg;
        node.predictionSeedFuelKg=previous.predictedPostBurnFuelKg;
    }

    private void ShowRestoredNode(ManeuverNode n,bool last)
    {
        visualController?.SetupNodeVisuals(n,false,this);
        if (last) previewController?.RestoreScheduledPreview(n);
        else previewController?.RequestReadoutRefresh(n,true);
    }
}
