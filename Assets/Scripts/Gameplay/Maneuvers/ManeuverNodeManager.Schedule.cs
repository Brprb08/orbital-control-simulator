// The selected schedule has visuals. The spacecraft keeps executing when selection changes.
public partial class ManeuverNodeManager
{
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
        b.Onboard.Schedule(node);
        if (visible) ShowRestoredNode(node,true);
        else if (trajectoryRenderer && trajectoryRenderer.trackedBody==b) AttachSchedule(b);
        b.Onboard.Log($"Queued {(node.usesVectorDirection ? "Vector" : node.burnType.ToDisplayName())} at T+{node.burnTime:F1}s for {node.duration:F3}s");
        RefreshSetupNodeButtonState();
    }

    internal void CancelFor(NBody b)
    {
        if (planBody==b || draftNode?.targetBody==b || RendezvousUses(b)) ClearNode();
        else
        {
            // An asynchronous first-node snapshot can still be in flight before a draft exists.
            if (trajectoryRenderer && trajectoryRenderer.trackedBody == b) nodeSnapshotGeneration++;
            b.Onboard.CancelAll();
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
