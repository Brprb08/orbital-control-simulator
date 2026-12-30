using UnityEngine;
using System.Collections.Generic;

public partial class ManeuverNodeManager
{
    // Only the open draft follows a selected apsis. The onboard queue stores
    // the resulting ignition time and never retimes an accepted command.
    private (FleetTiming apsis, double time)? draftCenter;

    public void OnAddManeuverNode()
    {
        if (HasRendezvousPlan || context?.IsMissionReview == true)
            return;
        if (ManualNodeCount >= MaxManualNodes)
        {
            uiController?.ShowManualNodeLimitFeedback(MaxManualNodes);
            return;
        }
        bool addingToSequence = CurrentNode != null && CurrentNode.isFinalized;
        if (draftNode != null) RemoveDraftNode();
        else if (HasNode && !addingToSequence)
            ClearNode();

        if (TrackedBurnInProgress)
        {
            uiController?.ShowBurnInProgressFeedback();
            return;
        }

        if (timeController != null)
        {
            timeController.SetTimeScale(1f);
        }

        var body = trajectoryRenderer != null ? trajectoryRenderer.trackedBody : null;
        if (body == null)
        {
            uiController?.ShowNoTrackedBodyFeedback();
            return;
        }

        ManeuverNode precedingNode = null;
        if (addingToSequence)
        {
            precedingNode = LastManualNode();
            previewController?.RequestReadoutRefresh(precedingNode, immediate: true);
            if (!precedingNode.hasPredictedPostBurnState)
            {
                uiController?.ShowNodeSnapshotUnavailableFeedback();
                return;
            }
        }

        var central = bodyService?.CentralBody;
        var startPosition = precedingNode?.predictedPostBurnPosition ?? body.state.position;
        var startVelocity = precedingNode?.predictedPostBurnVelocity ?? body.state.velocity;
        bool analytic = precedingNode == null ? trajectoryRenderer.ShowingKeplerOrbit
            : !RequiresNumericalCoast(body);
        int requestGeneration = ++nodeSnapshotGeneration;
        System.Action<List<Vector3>, double, float> onSnapshot = (traj, startTime, usedDt) =>
        {
            if (!this || requestGeneration != nodeSnapshotGeneration ||
                trajectoryRenderer == null || trajectoryRenderer.trackedBody != body ||
                HasRendezvousPlan || LastManualNode() != precedingNode)
                return;
            if (traj == null || traj.Count < 2)
            {
                uiController?.ShowNodeSnapshotUnavailableFeedback();
                return;
            }

            double simTime = bodyRuntimeCoordinator != null ? bodyRuntimeCoordinator.SimulationTimeSeconds : 0f;
            float initialOffsetTime = 20f;
            double desiredBurnTime = addingToSequence
                ? System.Math.Max(simTime + initialOffsetTime, GetLastManualBurnEnd() + initialOffsetTime)
                : simTime + initialOffsetTime;
            if (desiredBurnTime > startTime + (traj.Count - 1) * usedDt)
            {
                uiController?.ShowNodeSnapshotUnavailableFeedback();
                return;
            }

            desiredBurnTime = System.Math.Max(startTime, desiredBurnTime);
            var node = new ManeuverNode
            {
                snapshotPosition = startPosition,
                snapshotVelocity = startVelocity,
                snapshotMu = analytic && central != null ? PhysicsConstants.GDouble * central.TotalMassKilograms : 0,
                burnTime = desiredBurnTime,
                deltaV = Vector3.zero,
                targetBody = body,
                duration = uiController ? uiController.BurnDuration : burnDuration,
                isFinalized = false,
                burnType = GetBurnChoice(),
                trajectorySnapshot = traj,
                snapshotStartTime = startTime,
                snapshotDeltaTime = usedDt
            };

            if (precedingNode != null) SeedAfter(node, precedingNode);

            node.position = TrajectorySampler.PositionAt(node, desiredBurnTime - startTime);
            ActivatePreviewNode(node);

            if (tutorialController != null && tutorialController.inTutorialMode)
                tutorialController.hasSetupNode = true;
        };
        if (precedingNode != null)
            RequestPostBurnNodeSnapshot(precedingNode, onSnapshot);
        else
            RequestSingleOrbitNodeSnapshot(body, onSnapshot);
    }

