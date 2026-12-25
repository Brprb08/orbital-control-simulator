using UnityEngine;
using System.Collections.Generic;

/// <summary>Owns node queues, shared references, and component lifecycle.</summary>
public partial class ManeuverNodeManager : MonoBehaviour
{
    public const int MaxManualNodes = 4;
    [Header("Trajectory Rendering")]
    public TrajectoryRenderer trajectoryRenderer;
    public TimeController timeController;
    public ThrustController thrustController;

    [Header("Modular Controllers")]
    public ManeuverNodeUIController uiController;
    public ManeuverNodeVisualController visualController;
    public ManeuverPreviewController previewController;

    [Header("References")]
    public BodyRuntimeCoordinator bodyRuntimeCoordinator;

    [Header("UX Settings")]
    [SerializeField] private bool allowNodeSlider = true;

    [Header("Burn Tuning")]
    [SerializeField] private float burnDuration = 20f;
    [SerializeField] private float thrustPowerScale = 1f;
    public float LegacyDefaultThrustScale => thrustPowerScale;

    [Header("Node Orbit Sampling")]
    [SerializeField, Min(128)] private int minNodeOrbitSamples = 1024;
    [SerializeField, Min(256)] private int maxNodeOrbitSamples = 6000;

    private SimContext context;
    private BodyService bodyService;
    private TutorialController tutorialController;
    private UIRoot uiRoot;
    private NBody configurationBody;

    public ManeuverNode CurrentNode { get; private set; }
    public bool HasNode => CurrentNode != null || draftNode != null;
    internal bool LocksTracking => HasRendezvousPlan || EditingNode?.isFinalized==false ||
        (context?.IsMission==true && HasNode);
    internal int ScheduledManualCount => manualQueue.Count + (CurrentNode?.isFinalized==true ? 1 : 0);
    private readonly Queue<ManeuverNode> manualQueue = new();
    private ManeuverNode draftNode;
    private int nodeSnapshotGeneration;
    public ManeuverNode EditingNode => draftNode ?? CurrentNode;
    public int ManualNodeCount => HasRendezvousPlan ? 0 : manualQueue.Count +
        (CurrentNode != null && CurrentNode.isFinalized ? 1 : 0) + (draftNode != null ? 1 : 0);

    private ManeuverNode LastManualNode()
    {
        var last = CurrentNode;
        foreach (var queued in manualQueue) last = queued;
        return last;
    }

    // Completion advances the queue; explicit removal/cancellation always clears the whole plan.
    public void CompleteNode(ManeuverNode node)
    {
        if (node != CurrentNode)
            return;
        node?.RecordCompletion();
        if (trajectoryRenderer && node != null)
            trajectoryRenderer.NotifyNodeFinished(node.targetBody);
        if (HasRendezvousPlan)
        {
            AdvanceRendezvousPlan();
            return;
        }
        visualController?.DestroyVisual(CurrentNode);
        CurrentNode = manualQueue.Count > 0 ? manualQueue.Dequeue() : null;
        if (CurrentNode == null && draftNode != null)
        {
            CurrentNode = draftNode;
            draftNode = null;
            uiController?.SetEditingEnabled(true);
        }
        if (CurrentNode == null && draftNode == null)
            ClearNode();
        else
        {
            RefreshSetupNodeButtonState();
            if (!EditingNode.isFinalized)
                uiController?.ShowPreviewManeuverFeedback(draftNode != null);
            uiRoot?.RefreshFlightUi();
        }
    }

    public OrbitalParameters PreviewOrbitParams =>
        previewController != null ? previewController.PreviewOrbitParams : new OrbitalParameters(false);

    private bool _initialized;

    public void Initialize(SimContext ctx)
    {
        if (_initialized)
            return;

        _initialized = true;

        context = ctx;
        bodyRuntimeCoordinator = ctx.BodyRuntimeCoordinator;
        if (bodyRuntimeCoordinator != null) bodyRuntimeCoordinator.SatellitesCollided += OnSatelliteCollision;
        trajectoryRenderer = ctx.TrajectoryRenderer;
        timeController = ctx.TimeController;
        tutorialController = ctx.TutorialController;
        thrustController = ctx.ThrustController;
        uiRoot = ctx.UIRoot;
        bodyService = ctx.BodyService;

        if (uiController != null)
        {
            uiController.Initialize(
                defaultBurnDuration: burnDuration,
                defaultThrustScale: thrustPowerScale,
                allowNodeSlider: allowNodeSlider
            );

            uiController.NodeTimeSliderChanged += SetNodeAtFloatIndex;
            uiController.BurnDurationChanged += OnBurnDurationChangedFromUI;
            uiController.ThrustScaleChanged += OnThrustScaleChangedFromUI;
            RefreshSetupNodeButtonState();
        }

        if (previewController != null)
        {
            previewController.Initialize(
                bodyService: bodyService,
                bodyRuntimeCoordinator: bodyRuntimeCoordinator,
                trajectoryRenderer: trajectoryRenderer
            );
            previewController.AccuratePreviewLimitExceededChanged += OnAccuratePreviewLimitExceededChanged;
        }

        if (trajectoryRenderer != null)
            trajectoryRenderer.TrackedBodyChanged += OnTrackedBodyChanged;
        ObserveFlightConfiguration(ctx.CameraTracker?.CurrentBody);
    }

