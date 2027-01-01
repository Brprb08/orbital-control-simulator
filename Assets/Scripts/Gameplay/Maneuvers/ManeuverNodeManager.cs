using UnityEngine;

/// <summary>Edits drafts and displays the selected spacecraft's flight plan.</summary>
public partial class ManeuverNodeManager : MonoBehaviour
{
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
    [SerializeField] private float burnDuration = 5f;
    [SerializeField] private float thrustPowerScale = 1f;
    public float LegacyDefaultThrustScale => thrustPowerScale;

    [Header("Node Orbit Sampling")]
    [SerializeField, Min(128)] private int minNodeOrbitSamples = 1024;
    [SerializeField, Min(256)] private int maxNodeOrbitSamples = 6000;

    private SimContext context;
    private BodyService bodyService;
    private TutorialController tutorialController;
    private UIRoot uiRoot;
    internal bool CanDragNode => timeController?.IsPlanningHeld != true && uiRoot?.HudHidden != true;
    private NBody configurationBody;

    private NBody planBody;
    internal NBody PlanBody => planBody;
    public ManeuverNode CurrentNode => planBody?.NextCommand ?? draftNode;
    public bool HasNode => CurrentNode != null;
    internal bool LocksTracking => HasRendezvousPlan || EditingNode?.isFinalized==false ||
        (context?.UsesWorkspace == false && HasNode);
    private ManeuverNode draftNode;
    private bool AddingDraft => draftNode != null && planBody?.NextCommand != null;
    private int nodeSnapshotGeneration;
    public ManeuverNode EditingNode => draftNode ?? CurrentNode;
    public int ManualNodeCount => HasRendezvousPlan ? 0 :
        (planBody?.Onboard.Count ?? 0) + (draftNode != null ? 1 : 0);

    private ManeuverNode LastManualNode()
    {
        var orders = planBody?.Onboard;
        return orders == null || orders.Count == 0 ? null : orders[orders.Count - 1];
    }

    internal bool TrackedBurnInProgress => planBody != null && planBody.IsExecutingScheduledBurn;

    // Only the displayed plan needs UI callbacks. Background orders run without
    // a manager, and selection changes never interrupt a firing spacecraft.
    private void SetPlanBody(NBody body)
    {
        if (planBody == body) return;
        if (planBody != null)
        {
            planBody.Onboard.Completed -= OnCommandCompleted;
            planBody.ThrustChanged -= OnPlanThrustChanged;
        }
        planBody = body;
        if (body != null)
        {
            body.Onboard.Completed += OnCommandCompleted;
            body.ThrustChanged += OnPlanThrustChanged;
        }
        OnPlanThrustChanged(body);
    }

    private void OnPlanThrustChanged(NBody body)
    {
        if (thrustController != null)
            thrustController.ShowScheduledBurn(body != null && body.IsExecutingScheduledBurn ? body.NextCommand : null);
    }

    private void OnCommandCompleted(ManeuverNode node)
    {
        trajectoryRenderer?.NotifyNodeFinished(node.targetBody);
        visualController?.DestroyVisual(node);
        if (HasRendezvousPlan)
        {
            AdvanceRendezvousPlan();
            return;
        }
        if (planBody.NextCommand == null) SetPlanBody(null);
        if (!HasNode)
            DetachSchedule();
        else
        {
            if (draftNode != null && !AddingDraft) uiController?.SetEditingEnabled(true);
            RefreshSetupNodeButtonState();
            if (!EditingNode.isFinalized)
                RefreshDraftFeedback();
            uiRoot?.RefreshFlightUi();
        }
    }

    public OrbitalParameters PreviewOrbitParams =>
        previewController != null ? previewController.PreviewOrbitParams : new OrbitalParameters(false);

    private TrajectoryComputeController compute;
    private bool _initialized;

    internal void Initialize(SimContext ctx, TrajectoryComputeController compute = null)
    {
        if (_initialized)
            return;

        _initialized = true;

        context = ctx;
        this.compute = compute;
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
            uiController.CenterRequested += CenterDraft;
            uiController.BurnDirectionChanged += OnBurnDirectionChangedFromUI;
            uiController.BurnDurationChanged += OnBurnDurationChangedFromUI;
            uiController.ThrustScaleChanged += OnThrustScaleChangedFromUI;
            RefreshSetupNodeButtonState();
        }

        if (previewController != null)
        {
            previewController.Initialize(
                bodyService: bodyService,
                bodyRuntimeCoordinator: bodyRuntimeCoordinator,
                trajectoryRenderer: trajectoryRenderer,
                uplinks: ctx.Uplinks
            );
            previewController.AccuratePreviewLimitExceededChanged += OnAccuratePreviewLimitExceededChanged;
        }

