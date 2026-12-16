using UnityEngine;
using System.Collections.Generic;

public partial class ManeuverNodeManager
{
    public void OnAddManeuverNode()
    {
        if (HasRendezvousPlan)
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
            precedingNode = CurrentNode;
            foreach (var queued in manualQueue) precedingNode = queued;
            previewController?.RequestReadoutRefresh(precedingNode, immediate: true);
            if (!precedingNode.hasPredictedPostBurnState)
            {
                uiController?.ShowNodeSnapshotUnavailableFeedback();
                return;
            }
        }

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

            double timeFromPredictionStart = desiredBurnTime - startTime;
            if (timeFromPredictionStart < 0f)
                timeFromPredictionStart = 0f;

            float floatIndex = (float)(timeFromPredictionStart / usedDt);
            int index = Mathf.Clamp(Mathf.FloorToInt(floatIndex), 0, traj.Count - 2);
            float t = floatIndex - index;

            Vector3 a = traj[index];
            Vector3 b = traj[index + 1];
            Vector3 burnPos = Vector3.Lerp(a, b, t);

            var node = new ManeuverNode
            {
                position = burnPos,
                burnTime = desiredBurnTime,
                deltaV = Vector3.zero,
                targetBody = body,
                duration = burnDuration,
                isFinalized = false,
                burnType = GetBurnChoice(),
                trajectorySnapshot = new List<Vector3>(traj),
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
        if (HasRendezvousPlan)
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

        node.isFinalized = true;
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
        uiController?.ShowFinalizedManeuverFeedback(ManualNodeCount);
        uiRoot?.RefreshAllUi();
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
        double burnSteps = System.Math.Max(1, System.Math.Ceiling((double)node.duration / scheduleDt));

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

        UpdateManeuverPrediction(node);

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

    public void RemoveNode(ManeuverNode node)
    {
        if (node == draftNode) RemoveDraftNode();
        else if (node == CurrentNode) ClearNode();
    }

    public void DragNodeToFloatIndex(float floatIndex)
    {
        SetNodeAtFloatIndex(floatIndex);
    }

    public bool TryGetCurrentNodeIndex(out float currentFloatIndex)
    {
        currentFloatIndex = 0f;

        if (EditingNode == null)
            return false;

        var node = EditingNode;
        if (node == null || node.trajectorySnapshot == null || node.trajectorySnapshot.Count < 2)
            return false;

        float dt = Mathf.Max(1e-5f, node.snapshotDeltaTime);
        currentFloatIndex = (float)((node.burnTime - node.snapshotStartTime) / dt);
        currentFloatIndex = Mathf.Clamp(currentFloatIndex, 0f, node.trajectorySnapshot.Count - 1.0001f);
        return true;
    }

    public void UpdateManeuverPrediction(ManeuverNode node = null)
    {
        if (trajectoryRenderer == null)
            return;

        node ??= EditingNode;
        if (node == null || node.isFinalized)
            return;

        if (!TrajectorySampler.TrySampleAtBurnTime(node, out var pos, out _, out _))
            return;

        node.position = pos;
    }

    public void SetNodeAtFloatIndex(float floatIndex)
    {
        if (EditingNode == null)
            return;

        var node = EditingNode;
        if (node.isFinalized)
            return;

        var traj = node.trajectorySnapshot;
        if (traj == null || traj.Count < 2)
            return;

        int count = traj.Count;
        if (node == draftNode)
        {
            float earliest = (float)((GetLastManualBurnEnd() + 1f - node.snapshotStartTime) /
                Mathf.Max(1e-5f, node.snapshotDeltaTime));
            floatIndex = Mathf.Max(floatIndex, earliest);
        }
        floatIndex = Mathf.Clamp(floatIndex, 0f, count - 1.0001f);

        float sampleDt = Mathf.Max(1e-5f, node.snapshotDeltaTime);
        double newBurnTime = node.snapshotStartTime + floatIndex * sampleDt;

        Vector3 p = TrajectorySampler.SampleAtIndex(traj, floatIndex);

        if (System.Math.Abs(newBurnTime - node.burnTime) <= 1e-4f &&
            (p - node.position).sqrMagnitude <= 1e-6f)
        {
            return;
        }

        node.burnTime = newBurnTime;
        node.position = p;

        if (node.marker != null)
            node.marker.transform.position = p;

        UpdateManeuverPrediction(node);
        previewController?.RequestPreview(node, interactionActive: true);

        if (allowNodeSlider)
            uiController?.SetNodeSliderValueWithoutNotify(floatIndex);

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