    private void LateUpdate()
    {
        uiController?.SetInsufficientFuelWarning(EditingNode != null && EditingNode.insufficientPropellant);
        if (uiController && bodyRuntimeCoordinator)
            uiController.UpdateTimeline(HasRendezvousPlan ? null : CurrentNode, manualQueue,
                bodyRuntimeCoordinator.SimulationTimeSeconds, bodyRuntimeCoordinator.IsNodeBurnInProgress);
        UpdatePinnedNodeVisuals();
    }

    private void OnDestroy()
    {
        if (rendezvousBody != null) rendezvousBody.FlightConfigurationChanged -= OnRendezvousConfigurationChanged;
        if (rendezvousTarget != null) rendezvousTarget.FlightConfigurationChanged -= OnRendezvousConfigurationChanged;
        if (bodyRuntimeCoordinator != null) bodyRuntimeCoordinator.SatellitesCollided -= OnSatelliteCollision;
        ObserveFlightConfiguration(null);
        if (trajectoryRenderer != null)
            trajectoryRenderer.TrackedBodyChanged -= OnTrackedBodyChanged;

        if (uiController != null)
        {
            uiController.NodeTimeSliderChanged -= SetNodeAtFloatIndex;
            uiController.BurnDurationChanged -= OnBurnDurationChangedFromUI;
            uiController.ThrustScaleChanged -= OnThrustScaleChangedFromUI;
            uiController.Dispose();
        }

        if (previewController != null)
            previewController.AccuratePreviewLimitExceededChanged -= OnAccuratePreviewLimitExceededChanged;
    }

    private void UpdatePinnedNodeVisuals()
    {
        if (!HasNode)
            return;
        var node = EditingNode;

        if (node.isFinalized && node.isPinned && node.marker != null)
        {
            if (node.marker.transform.position != node.pinnedWorldPosition)
                node.marker.transform.position = node.pinnedWorldPosition;

            if (node.marker.transform.parent != null)
                node.marker.transform.SetParent(null, true);
        }

    }

    private void OnTrackedBodyChanged(NBody oldBody, NBody newBody)
    {
        ObserveFlightConfiguration(newBody);
        if ((HasNode || HasRendezvousPlan) && oldBody != newBody)
        {
            ParkSchedule();
            if (HasNode || HasRendezvousPlan) ClearNode();
        }
        if (oldBody!=newBody) AttachSchedule(newBody);

        bool active = EditingNode != null && EditingNode.targetBody == newBody &&
                      !EditingNode.isFinalized;

        uiController?.SetNodeTimeSliderInteractable(active);
    }

    internal bool UsesGroundQueue => context?.GroundControl==true;

    internal bool CanCancelNow(NBody craft)
    {
        if (!UsesGroundQueue) return true;
        if (!HasRendezvousPlan || craft!=rendezvousBody) return false;
        double deadline=CurrentNode?.burnTime ?? RendezvousArrivalTime;
        bool queued=context.Uplinks.QueueGuidance(craft,rendezvousTarget,null,0,RendezvousArrivalTime,deadline);
        context.Scenarios?.Notify(queued ? "Rendezvous cancellation queued. Plan remains live until acknowledged." :
            "Cancellation unavailable. Check time remaining and pending uploads.");
        return false;
    }

    public void RemoveFromEditor()
    {
        if (draftNode == null)
        {
            if (CurrentNode?.isFinalized==true && context?.GroundControl==true && !HasRendezvousPlan)
            {
                var cancel=new FleetCommand {Action=FleetCommand.Kind.Cancel,Epoch=bodyRuntimeCoordinator.SimulationTimeSeconds};
                var review=cancel.Preview(context,CurrentNode.targetBody);
                bool sent=cancel.Apply(context,review);
                context.Scenarios?.Notify(sent ? "Cancellation queued. Schedule stays live until acknowledged." :
                    review.Error ?? "Cannot queue cancellation.");
                return;
            }
            if (HasRendezvousPlan && !CanCancelNow(rendezvousBody)) return;
            ClearNode();
            return;
        }

        nodeSnapshotGeneration++;
        RemoveDraftNode();
        uiController?.SetEditingEnabled(false);
        uiController?.ClearManeuverFeedback();
        previewController?.RequestReadoutRefresh(LastManualNode(), immediate: true);
        uiRoot?.RefreshFlightUi();
    }