    public void FinalizeManeuver()
    {
        if (HasRendezvousPlan || context?.IsMissionReview == true)
            return;
        if (draftNode == null)
            return;

        var node = draftNode;
        if (node.marker == null)
            return;

        if (bodyRuntimeCoordinator)
            node.burnTime = ManeuverNodeTiming.IgnitionTime(node, bodyService, bodyRuntimeCoordinator.SimulationTimeSeconds);
        if (AddingDraft && node.burnTime < GetLastManualBurnEnd() + 1f)
            node.burnTime = GetLastManualBurnEnd() + 1f;
        BuildNodeFixedStepSchedule(node);
        if (context?.GroundControl==true)
        {
            node.pinnedWorldPosition=node.marker.transform.position;
            var review=new FleetCommand.Review {Body=node.targetBody,Node=node};
            if (!context.Uplinks.Queue(new FleetCommand(),review))
            {
                context.Notify("Cannot queue burn. Check pending uplinks and allow more than 6 seconds before ignition.");
                return;
            }
            if (AddingDraft) RemoveDraftNode();
            else ClearNode();
            uiController?.SetEditingEnabled(false);
            context.Notify(context.CanCommandFleet ? "Burn queued for upload. Check Fleet Operations > Ground log."
                : "Burn queued for upload at the next ground contact.");
            return;
        }

        node.isFinalized = true;
        node.targetBody.LogCommand($"Queued {node.burnType.ToDisplayName()} at T+{node.burnTime:F1}s");
        context.Scenarios?.Modified();
        node.marker.transform.SetParent(null, true);
        node.pinnedWorldPosition = node.marker.transform.position;
        node.isPinned = true;

        SetPlanBody(node.targetBody);
        planBody.ScheduleCommand(node);
        draftNode = null;
        draftCenter = null;

        thrustController?.StopForwardThrust();
        visualController?.SetupNodeVisuals(node, isPreview: false, manager: this);
        uiController?.SetEditingEnabled(false);

        if (tutorialController != null && tutorialController.inTutorialMode)
            tutorialController.hasPlacedNode = true;

        // The last edit may still be waiting for a full preview. Draw the quantized command.
        previewController?.RestoreScheduledPreview(node);

        RefreshSetupNodeButtonState();
        uiController?.ClearManeuverFeedback();
        uiRoot?.RefreshFlightUi();
    }

    private void BuildNodeFixedStepSchedule(ManeuverNode node)
    {
        if (node == null || bodyRuntimeCoordinator == null)
            return;

        float scheduleDt = BodyRuntimeCoordinator.BaseSimulationStep;
        if (scheduleDt <= 0f)
            return;

        double currentTime = bodyRuntimeCoordinator.SimulationTimeSeconds;

        double startStep = ManeuverNodeTiming.ManualStartStep(node.burnTime, currentTime);
        double burnSteps = ManeuverNodeTiming.DurationSteps(node.duration);

        // Legacy debug mirrors cannot represent long-running absolute schedules.
        node.burnStartStep = (int)System.Math.Clamp(startStep, 0, int.MaxValue);
        node.burnStepCount = (int)System.Math.Clamp(burnSteps, 1, int.MaxValue);
        node.burnTime = startStep * scheduleDt;
        node.duration = burnSteps * scheduleDt;
    }

    private void ActivatePreviewNode(ManeuverNode node)
    {
        if (node == null)
            return;

        RemoveDraftNode();
        draftNode = node;

        visualController?.SetupNodeVisuals(node, isPreview: true, manager: this);

        previewController?.RequestPreview(node, interactionActive: false);

        uiController?.SetEditingEnabled(true);
        uiController?.SetupNodeSlider(node);
        RefreshSetupNodeButtonState();
        RefreshDraftFeedback();
    }

    private double GetLastManualBurnEnd()
    {
        var last = LastManualNode();
        return last == null ? 0 : ManeuverBurnMath.GetBurnEndTime(last);
    }

    private void RemoveDraftNode()
    {
        if (draftNode == null)
            return;
        visualController?.DestroyVisual(draftNode);
        draftNode = null;
        draftCenter = null;
        previewController?.Clear();
        trajectoryRenderer?.ClearPreview();
        uiController?.ResetEditingUI();
        RefreshSetupNodeButtonState();
    }

    public bool TryGetCurrentNodeIndex(out float currentFloatIndex)
    {
        currentFloatIndex = 0f;

        var node = EditingNode;
        if (node == null || node.trajectorySnapshot == null || node.trajectorySnapshot.Count < 2)
            return false;

        float dt = Mathf.Max(1e-5f, node.snapshotDeltaTime);
        currentFloatIndex = (float)((node.burnTime - node.snapshotStartTime) / dt);
        currentFloatIndex = Mathf.Clamp(currentFloatIndex, 0f, node.trajectorySnapshot.Count - 1f);
        return true;
    }

    public void SetNodeAtFloatIndex(float floatIndex)
    {
        var node = EditingNode;
        if (node != null)
            SetNodeOffset(node, (double)floatIndex * node.snapshotDeltaTime);
    }

