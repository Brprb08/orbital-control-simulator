using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Every committed command stays with its spacecraft, including while it is selected.
// Drafts and UI resources belong to the editor and are never executed by the solver.
public partial class NBody
{
    internal readonly Queue<ManeuverNode> Onboard = new();
    internal event Action<ManeuverNode> CommandCompleted;
    internal readonly Queue<string> CommandHistory = new();
    internal Vector3 CommandVelocity = Vector3.right, CommandNormal = Vector3.up;
    internal ManeuverNode NextCommand => Onboard.Count == 0 ? null : Onboard.Peek();

    internal void ScheduleCommand(ManeuverNode node)
    {
        if (node.targetBody != this || !node.isFinalized)
            throw new InvalidOperationException("A flight plan requires a finalized command for this spacecraft.");
        // Drag samples can contain thousands of points. A committed burn uses its
        // absolute time and pinned position, so the editor can release the samples.
        node.trajectorySnapshot=null;
        Onboard.Enqueue(node);
        if (Onboard.Count == 1) _bodyService?.FlightPlanChanged();
    }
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
    private bool deliveredThisIgnition;
    internal event Action<bool, double, Unity.Mathematics.double3, Unity.Mathematics.double3> ImpulseDelivered;

    internal void RecordImpulse(double metersPerSecond, Unity.Mathematics.double3 startPosition,
        Unity.Mathematics.double3 startVelocity)
    {
        LastImpulseTime = Time.unscaledTime;
        ImpulseDelivered?.Invoke(!deliveredThisIgnition, metersPerSecond, startPosition, startVelocity);
        deliveredThisIgnition = true;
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
        _bodyService?.FlightPlanChanged();
        StopThrust();
        LogCommand("Schedule canceled");
    }

    internal void CancelFollowingCommands()
    {
        if (Onboard.Count <= 1) return;
        var first=Onboard.Dequeue();
        while (Onboard.Count>0) CancelBatch(Onboard.Dequeue());
        Onboard.Enqueue(first);
    }

    internal void CompleteCommand(ManeuverNode node)
    {
        if (node==null || node!=NextCommand) return;
        Onboard.Dequeue();
        _bodyService?.FlightPlanChanged();
        StopThrust();
        node.RecordCompletion();
        CommandCompleted?.Invoke(node);
    }

    internal ScenarioPlan.Command[] CaptureOnboard() => Onboard.Count==0 ? null :
        Onboard.Select(ScenarioPlan.Command.FromOnboard).ToArray();

    internal void LoadOnboard(ScenarioData.Craft data)
    {
        if (data.history!=null)
            foreach (string item in data.history) CommandHistory.Enqueue(item);
        if (data.orders!=null)
            foreach (var c in data.orders) ScheduleCommand(ScenarioPlan.ManualNode(this,c));
    }
}

public partial class ManeuverNodeManager
{
    internal ManeuverNode NextFor(NBody body) => body.NextCommand;
    internal int CountFor(NBody body) => body.Onboard.Count;
    internal IEnumerable<ManeuverNode> OrdersFor(NBody body) => body.Onboard;

    internal void AppendFleetNode(ManeuverNode node)
    {
        var b=node.targetBody;
        bool visible=planBody==b;
        if (visible && b.NextCommand!=null && !node.hasPredictionSeed)
        {
            // Fixed-time packets carry the command but no predicted state.
            var previous=LastManualNode();
            if (!previous.hasPredictedPostBurnState) previewController?.RequestReadoutRefresh(previous,true);
            SeedAfter(node,previous);
        }
        b.ScheduleCommand(node);
        if (visible) ShowRestoredNode(node,true);
        else if (trajectoryRenderer && trajectoryRenderer.trackedBody==b) AttachSchedule(b);
        b.LogCommand($"Queued {(node.usesVectorDirection ? "Vector" : node.burnType.ToDisplayName())} at T+{node.burnTime:F1}s for {node.duration:F3}s");
        RefreshSetupNodeButtonState();
    }

    internal void CancelFor(NBody b)
    {
        if (planBody==b || draftNode?.targetBody==b || RendezvousUses(b)) ClearNode();
        else
        {
            // An asynchronous first-node snapshot can still be in flight before a draft exists.
            if (trajectoryRenderer && trajectoryRenderer.trackedBody == b) nodeSnapshotGeneration++;
            b.ClearOnboard();
        }
    }

    // Tracking only changes presentation. Completion belongs to the physics clock.
    internal void AttachSchedule(NBody b)
    {
        if (!b || HasNode || HasRendezvousPlan || b.Onboard.Count==0) return;
        SetPlanBody(b);
        ManeuverNode previous=null;
        int remaining=b.Onboard.Count;
        foreach (var n in b.Onboard)
        {
            if (previous==null) n.hasPredictionSeed=false;
            else SeedAfter(n,previous);
            ShowRestoredNode(n,--remaining==0);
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
        node.predictionSeedForward=previous.predictedPostBurnForward;
    }

    private void ShowRestoredNode(ManeuverNode n,bool last)
    {
        visualController?.SetupNodeVisuals(n,false,this);
        if (last) previewController?.RestoreScheduledPreview(n);
        else previewController?.RequestReadoutRefresh(n,true);
    }
}