    public void ClearNode()
    {
        nodeSnapshotGeneration++;
        if (!transferring && CurrentNode?.isFinalized==true && CurrentNode.targetBody)
        {
            CurrentNode.targetBody.CancelBatch(CurrentNode);
            foreach(var n in manualQueue) CurrentNode.targetBody.CancelBatch(n);
            CurrentNode.targetBody.LogCommand("Schedule canceled");
        }
        if (!transferring && (HasRendezvousPlan || CurrentNode?.isFinalized == true)) context?.Scenarios?.Modified();
        bool canceledRendezvous = HasRendezvousPlan;
        if (rendezvousBody != null) rendezvousBody.FlightConfigurationChanged -= OnRendezvousConfigurationChanged;
        if (rendezvousTarget != null) rendezvousTarget.FlightConfigurationChanged -= OnRendezvousConfigurationChanged;
        rendezvousQueue.Clear();
        foreach (var queued in manualQueue) visualController?.DestroyVisual(queued);
        manualQueue.Clear();
        RemoveDraftNode();
        rendezvousPlan = null;
        rendezvousBody = rendezvousTarget = null;
        HasRendezvousPlan = false;
        if (thrustController != null && thrustController.IsNodeBurnActive)
            thrustController.StopNodeBurn();

        if (CurrentNode != null)
            visualController?.DestroyVisual(CurrentNode);

        CurrentNode = null;

        trajectoryRenderer?.ClearPreview();
        trajectoryRenderer?.ClearPlannedManeuver();
        previewController?.Clear();
        uiController?.ResetEditingUI();
        uiController?.SetInsufficientFuelWarning(false);
        uiController?.ClearManeuverFeedback();
        RefreshSetupNodeButtonState();
        uiRoot?.RefreshFlightUi();
        if (canceledRendezvous) RendezvousEnded?.Invoke(RendezvousOutcome.Canceled, "Rendezvous canceled.");
    }

    private void ObserveFlightConfiguration(NBody body)
    {
        if (configurationBody != null)
            configurationBody.FlightConfigurationChanged -= OnFlightConfigurationChanged;
        configurationBody = body;
        if (configurationBody == null)
            return;
        configurationBody.FlightConfigurationChanged += OnFlightConfigurationChanged;
        uiController?.SetThrustScaleWithoutNotify(configurationBody.ThrustScale);
    }

    private void OnFlightConfigurationChanged(NBody body)
    {
        InvalidateLaterManualNodes(body);
        uiController?.SetThrustScaleWithoutNotify(body.ThrustScale);
        trajectoryRenderer?.RequestPredictionRefresh();
        if (EditingNode != null && EditingNode.targetBody == body && !EditingNode.isFinalized)
        {
            previewController?.RequestPreview(EditingNode, interactionActive: false);
            MarkAdjusted();
        }
    }

    internal void InvalidateLaterManualNodes(NBody body)
    {
        if (HasRendezvousPlan || CurrentNode == null || CurrentNode.targetBody != body ||
            !CurrentNode.isFinalized)
            return;

        nodeSnapshotGeneration++;
        if (manualQueue.Count == 0 && draftNode == null && !CurrentNode.hasPredictionSeed)
            return;
        bool removed = manualQueue.Count > 0 || draftNode != null;
        foreach (var queued in manualQueue) visualController?.DestroyVisual(queued);
        manualQueue.Clear();
        RemoveDraftNode();
        if (removed)
        {
            uiController?.SetEditingEnabled(false);
            uiController?.ShowPlanChangedFeedback();
            trajectoryRenderer?.ClearPlannedManeuver();
        }
        CurrentNode.hasPredictedPostBurnState = false;
        // The surviving node must now predict from live state rather than an obsolete predecessor.
        CurrentNode.hasPredictionSeed = false;
        previewController?.RequestReadoutRefresh(CurrentNode);
        RefreshSetupNodeButtonState();
        uiRoot?.RefreshFlightUi();
    }

    public void SetSetupNodeButtonInteractable(bool interactable)
    {
        bool blockedByExistingNode = HasRendezvousPlan || draftNode != null || ManualNodeCount >= MaxManualNodes;
        uiController?.SetSetupNodeButtonState(
            interactable && !blockedByExistingNode,
            blockedByExistingNode
        );
    }

    private void RefreshSetupNodeButtonState()
    {
        bool nodeBurnActive = bodyRuntimeCoordinator != null && bodyRuntimeCoordinator.IsNodeBurnInProgress;
        SetSetupNodeButtonInteractable(!nodeBurnActive);
        uiController?.SetManualSequenceState(ManualNodeCount, draftNode != null);
    }

    private void OnAccuratePreviewLimitExceededChanged(bool exceeded)
    {
        if (exceeded)
            uiController?.ShowPreviewHorizonLimitFeedback();
        else if (EditingNode != null && !EditingNode.isFinalized)
            uiController?.ShowPreviewManeuverFeedback(draftNode != null);
    }

}