    public void NudgeNodeTime(double seconds)
    {
        var node = EditingNode;
        if (node != null)
            SetNodeOffset(node, node.burnTime - node.snapshotStartTime + seconds);
    }

    internal void CenterDraft(FleetTiming apsis)
    {
        if (draftNode == null || !allowNodeSlider || !bodyRuntimeCoordinator) return;
        var error = ManeuverNodeTiming.FindApsis(draftNode, bodyService.CentralBody,
            bodyRuntimeCoordinator.SimulationTimeSeconds, apsis, out double center);
        if (error != null)
        {
            uiController?.ShowTimingFeedback(error);
            return;
        }
        draftCenter = (apsis, center);
        uiController?.ShowCenter(apsis);
        RecenterDraft();
        RefreshDraftFeedback();
    }

    private void RefreshDraftFeedback()
    {
        if (draftCenter.HasValue)
            uiController?.ShowTimingFeedback(draftCenter.Value.apsis == FleetTiming.Apogee
                ? "Midpoint at apogee. Move ignition to release."
                : "Midpoint at perigee. Move ignition to release.");
        else
            uiController?.ShowPreviewManeuverFeedback(AddingDraft);
    }

    private void ReleaseCenter()
    {
        draftCenter = null;
        uiController?.ShowCenter(null);
        RefreshDraftFeedback();
    }

    private void RecenterDraft()
    {
        double start = draftCenter.Value.time - ManeuverNodeTiming.ScheduledDuration(draftNode.duration) / 2;
        SetNodeOffset(draftNode, start - draftNode.snapshotStartTime, centering: true);
    }

    private void SetNodeOffset(ManeuverNode node, double seconds, bool centering = false)
    {
        var traj = node.trajectorySnapshot;
        double dt = node.snapshotDeltaTime;
        if (node.isFinalized || traj == null || traj.Count < 2 || dt <= 0 || !double.IsFinite(seconds))
            return;

        double earliest = AddingDraft ? GetLastManualBurnEnd() + 1 - node.snapshotStartTime : 0;
        double last = (traj.Count - 1) * dt;
        if (centering && (seconds < earliest || seconds > last ||
            node.snapshotStartTime + seconds <= bodyRuntimeCoordinator.SimulationTimeSeconds))
        {
            // Keep the last valid ignition rather than wrapping an oversized burn to the next lap.
            ReleaseCenter();
            previewController?.RequestPreview(node, interactionActive: true);
            uiController?.ShowTimingFeedback("Burn no longer fits. Kept the previous ignition.");
            return;
        }
        if (!centering && draftCenter.HasValue) ReleaseCenter();
        seconds = System.Math.Min(last, System.Math.Max(earliest, seconds));
        if (allowNodeSlider)
            uiController?.SetNodeSliderValueWithoutNotify((float)(seconds / dt));

        double burnTime = node.snapshotStartTime + seconds;
        if (burnTime == node.burnTime && !centering)
            return;

        node.burnTime = burnTime;
        node.position = TrajectorySampler.PositionAt(node, seconds);
        if (node.marker != null)
            node.marker.transform.position = node.position;

        previewController?.RequestPreview(node, interactionActive: true);

        MarkAdjusted();
    }

    private void OnBurnDirectionChangedFromUI(BurnType direction)
    {
        // Before a draft exists the dropdown only chooses the next burn.
        if (draftNode == null || draftNode.isFinalized || draftNode.burnType == direction) return;
        draftNode.burnType = direction;
        previewController?.RequestPreview(draftNode, interactionActive: true);
        MarkAdjusted();
    }

    private void OnBurnDurationChangedFromUI(float newDuration)
    {
        if (EditingNode != null && !EditingNode.isFinalized)
        {
            EditingNode.duration = newDuration;
            if (draftCenter.HasValue)
            {
                RecenterDraft();
                return;
            }
            previewController?.RequestPreview(EditingNode, interactionActive: true);
            MarkAdjusted();
        }
    }

    private void OnThrustScaleChangedFromUI(float newScale)
    {
        if (configurationBody != null)
        {
            configurationBody.TryConfigurePropulsion(configurationBody.EngineThrustNewtons,
                configurationBody.SpecificImpulseSeconds, newScale);
            uiController?.SetThrustScaleWithoutNotify(configurationBody.ThrustScale);
        }
    }

    private void MarkAdjusted()
    {
        uiController?.SetPlaceButtonInteractable(true);
    }

    public BurnType GetBurnChoice()
    {
        return uiController != null
            ? uiController.GetBurnChoice()
            : BurnType.Prograde;
    }
}