        if (trajectoryRenderer != null)
            trajectoryRenderer.TrackedBodyChanged += OnTrackedBodyChanged;
        ObserveFlightConfiguration(ctx.CameraController?.CurrentBody);
    }

    private void LateUpdate()
    {
        if (draftCenter.HasValue && draftNode != null && bodyRuntimeCoordinator &&
            draftNode.burnTime <= bodyRuntimeCoordinator.SimulationTimeSeconds)
            ReleaseCenter();
        uiController?.SetBurnWarnings(EditingNode, previewController?.UploadHint);
        if (uiController && bodyRuntimeCoordinator)
            uiController.UpdateTimeline(HasRendezvousPlan ? null : planBody?.Onboard,
                bodyRuntimeCoordinator.SimulationTimeSeconds, TrackedBurnInProgress);
        UpdatePinnedNodeVisuals();
    }

    private void OnDestroy()
    {
        if (rendezvousBody != null) rendezvousBody.FlightConfigurationChanged -= OnRendezvousConfigurationChanged;
        if (rendezvousTarget != null) rendezvousTarget.FlightConfigurationChanged -= OnRendezvousConfigurationChanged;
        if (bodyRuntimeCoordinator != null) bodyRuntimeCoordinator.SatellitesCollided -= OnSatelliteCollision;
        SetPlanBody(null);
        ObserveFlightConfiguration(null);
        if (trajectoryRenderer != null)
            trajectoryRenderer.TrackedBodyChanged -= OnTrackedBodyChanged;

        if (uiController != null)
        {
            uiController.NodeTimeSliderChanged -= SetNodeAtFloatIndex;
            uiController.CenterRequested -= CenterDraft;
            uiController.BurnDirectionChanged -= OnBurnDirectionChangedFromUI;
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

    internal void OnTrackedBodyChanged(NBody oldBody, NBody newBody)
    {
        ObserveFlightConfiguration(newBody);
        if (oldBody!=newBody && !HasRendezvousPlan)
        {
            if (HasNode || planBody != null) DetachSchedule();
            else nodeSnapshotGeneration++;
            uiController?.ResetBurnChoice(burnDuration);
            AttachSchedule(newBody);
        }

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
        context.Notify(queued ? "Rendezvous cancellation queued. Plan remains live until acknowledged." :
            "Cancellation unavailable. Check time remaining and pending uploads.");
        return false;
    }

    public void RemoveFromEditor()
    {
        if (!AddingDraft)
        {
            if (CurrentNode?.isFinalized==true && context?.GroundControl==true && !HasRendezvousPlan)
            {
                var cancel=new FleetCommand {Action=FleetCommand.Kind.Cancel,Epoch=bodyRuntimeCoordinator.SimulationTimeSeconds};
                var review=cancel.Preview(context,CurrentNode.targetBody);
                bool sent=cancel.Apply(context,review);
                context.Notify(sent ? "Cancellation queued. Schedule stays live until acknowledged." :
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
        if (HasRendezvousPlan || CurrentNode?.isFinalized == true) context?.Changes.Modified();
        bool canceledRendezvous = HasRendezvousPlan;
        if (rendezvousBody != null) rendezvousBody.FlightConfigurationChanged -= OnRendezvousConfigurationChanged;
        if (rendezvousTarget != null) rendezvousTarget.FlightConfigurationChanged -= OnRendezvousConfigurationChanged;
        rendezvousPlan = null;
        rendezvousBody = rendezvousTarget = null;
        HasRendezvousPlan = false;
        DetachSchedule(cancel:true);
        if (canceledRendezvous) RendezvousEnded?.Invoke(RendezvousOutcome.Canceled, "Rendezvous canceled.");
    }

    private void DetachSchedule(bool cancel=false)
    {
        nodeSnapshotGeneration++;
        if (planBody != null)
        {
            foreach (var node in planBody.Onboard) visualController?.DestroyVisual(node);
            if (cancel) planBody.Onboard.CancelAll();
        }
        SetPlanBody(null);
        visualController?.DestroyVisual(draftNode);
        draftNode = null;
        draftCenter = null;

        trajectoryRenderer?.ClearPreview();
        trajectoryRenderer?.ClearPlannedManeuver();
        previewController?.Clear();
        uiController?.ResetEditingUI();
        uiController?.SetBurnWarnings(null);
        uiController?.ClearManeuverFeedback();
        RefreshSetupNodeButtonState();
        uiRoot?.RefreshFlightUi();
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

    internal void PointingChanged()
    {
        if (draftNode != null) previewController?.RequestPreview(draftNode, interactionActive: true);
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
        if (body.Onboard.Count == 1 && draftNode == null && !CurrentNode.hasPredictionSeed)
            return;
        bool removed = body.Onboard.Count > 1 || draftNode != null;
        foreach (var queued in body.Onboard)
            if (queued!=body.NextCommand) visualController?.DestroyVisual(queued);
        body.Onboard.CancelFollowing();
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
        bool blockedByExistingNode = HasRendezvousPlan || draftNode != null || ManualNodeCount >= SpacecraftPlan.Capacity;
        uiController?.SetSetupNodeButtonInteractable(interactable && !blockedByExistingNode);
    }

    private void RefreshSetupNodeButtonState()
    {
        SetSetupNodeButtonInteractable(!TrackedBurnInProgress);
        uiController?.SetManualSequenceState(ManualNodeCount, draftNode != null);
    }

    private void OnAccuratePreviewLimitExceededChanged(bool exceeded)
    {
        if (exceeded)
            uiController?.ShowPreviewHorizonLimitFeedback();
        else if (EditingNode != null && !EditingNode.isFinalized)
            RefreshDraftFeedback();
    }

}
