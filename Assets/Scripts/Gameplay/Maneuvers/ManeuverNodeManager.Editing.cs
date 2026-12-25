using UnityEngine;
using System.Collections.Generic;

public partial class ManeuverNodeManager
{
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

        if (bodyRuntimeCoordinator != null && bodyRuntimeCoordinator.IsNodeBurnInProgress)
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
                (addingToSequence && (CurrentNode == null || !CurrentNode.isFinalized)))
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
                duration = burnDuration,
                isFinalized = false,
                burnType = GetBurnChoice(),
                trajectorySnapshot = traj,
                snapshotStartTime = startTime,
                snapshotDeltaTime = usedDt
            };

            if (precedingNode != null)
            {
                node.hasPredictionSeed = true;
                node.predictionSeedTime = precedingNode.predictedBurnEndTime;
                node.predictionSeedPosition = precedingNode.predictedPostBurnPosition;
                node.predictionSeedVelocity = precedingNode.predictedPostBurnVelocity;
                node.predictionSeedMassKg = precedingNode.predictedPostBurnMassKg;
                node.predictionSeedFuelKg = precedingNode.predictedPostBurnFuelKg;
            }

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
        if (EditingNode == null)
            return;

        var node = EditingNode;
        if (node == null || node.marker == null)
            return;


        ResolveNodeBurnTimeIntoFuture(node);
        if (draftNode == node && node.burnTime < GetLastManualBurnEnd() + 1f)
            node.burnTime = GetLastManualBurnEnd() + 1f;
        BuildNodeFixedStepSchedule(node);
        if (context?.GroundControl==true)
        {
            node.pinnedWorldPosition=node.marker.transform.position;
            var review=new FleetCommand.Review {Body=node.targetBody,Node=node};
            if (!context.Uplinks.Queue(new FleetCommand(),review))
            {
                context.Scenarios?.Notify("Cannot queue burn. Check pending uplinks and allow more than 6 seconds before ignition.");
                return;
            }
            if (draftNode==node) RemoveDraftNode();
            else ClearNode();
            uiController?.SetEditingEnabled(false);
            context.Scenarios?.Notify("Burn queued for upload. Check Fleet Operations > Uplinks.");
            return;
        }

        node.isFinalized = true;
        node.targetBody.LogCommand($"Queued {node.burnType.ToDisplayName()} at T+{node.burnTime:F1}s");
        context.Scenarios?.Modified();
        node.marker.transform.SetParent(null, true);
        node.pinnedWorldPosition = node.marker.transform.position;
        node.isPinned = true;

        if (draftNode == node)
        {
            if (CurrentNode == null)
                CurrentNode = node;
            else
                manualQueue.Enqueue(node);
            draftNode = null;
        }

        thrustController?.StopForwardThrust();
        visualController?.SetupNodeVisuals(node, isPreview: false, manager: this);
        uiController?.SetEditingEnabled(false);

        if (tutorialController != null && tutorialController.inTutorialMode)
            tutorialController.hasPlacedNode = true;

        trajectoryRenderer?.CommitPreviewAsPlannedManeuver();
        trajectoryRenderer?.ClearPreview();
        previewController?.RequestReadoutRefresh(node, immediate: true);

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

        // Round upward so placement never starts early or shortens the requested burn.
        double startStep = System.Math.Max(
            System.Math.Ceiling((double)currentTime / scheduleDt),
            System.Math.Ceiling((double)node.burnTime / scheduleDt)
        );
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

        if (CurrentNode != null && CurrentNode.isFinalized)
        {
            RemoveDraftNode();
            draftNode = node;
        }
        else
        {
            ClearNode();
            CurrentNode = node;
        }

        visualController?.SetupNodeVisuals(node, isPreview: true, manager: this);

        previewController?.RequestPreview(node, interactionActive: false);

        uiController?.SetEditingEnabled(true);
        uiController?.SetupNodeSlider(node);
        RefreshSetupNodeButtonState();
        uiController?.ShowPreviewManeuverFeedback(draftNode != null);
    }

    private double GetLastManualBurnEnd()
    {
        double end = CurrentNode != null && CurrentNode.isFinalized
            ? ManeuverBurnMath.GetBurnEndTime(CurrentNode) : 0f;
        foreach (var node in manualQueue)
            end = System.Math.Max(end, ManeuverBurnMath.GetBurnEndTime(node));
        return end;
    }

    private void RemoveDraftNode()
    {
        if (draftNode == null)
            return;
        visualController?.DestroyVisual(draftNode);
        draftNode = null;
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

    private void SetNodeOffset(ManeuverNode node, double seconds)
    {
        var traj = node.trajectorySnapshot;
        double dt = node.snapshotDeltaTime;
        if (node.isFinalized || traj == null || traj.Count < 2 || dt <= 0 || !double.IsFinite(seconds))
            return;

        double earliest = node == draftNode ? GetLastManualBurnEnd() + 1 - node.snapshotStartTime : 0;
        seconds = System.Math.Min((traj.Count - 1) * dt, System.Math.Max(earliest, seconds));
        if (allowNodeSlider)
            uiController?.SetNodeSliderValueWithoutNotify((float)(seconds / dt));

        double burnTime = node.snapshotStartTime + seconds;
        if (burnTime == node.burnTime)
            return;

        node.burnTime = burnTime;
        node.position = TrajectorySampler.PositionAt(node, seconds);
        if (node.marker != null)
            node.marker.transform.position = node.position;

        previewController?.RequestPreview(node, interactionActive: true);

        MarkAdjusted();
    }

    private void OnBurnDurationChangedFromUI(float newDuration)
    {
        burnDuration = newDuration;

        if (EditingNode != null && !EditingNode.isFinalized)
        {
            EditingNode.duration = burnDuration;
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

    private void ResolveNodeBurnTimeIntoFuture(ManeuverNode node)
    {
        if (node == null || bodyRuntimeCoordinator == null)
            return;

        if (node.hasPredictionSeed)
            return;

        if (!ManeuverNodeTiming.TryGetBoundOrbitPeriod(bodyService, node.targetBody, out float orbitalPeriod))
            return;

        node.burnTime = ManeuverNodeTiming.ResolveFutureBurnTime(
            node.burnTime,
            bodyRuntimeCoordinator.SimulationTimeSeconds,
            orbitalPeriod
        );
    }

}
