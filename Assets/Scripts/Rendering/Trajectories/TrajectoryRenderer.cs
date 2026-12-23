using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Orchestrates tracked-body trajectory rendering. Line ownership, preview
/// rendering, burn traces, and prediction worker state live in helper classes;
/// this class decides when those helpers should refresh.
/// </summary>
// Camera/body rendering runs first; procedural line meshes rebuild at order 200.
[DefaultExecutionOrder(100)]
public class TrajectoryRenderer : MonoBehaviour
{
    private const float UiIntervalSeconds = 0.5f;
    // 100 m of radial separation, above the near-circular direction fallback in LEO.
    internal const float NearCircularUnitsThreshold = 0.1f / SimulationUnits.KilometersPerUnit;

    [Header("Prediction")]
    [Tooltip("Runtime diagnostic only. The prediction planner chooses the actual step count per request.")]
    [Min(1)] public int predictionSteps = 5000;
    [Min(0.0001f)] public float predictionDeltaTime = 7f;
    [Tooltip("Draw bound two-body coasts as geometric ellipses. Does not affect live integration or maneuver timing.")]
    public bool useKeplerDisplay = true;
    public bool ShowingKeplerOrbit { get; private set; }
    public bool orbitIsDirty = true;

    [Header("Debounce")]
    [Tooltip("Coalesce rapid orbitIsDirty toggles to avoid churn.")]
    [SerializeField, Range(0, 5)] private int dirtyDebounceFrames = 2;
    private int dirtyDebounceCounter;

    [Header("Continuous Refresh")]
    [SerializeField] private bool enableContinuousRefresh = true;
    [SerializeField, Min(0.001f)] private float continuousPositionDriftThreshold = 0.1f;
    [SerializeField, Min(0.0001f)] private float continuousVelocityDriftThreshold = 0.01f;
    [SerializeField, Min(0.01f)] private float minimumContinuousRefreshInterval = 0.05f;

    [Header("Continuous Quality")]
    [SerializeField, Min(32)] private int continuousCoarseMaxOutputPoints = 384;
    [SerializeField, Min(64)] private int continuousHighQualityMaxOutputPoints = 1600;
    [SerializeField, Min(0.1f)] private float continuousHighQualityInterval = 3f;
    [SerializeField, Min(0f)] private float finalPassSettleDelay = 0.25f;

    [Header("Long Drag Transfer Refresh")]
    [SerializeField] private TrajectoryDragRefreshPolicy dragRefreshPolicy = new();

    [Header("Refs")]
    public ThrustController thrustController;
    public CameraMovement cameraMovement;
    public BodyRuntimeCoordinator bodyRuntimeCoordinator;
    public BodyService bodyService;
    public NBody trackedBody;

    private CameraController cameraController;
    private TrajectoryUI ui;
    private Camera mainCamera;

    [Header("Lines")]
    [NonSerialized] public ProceduralLineRenderer predictionLine;
    [NonSerialized] public ProceduralLineRenderer originLine;
    [NonSerialized] public ProceduralLineRenderer apogeeLine;
    [NonSerialized] public ProceduralLineRenderer perigeeLine;
    [NonSerialized] public ProceduralLineRenderer preManeuverLine;
    [NonSerialized] public ProceduralLineRenderer previewLine;
    [NonSerialized] public ProceduralLineRenderer previewApogeeLine;
    [NonSerialized] public ProceduralLineRenderer previewPerigeeLine;
    [NonSerialized] public ProceduralLineRenderer plannedManeuverLine;
    [NonSerialized] public ProceduralLineRenderer burnLine;

    [Header("Appearance")]
    public Color predictionColor = new Color32(0x29, 0x78, 0xFF, 255);
    public Color originColor = Color.white;
    public Color apogeeColor = new Color32(0xFF, 0xB3, 0x00, 255);
    public Color perigeeColor = new Color32(0x00, 0xBF, 0xA5, 255);
    public Color burnColor = new Color32(0xFF, 0x3B, 0x30, 255);

    [Tooltip("Hide lines when the camera is closer than this distance to the tracked body.")]
    public float lineDisableDistance = 20f;

    [Header("State")]
    private bool isThrusting;
    private bool savedOriginalOrbit;
    private bool fullPassRequested;
    private bool wasThrusting;
    private bool nodeFinished;
    private bool ballisticOrbitDisplayPreferred;

    private bool showPredictionUser = true;
    private bool showOriginUser = true;
    private bool showApogeePerigeeUser = true;

    [Header("Burn Trace State")]
    [SerializeField, Min(0.01f)] private float burnSampleInterval = 0.25f;
    [SerializeField, Min(0f)] private float burnMinDistance = 0.05f;
    [SerializeField, Min(128)] private int burnMaxPoints = 1024;

    [Header("Outputs")]
    public List<Vector3> latestPrediction = new();
    public float latestPredictionDeltaTime;
    public float latestPredictionStartTime;
    public NBody latestPredictionBody;

    [Header("Preview")]
    public NBody referenceOrbitBody;

    [Header("Single Orbit Clipping")]
    [SerializeField] private bool clipToSingleOrbit = true;
    [SerializeField, Range(0.001f, 0.5f)] private float fullTurnEpsilon = 0.001f;

    public event Action<NBody, NBody> TrackedBodyChanged;

    private SimContext ctx;
    private BurnTraceModule burnTrace;
    private TrajectoryPreviewModule previewModule;
    private TrajectoryLineSet lines;
    private TrajectoryCentralBodyCache centralBodyCache;
    private readonly TrajectoryPredictionState predictionState = new();
    private readonly TrajectoryPredictionRunner predictionRunner = new();

    private List<Vector3> preManeuverSnapshot;
    private float uiNextTick;
    private float earliestFinalPassTime;
    private bool forceFastSwitchPreview;
    private bool trackedPredictionOwnershipActive;

    public void Initialize(SimContext simContext)
    {
        UnbindListeners();
        DisposeLineSet();
        if (dragRefreshPolicy == null)
            dragRefreshPolicy = new TrajectoryDragRefreshPolicy();

        ctx = simContext;
        bodyRuntimeCoordinator = ctx.BodyRuntimeCoordinator;
        cameraController = ctx.CameraController;
        cameraMovement = ctx.CameraMovement;
        thrustController = ctx.ThrustController;
        ui = ctx.UIRoot != null ? ctx.UIRoot.TrajectoryUI : null;
        bodyService = ctx.BodyService;

        mainCamera = Camera.main;
        RefreshCentralBodyCache(force: true);

        lines = TrajectoryLineSet.Create(
            transform,
            gameObject.layer,
            predictionColor,
            originColor,
            apogeeColor,
            perigeeColor,
            "#CCCCCC",
            "#FFD166",
            burnColor
        );

        BindLineRefs();

        burnTrace = new BurnTraceModule(
            burnLine,
            burnSampleInterval,
            burnMinDistance,
            burnMaxPoints
        );

        previewModule = new TrajectoryPreviewModule(
            owner: this,
            previewLine: previewLine,
            previewApogeeLine: previewApogeeLine,
            previewPerigeeLine: previewPerigeeLine,
            ctx: ctx,
            clipper: ClipTrajectorySphere,
            singleOrbitClipper: ClipPreviewToSingleOrbit
        );

        ValidateReferences();
        BindListeners();

        if (cameraController != null)
        {
            NBody current = cameraController.CurrentBody;
            if (current != null && current != trackedBody)
                SetTrackedBody(current);
        }
    }

    private void OnDestroy()
    {
        UnbindListeners();
        DisposeLineSet();
    }

    private void ValidateReferences()
    {
        if (!bodyRuntimeCoordinator) Debug.LogError("[TrajectoryRenderer] Missing BodyRuntimeCoordinator");
        if (!cameraMovement) Debug.LogError("[TrajectoryRenderer] Missing CameraMovement");
        if (!thrustController) Debug.LogError("[TrajectoryRenderer] Missing ThrustController");
        if (ui == null) Debug.LogError("[TrajectoryRenderer] Missing TrajectoryUI");
        if (!cameraController) Debug.LogError("[TrajectoryRenderer] Missing CameraController");
    }

    private void BindListeners()
    {
        if (cameraController != null)
        {
            cameraController.OnTrackedBodyChanged -= HandleTrackedBodyChanged;
            cameraController.OnTrackedBodyChanged += HandleTrackedBodyChanged;
        }

        if (ui != null)
        {
            ui.ClearPreManeuverClicked -= OnClearPreManeuverClicked;
            ui.ClearPreManeuverClicked += OnClearPreManeuverClicked;
        }
    }

    private void UnbindListeners()
    {
        if (cameraController != null)
            cameraController.OnTrackedBodyChanged -= HandleTrackedBodyChanged;

        if (ui != null)
            ui.ClearPreManeuverClicked -= OnClearPreManeuverClicked;
    }

    private void DisposeLineSet()
    {
        if (lines == null)
            return;

        lines.Dispose();
        lines = null;

        predictionLine = null;
        originLine = null;
        apogeeLine = null;
        perigeeLine = null;
        preManeuverLine = null;
        previewLine = null;
        previewApogeeLine = null;
        previewPerigeeLine = null;
        plannedManeuverLine = null;
        burnLine = null;
    }

    private void BindLineRefs()
    {
        predictionLine = lines?.Prediction;
        originLine = lines?.Origin;
        apogeeLine = lines?.Apogee;
        perigeeLine = lines?.Perigee;
        preManeuverLine = lines?.PreManeuver;
        previewLine = lines?.Preview;
        previewApogeeLine = lines?.PreviewApogee;
        previewPerigeeLine = lines?.PreviewPerigee;
        plannedManeuverLine = lines?.PlannedManeuver;
        burnLine = lines?.Burn;
    }

    public void SetTrackedBody(NBody body)
    {
        if (body == trackedBody && body != null)
        {
            RequestFullOrbitPass();
            MarkOrbitDirty();
            return;
        }

        NBody previousBody = trackedBody;

        InvalidatePredictionWork();
        ClearPreManeuverSnapshot();
        ClearAllLines();

        trackedBody = body;

        ResetTrackedBodyRuntimeState();

        if (previousBody != trackedBody) ui?.ClearOrbitalElements();
        TrackedBodyChanged?.Invoke(previousBody, trackedBody);

        if (trackedBody == null)
        {
            orbitIsDirty = false;
            forceFastSwitchPreview = false;
            HideTrackedOrbitUi();
            return;
        }

        forceFastSwitchPreview = true;
        ui?.SetApogeePerigeePanelVisible(true);
        RequestFullOrbitPass();
        MarkOrbitDirty();
    }

    internal void RefreshEditedOrbit()
    {
        InvalidatePredictionWork();
        ClearPreManeuverOrbit();
        ClearLatestPrediction();
        dragRefreshPolicy.Reset();
        ResetContinuousRefreshState();
        RequestFullOrbitPass();
        RequestPredictionRefresh();
    }

    public void RequestFullOrbitPass()
    {
        fullPassRequested = true;
        earliestFinalPassTime = Time.unscaledTime + finalPassSettleDelay;
    }

    public void RequestPredictionRefresh()
    {
        MarkOrbitDirty();
    }

    public void ClearPreManeuverOrbit()
    {
        ClearBurnTrace();
        ClearReferenceOrbit();
    }

    private void ClearReferenceOrbit()
    {
        ClearPreManeuverSnapshot();
        if (referenceOrbitBody != null)
        {
#if UNITY_EDITOR
            if (!Application.isPlaying)
                DestroyImmediate(referenceOrbitBody.gameObject);
            else
                Destroy(referenceOrbitBody.gameObject);
#else
            Destroy(referenceOrbitBody.gameObject);
#endif
            referenceOrbitBody = null;
        }
    }

    public void ClearBurnTrace()
    {
        burnTrace?.Reset();
    }

    public void ClearAllLines()
    {
        lines?.ClearAll();
        ResetRenderedTrajectoryState();
    }

    public void SetLineVisibility(bool showPrediction, bool showOrigin, bool showApogeePerigee)
    {
        showPredictionUser = showPrediction;
        showOriginUser = showOrigin;
        showApogeePerigeeUser = showApogeePerigee;

        ApplyEffectiveLineVisibility();
    }

    public void QuickPreviewFromState(Vector3 startPos, Vector3 startVel, float bodyMass)
    {
        EnsurePreviewLinesVisible();
        previewModule?.QuickPreviewFromState(startPos, startVel, bodyMass);
    }

    public void ClearPreview()
    {
        previewModule?.ClearPreview();
    }

    public void CommitPreviewAsPlannedManeuver()
    {
        lines?.CopyPreviewToPlannedManeuver();
    }

    public void ClearPlannedManeuver()
    {
        plannedManeuverLine?.Clear();
    }

    public void QuickPreviewOnceLong(
        Vector3 startPos,
        Vector3 startVel,
        float bodyMass,
        int steps = 8000,
        float dt = 2f,
        bool singleOrbit = true,
        bool smoothClosedLoop = false)
    {
        EnsurePreviewLinesVisible();
        previewModule?.QuickPreviewOnceLong(
            startPos,
            startVel,
            bodyMass,
            steps,
            dt,
            singleOrbit && clipToSingleOrbit,
            smoothClosedLoop
        );
    }

    private void EnsurePreviewLinesVisible()
    {
        if (lines == null)
            return;

        bool visible = IsManeuverOrbitRuntimeVisible();
        previewLine?.SetVisibility(visible);
        previewApogeeLine?.SetVisibility(visible);
        previewPerigeeLine?.SetVisibility(visible);
    }

    public bool HasFreshPredictionFor(NBody body)
    {
        if (body == null) return false;
        if (predictionRunner.IsComputing) return false;
        if (orbitIsDirty) return false;
        if (latestPredictionBody != body) return false;
        if (latestPrediction == null || latestPrediction.Count < 2) return false;

        Vector3 first = latestPrediction[0];
        float distanceSquared = (first - body.transform.position).sqrMagnitude;
        return distanceSquared <= 25f;
    }

    private void Update()
    {
        UpdateDirtyDebounce();
        PumpPredictionResults();

        if (trackedBody == null)
        {
            ClearWhenNoTrackedBody();
            return;
        }

        UpdateTrackedBodyFrameState();
        UpdateBurnTrace();
        UpdateDeltaVUi();

        bool cameraOnTrackedBody = IsCameraOnTrackedBody();
        UpdateTrackedPredictionOwnership(cameraOnTrackedBody);
        TryScheduleTrackedPrediction(cameraOnTrackedBody);

        RefreshOrbitUIIfNeeded();
    }

    private void LateUpdate()
    {
        UpdateRendezvousOrbit();
        if (trackedBody == null)
            return;

        // The queue draws each remaining transfer from its next burn. Redrawing
        // from "now" would duplicate the live orbit before and after thrust.
        ApplyEffectiveLineVisibility();
        DrawOriginLine();
    }

    private readonly Vector3[] interceptPoints = new Vector3[513];

    public void ShowRendezvousPlan(TrajectoryMatchedPredictor.EncounterTimeline timeline, double start, double end)
    {
        if (timeline == null || end <= start) { ClearPlannedManeuver(); return; }
        var points = interceptPoints;
        for (int i = 0; i < points.Length; i++)
        {
            if (!timeline.TrySample(start + (end - start) * i / (points.Length - 1), out var sample))
            { ClearPlannedManeuver(); return; }
            points[i] = sample.A.ToVector3();
        }
        plannedManeuverLine?.UpdateLine(points);
        plannedManeuverLine?.SetVisibility(true);
    }

    private NBody rendezvousOrbitBody;
    private ProceduralLineRenderer rendezvousOrbitLine;
    private bool showRendezvousOrbit;
    private Color rendezvousOrbitColor;
    private float nextRendezvousOrbitUpdate;
    public string RendezvousOrbitStatus { get; private set; } = "";

    public void SetRendezvousOrbit(NBody target, bool visible, Color color)
    {
        bool changed = rendezvousOrbitBody != target || showRendezvousOrbit != visible;
        if (rendezvousOrbitBody != target)
        {
            rendezvousOrbitLine?.Clear();
            RendezvousOrbitStatus = "";
        }
        rendezvousOrbitBody = target;
        showRendezvousOrbit = visible;
        if (changed) nextRendezvousOrbitUpdate = 0f;
        if (rendezvousOrbitColor != color)
        {
            rendezvousOrbitColor = color;
            rendezvousOrbitLine?.SetLineColor("#" + ColorUtility.ToHtmlStringRGB(color));
        }
        if (target == null || !visible) rendezvousOrbitLine?.SetVisibility(false);
    }

    private void UpdateRendezvousOrbit()
    {
        NBody central = bodyService != null ? bodyService.CentralBody : null;
        bool visible = showRendezvousOrbit && rendezvousOrbitBody != null &&
            rendezvousOrbitBody.isActiveAndEnabled && central != null &&
            cameraController != null && cameraController.Mode != CameraMode.Free;
        if (!visible)
        {
            rendezvousOrbitLine?.SetVisibility(false);
            return;
        }
        if (Time.unscaledTime >= nextRendezvousOrbitUpdate)
        {
            nextRendezvousOrbitUpdate = Time.unscaledTime + (rendezvousOrbitBody.isThrusting ? 0.5f : 2f);
            // Geometric context only: no extra native integrations, jobs, or timed predictions.
            bool sampled = TrajectoryConicSampler.TrySampleBoundOrbit(
                rendezvousOrbitBody.state.position, rendezvousOrbitBody.state.velocity - central.state.velocity,
                central.state.position, central.TotalMassKilograms, 384, out Vector3[] points);
            if (!sampled)
            {
                rendezvousOrbitLine?.Clear();
                RendezvousOrbitStatus = "Target orbit unavailable: a valid bound orbit is required.";
            }
            else
            {
                if (rendezvousOrbitLine == null)
                {
                    var go = new GameObject("RendezvousTargetOrbit");
                    go.layer = gameObject.layer;
                    go.transform.SetParent(transform, false);
                    rendezvousOrbitLine = go.AddComponent<ProceduralLineRenderer>();
                    rendezvousOrbitLine.SetScreenSpaceLineWidth(2.25f);
                    rendezvousOrbitLine.SetLineColor("#" + ColorUtility.ToHtmlStringRGB(rendezvousOrbitColor));
                }
                var clipper = new TrajectoryCentralBodyCache(central);
                Vector3[] clipped = clipper.ClipTrajectorySphere(points);
                rendezvousOrbitLine.UpdateLine(clipped, smoothClosedLoop: clipped.Length == points.Length);
                RendezvousOrbitStatus = "Target orbit: current two-body geometry, not a timed rendezvous prediction.";
            }
        }
        rendezvousOrbitLine?.SetVisibility(rendezvousOrbitLine.HasPoints);
    }

    private void UpdateDirtyDebounce()
    {
        if (orbitIsDirty && dirtyDebounceCounter == 0)
            dirtyDebounceCounter = dirtyDebounceFrames;
        else if (dirtyDebounceCounter > 0)
            dirtyDebounceCounter--;
    }

    private void MarkOrbitDirty()
    {
        orbitIsDirty = true;
        dirtyDebounceCounter = dirtyDebounceFrames;
    }

    private void ResetTrackedBodyRuntimeState()
    {
        isThrusting = false;
        wasThrusting = false;
        nodeFinished = false;
        ballisticOrbitDisplayPreferred = false;
        savedOriginalOrbit = false;
        fullPassRequested = false;
        trackedPredictionOwnershipActive = false;
        dragRefreshPolicy.Reset();
    }

    private void ResetRenderedTrajectoryState()
    {
        burnTrace?.Reset();
        previewModule?.Reset();
        ResetContinuousRefreshState();
        ClearLatestPrediction();
        dragRefreshPolicy.Reset();
    }

    private void ClearLatestPrediction()
    {
        ShowingKeplerOrbit = false;
        latestPrediction.Clear();
        latestPredictionBody = null;
        latestPredictionStartTime = 0f;
        latestPredictionDeltaTime = 0f;
    }

    private void HideTrackedOrbitUi()
    {
        ui?.SetApogeePerigeePanelVisible(false);
        SetPreManeuverButtonVisible(false);
    }

    private void ClearWhenNoTrackedBody()
    {
        InvalidatePredictionWork();

        if (IsManualVelocityPlacementActive())
        {
            HideTrackedOrbitUi();
            return;
        }

        ClearAllLines();
        HideTrackedOrbitUi();
    }

    private void TryScheduleTrackedPrediction(bool cameraOnTrackedBody)
    {
        if (IsIdealConstellationOverlayOwningTrackedOrbit())
        {
            orbitIsDirty = false;
            fullPassRequested = false;
            dirtyDebounceCounter = 0;
            return;
        }

        if (fullPassRequested &&
            !isThrusting &&
            cameraOnTrackedBody &&
            !dragRefreshPolicy.LongDragPassageRefreshActive)
        {
            if (!predictionRunner.IsComputing && Time.unscaledTime >= earliestFinalPassTime)
                TryStartFinalLongPass(trackedBody);

            // Do not let the dirty realtime path launch a shorter trajectory
            // during the brief settle delay before this authoritative pass.
            return;
        }

        bool dirtyReady = IsDirtyPredictionReady();
        if (cameraOnTrackedBody && (isThrusting || dirtyReady) && !predictionRunner.IsComputing)
            TryStartRealtimePrediction(trackedBody, continuous: false);
        else if (cameraOnTrackedBody && ShouldContinuouslyRefreshPrediction(trackedBody))
            TryStartRealtimePrediction(trackedBody, continuous: true);
    }

    private void ApplyEffectiveLineVisibility()
    {
        if (lines == null || trackedBody == null)
            return;

        if (ctx?.UIRoot?.HideCurrentOrbit == true || (bodyRuntimeCoordinator != null && bodyRuntimeCoordinator.IsImpactHeld(trackedBody)))
        {
            lines.ApplyEffectiveVisibility(false, false, false, false, false);
            return;
        }

        if (IsIdealConstellationOverlayOwningTrackedOrbit())
        {
            lines.ApplyEffectiveVisibility(
                false,
                IsManeuverOrbitRuntimeVisible(),
                showPredictionUser,
                false,
                false
            );
            return;
        }

        lines.ApplyEffectiveVisibility(
            IsTrackedOrbitRuntimeVisible(),
            IsManeuverOrbitRuntimeVisible(),
            showPredictionUser,
            showOriginUser,
            showApogeePerigeeUser
        );
    }

    private bool IsTrackedOrbitRuntimeVisible()
    {
        return !IsIdealConstellationOverlayOwningTrackedOrbit() &&
               CameraVisibilityPolicy.IsTrackedOrbitVisible(cameraController, mainCamera, trackedBody, lineDisableDistance);
    }

    /// <summary>Shared close-up cutoff for tracked trajectories and constellation paths.</summary>
    public bool IsOutsideCloseUpView(NBody body)
        => CameraVisibilityPolicy.IsOutsideCloseUp(mainCamera, body, lineDisableDistance);

    private bool IsManeuverOrbitRuntimeVisible()
    {
        if (IsManualVelocityPlacementActive())
        {
            GameObject pendingBody = GetPendingManualPlacementBody();
            if (mainCamera == null || pendingBody == null)
                return true;

            return CameraVisibilityPolicy.IsOutsideCloseUp(mainCamera, pendingBody.transform.position, lineDisableDistance);
        }

        if (!IsCameraOnTrackedBody() || mainCamera == null || trackedBody == null)
            return true;

        return IsOutsideCloseUpView(trackedBody);
    }

    private bool IsIdealConstellationOverlayOwningTrackedOrbit()
    {
        return trackedBody != null &&
               ctx?.ConstellationRegistry != null &&
               ctx.ConstellationRegistry.IsConstellationMember(trackedBody) &&
               !ctx.ConstellationRegistry.HasDepartedIdeal(trackedBody);
    }

    private void UpdateTrackedBodyFrameState()
    {
        RefreshCentralBodyCache(force: false);
        UpdateThrustState();
        UpdateDragRefreshPolicy();
    }

    private void UpdateBurnTrace()
    {
        burnTrace?.Update(
            thrusting: isThrusting,
            bodyTransform: trackedBody.transform,
            unscaledTime: Time.unscaledTime
        );
    }

    private void UpdateDeltaVUi()
    {
        double deltaV = trackedBody != null ? trackedBody.DeliveredDeltaVMetersPerSecond : 0.0;
        ui?.UpdateDeltaV(deltaV);
    }

    private void RefreshCentralBodyCache(bool force)
    {
        NBody currentCentralBody = bodyService != null ? bodyService.CentralBody : null;

        if (!force && centralBodyCache != null && centralBodyCache.CentralBody == currentCentralBody)
            return;

        if (centralBodyCache == null)
            centralBodyCache = new TrajectoryCentralBodyCache(currentCentralBody);
        else
            centralBodyCache.Refresh(currentCentralBody);
    }

    private void UpdateThrustState()
    {
        if (!thrustController)
            return;

        bool nowThrusting = thrustController.IsThrusting;

        if (nowThrusting && !savedOriginalOrbit)
        {
            ballisticOrbitDisplayPreferred = false;
            CapturePreManeuverFromLatest();
            savedOriginalOrbit = true;
        }
        else if (!nowThrusting)
        {
            savedOriginalOrbit = false;
        }

        isThrusting = nowThrusting;

        if ((wasThrusting || nodeFinished) && !isThrusting)
            HandleThrustStopped();

        wasThrusting = isThrusting;
    }

    // Physics can execute an entire short node between two rendered frames.
    public void NotifyNodeFinished(NBody body)
    {
        if (body == trackedBody)
            nodeFinished = true;
    }

    private void HandleThrustStopped()
    {
        // Only retain a completed trace alongside its removable reference orbit.
        if (!HasPreManeuverSnapshot)
            ClearBurnTrace();

        InvalidatePredictionWork();
        ResetContinuousRefreshState();

        // Start the visible orbit at the actual post-burn state while the full pass runs.
        ballisticOrbitDisplayPreferred = RenderBallisticOrbit();

        RequestFullOrbitPass();
        MarkOrbitDirty();
        nodeFinished = false;
    }

    private bool RenderBallisticOrbit()
    {
        if (trackedBody == null || bodyService == null || bodyService.CentralBody == null)
            return false;

        if (!TrajectoryConicSampler.TrySampleBoundOrbit(
                trackedBody.state.position,
                trackedBody.state.velocity - bodyService.CentralBody.state.velocity,
                bodyService.CentralBody.state.position,
                bodyService.CentralBody.TotalMassKilograms,
                1024,
                out Vector3[] orbit))
        {
            return false;
        }

        predictionLine?.UpdateLine(orbit, smoothClosedLoop: true);
        return true;
    }

    private void UpdateDragRefreshPolicy()
    {
        TrajectoryDragRefreshTransition transition = dragRefreshPolicy.Update(
            trackedBody,
            bodyService,
            isThrusting
        );

        if (transition == TrajectoryDragRefreshTransition.None)
            return;

        if (transition == TrajectoryDragRefreshTransition.EnteredDragPassage)
        {
            forceFastSwitchPreview = false;
            fullPassRequested = false;
            MarkOrbitDirty();
            return;
        }

        ResetContinuousRefreshState();
        RequestFullOrbitPass();
        MarkOrbitDirty();
    }

    private bool IsCameraOnTrackedBody()
        => CameraVisibilityPolicy.IsSelectedBody(cameraController, trackedBody);

    private bool IsManualVelocityPlacementActive()
    {
        return ctx?.PendingVelocityPlacementController != null &&
               ctx.PendingVelocityPlacementController.IsManualVelocityPlacementActive;
    }

    private GameObject GetPendingManualPlacementBody()
    {
        return ctx?.PendingVelocityPlacementController != null
            ? ctx.PendingVelocityPlacementController.planet
            : null;
    }

    private void UpdateTrackedPredictionOwnership(bool cameraOnTrackedBody)
    {
        if (trackedBody == null)
        {
            trackedPredictionOwnershipActive = false;
            return;
        }

        if (trackedPredictionOwnershipActive == cameraOnTrackedBody)
            return;

        trackedPredictionOwnershipActive = cameraOnTrackedBody;

        if (!cameraOnTrackedBody)
        {
            ExitTrackedPredictionOwnership();
            return;
        }

        EnterTrackedPredictionOwnership();
    }

    private void ExitTrackedPredictionOwnership()
    {
        // Trajectory rendering is owned by the active tracked-camera view.
        // If we leave that view, discard in-flight tracked predictions and
        // refresh state so stale results do not apply later.
        InvalidatePredictionWork();
        ResetContinuousRefreshState();
        ClearPreManeuverOrbit();
        SetPreManeuverButtonVisible(false);
    }

    private void EnterTrackedPredictionOwnership()
    {
        forceFastSwitchPreview = true;
        RequestFullOrbitPass();
        MarkOrbitDirty();
    }

    private void TryStartRealtimePrediction(NBody body, bool continuous)
    {
        if (predictionRunner.IsComputing || body == null)
            return;

        if (!TrajectoryPredictionPlanner.TryBuildRealtimeRequest(
                body,
                bodyService,
                bodyRuntimeCoordinator,
                predictionDeltaTime,
                isThrusting,
                ctx?.TimeController != null ? ctx.TimeController.ActiveTimeScale : Time.timeScale,
                out TrajectoryPredictionRequest request))
        {
            return;
        }

        request = dragRefreshPolicy.ResolveRequest(body, trackedBody, request);
        StartPrediction(body, continuous ? PrepareContinuousRequest(request) : PrepareRealtimeRequest(request));
    }

    private void TryStartFinalLongPass(NBody body)
    {
        if (predictionRunner.IsComputing || body == null)
            return;

        if (!TrajectoryPredictionPlanner.TryBuildFinalPassRequest(
                body,
                bodyService,
                bodyRuntimeCoordinator,
                predictionDeltaTime,
                out TrajectoryPredictionRequest request))
        {
            return;
        }

        request = dragRefreshPolicy.ResolveRequest(body, trackedBody, request);
        if (request.Backend == TrajectoryPredictionBackend.NativeMatched)
        {
            predictionState.ScheduleNextHighQualityPass(Time.unscaledTime, continuousHighQualityInterval);
            request = request.WithMaxOutputPoints(Mathf.Max(request.MaxOutputPoints, continuousHighQualityMaxOutputPoints));
        }

        StartPrediction(body, request);
        fullPassRequested = false;
    }

    private TrajectoryPredictionRequest PrepareRealtimeRequest(TrajectoryPredictionRequest request)
    {
        if (forceFastSwitchPreview && !dragRefreshPolicy.LongDragPassageRefreshActive)
        {
            forceFastSwitchPreview = false;

            if (request.Backend == TrajectoryPredictionBackend.NativeMatched)
                request = request.WithBackend(TrajectoryPredictionBackend.GpuGravity);
        }

        if (request.Backend != TrajectoryPredictionBackend.NativeMatched)
            return request;

        int maxPoints = Mathf.Clamp(
            continuousCoarseMaxOutputPoints,
            32,
            Mathf.Max(32, continuousHighQualityMaxOutputPoints)
        );

        return request.WithMaxOutputPoints(maxPoints);
    }

    private TrajectoryPredictionRequest PrepareContinuousRequest(TrajectoryPredictionRequest request)
    {
        if (request.Backend != TrajectoryPredictionBackend.NativeMatched)
            return request;

        bool useHighQualityPass = predictionState.IsHighQualityPassDue(Time.unscaledTime);
        int maxPoints = useHighQualityPass
            ? Mathf.Max(continuousHighQualityMaxOutputPoints, continuousCoarseMaxOutputPoints)
            : continuousCoarseMaxOutputPoints;

        if (useHighQualityPass)
            predictionState.ScheduleNextHighQualityPass(Time.unscaledTime, continuousHighQualityInterval);

        return request.WithMaxOutputPoints(maxPoints);
    }

    private Vector3 predictionOrigin;

    private void StartPrediction(NBody body, TrajectoryPredictionRequest request)
    {
        if (TryDisplayKeplerOrbit(body, request)) return;
        predictionSteps = request.Steps;
        predictionOrigin = body.state.position.ToVector3();
        predictionRunner.Begin(body, bodyService, request, () => this && gameObject);
    }

    private bool TryDisplayKeplerOrbit(NBody body, TrajectoryPredictionRequest request)
    {
        if (body.J2Scale != 0 || !useKeplerDisplay || !clipToSingleOrbit || isThrusting || body.isThrusting ||
            body.state.force.sqrMagnitude > 0 || request.Backend != TrajectoryPredictionBackend.GpuGravity ||
            request.RequiresContinuousRefresh || ctx?.ManeuverNodeManager?.HasRendezvousPlan == true ||
            bodyService == null || bodyService.CentralBody == null || body != trackedBody)
            return false;

        var central = bodyService.CentralBody;
        // Respect the same extra attractors as the numerical prediction.
        foreach (var other in bodyService.Bodies)
            if (other != null && other != body && other != central &&
                (other.isCentralBody || other.name == "Moon")) return false;

        double radius = Math.Max(central.radius, centralBodyCache?.RadiusWorld ?? 0f);
        if (body.EffectiveDrag > 0)
            radius += PhysicsConstants.AtmosphericDragCutoffAltitudeKm / SimulationUnits.KilometersPerUnit;
        if (!TrajectoryConicSampler.TrySampleBoundOrbit(body.state.position,
            body.state.velocity - central.state.velocity, central.state.position,
            central.TotalMassKilograms, 512, out var orbit, radius)) return false;

        predictionSteps = 0;
        ShowingKeplerOrbit = true;
        ReplaceLatestPrediction(orbit);
        latestPredictionBody = body;
        latestPredictionStartTime = request.Epoch;
        latestPredictionDeltaTime = 0f; // Nonuniform geometry, never a timed snapshot.
        predictionLine?.UpdateLine(orbit, smoothClosedLoop: true);
        CachePredictionSourceState(body, request);
        ballisticOrbitDisplayPreferred = false;
        orbitIsDirty = false;
        return true;
    }

    private void InvalidatePredictionWork()
    {
        predictionRunner.Invalidate();
        forceFastSwitchPreview = false;
    }

    private void ApplyPredictionResult(
        NBody body,
        Vector3[] resultArray,
        TrajectoryPredictionRequest request,
        float sampleDeltaTime)
    {
        if (trackedBody != body)
            return;

        ShowingKeplerOrbit = false;
        ReplaceLatestPrediction(resultArray);
        latestPredictionBody = body;

        // Native samples are post-step. Preserve the original epoch for refresh decisions.
        latestPredictionStartTime = request.Epoch +
            (request.Backend == TrajectoryPredictionBackend.NativeMatched ? sampleDeltaTime : 0f);
        latestPredictionDeltaTime = sampleDeltaTime;

        Vector3[] rawPoints = resultArray ?? Array.Empty<Vector3>();
        // Native samples start after step one. Include the launch state for display only.
        if (body.J2Scale != 0 && request.Backend == TrajectoryPredictionBackend.NativeMatched && rawPoints.Length > 0)
        {
            var display = new Vector3[rawPoints.Length + 1];
            display[0] = predictionOrigin;
            Array.Copy(rawPoints, 0, display, 1, rawPoints.Length);
            rawPoints = display;
        }
        Vector3[] clippedPoints = ClipTrackedPrediction(rawPoints);

        // Keep the immediate post-burn ellipse if the capped numerical
        // result has not made a complete revolution yet. A completed numerical
        // path still wins, preserving the predictor's drag/third-body model.
        bool numericalPathClosed = clippedPoints.Length < rawPoints.Length;
        if (ballisticOrbitDisplayPreferred && !numericalPathClosed)
            RenderBallisticOrbit();
        else
        {
            predictionLine?.UpdateLine(clippedPoints, smoothClosedLoop: true);
            if (numericalPathClosed)
                ballisticOrbitDisplayPreferred = false;
        }

        CachePredictionSourceState(body, request);
        orbitIsDirty = false;
    }

    private void RefreshOrbitUIIfNeeded()
    {
        if (Time.unscaledTime < uiNextTick)
            return;

        OrbitalParameters orbitalParameters = OrbitalCalculations.TryParams(trackedBody, bodyService);

        if (orbitalParameters.isValid)
            ShowApogeePerigeeLines(orbitalParameters);
        else
            lines?.ClearApsides();

        uiNextTick = Time.unscaledTime + UiIntervalSeconds;
    }

    private void DrawOriginLine()
    {
        if (trackedBody == null || lines == null || centralBodyCache == null || !centralBodyCache.IsReady)
            return;

        lines.DrawOrigin(trackedBody.RenderPosition, centralBodyCache.CenterPosition);
    }

    private void CapturePreManeuverFromLatest()
    {
        if (latestPrediction != null && latestPrediction.Count > 1)
        {
            preManeuverSnapshot = new List<Vector3>(latestPrediction);

            var snapshot = preManeuverSnapshot.ToArray();
            preManeuverLine?.UpdateLine(ShowingKeplerOrbit ? snapshot : ClipTrackedPrediction(snapshot), true);
        }
        else
        {
            ClearPreManeuverSnapshot();
        }

        SetPreManeuverButtonVisible(HasPreManeuverSnapshot);
    }

    private bool HasPreManeuverSnapshot => preManeuverSnapshot != null;

    private void ClearPreManeuverSnapshot()
    {
        preManeuverSnapshot = null;
        preManeuverLine?.Clear();
    }

    private void SetPreManeuverButtonVisible(bool visible)
    {
        ui?.SetRemovePreManeuverButtonVisible(visible);
    }

    private void OnClearPreManeuverClicked()
    {
        ClearReferenceOrbit();
        if (!isThrusting)
            ClearBurnTrace();
        SetPreManeuverButtonVisible(false);
    }

    private Vector3[] ClipTrajectorySphere(Vector3[] points)
    {
        if (centralBodyCache == null)
            return points;

        return centralBodyCache.ClipTrajectorySphere(points);
    }

    private Vector3[] ClipTrackedPrediction(Vector3[] points)
    {
        // The live orbit and pre-burn snapshot describe unpowered flight.
        // Only ShowRendezvousPlan ends at the predicted intercept time.
        points = ClipTrajectorySphere(points);

        if (clipToSingleOrbit && centralBodyCache != null)
            points = centralBodyCache.ClipToSingleOrbit(points, fullTurnEpsilon,
                closeLoop: trackedBody == null || trackedBody.J2Scale == 0);

        return points;
    }

    private Vector3[] ClipPreviewToSingleOrbit(Vector3[] points)
    {
        if (centralBodyCache == null || !clipToSingleOrbit)
            return points;

        return centralBodyCache.ClipToSingleOrbit(points, fullTurnEpsilon);
    }

    // Only update the display copy. Guidance still uses the osculating elements.
    internal static bool ResolveDisplayApsides(NBody body, NBody earth, ref OrbitalParameters orbit)
    {
        if (orbit.orbitalPeriod <= 0 || orbit.apogeeRadius < 0) return true;
        bool resolved = orbit.eccentricity > OrbitalCalculations.SmallEccentricity &&
            orbit.apogeeRadius - orbit.perigeeRadius >= NearCircularUnitsThreshold;
        if (!body || !earth || body.J2Scale == 0 || orbit.semiMajorAxis <= 0) return resolved;

        double scale = body.J2Scale / ((double)orbit.semiMajorAxis * orbit.semiMajorAxis);
        if (orbit.eccentricity > 2.5 * scale) return resolved;

        // J2 can produce multiple high and low points in a revolution. Bracket
        // radial velocity zeros on the same coast used for altitude telemetry.
        double3 r = body.state.position - earth.state.position;
        double3 v = body.state.velocity - earth.state.velocity;
        var path = new CoastPath(r, v, body);
        double mu = PhysicsConstants.GDouble * earth.TotalMassKilograms;
        double min = math.length(r), max = min, radial = math.dot(r, v);
        double lowTime = -1, highTime = -1;
        double3 lowPoint = default, highPoint = default;
        const int samples = 128;
        double step = (double)orbit.orbitalPeriod / samples;
        for (int i = 1; i <= samples; i++)
        {
            var start = path;
            if (!path.At(mu, i * step, out var point, out var speed)) return false;
            double radius = math.length(point);
            if (Wgs84.Inside(point, earth.radius)) return false;
            min = Math.Min(min, radius);
            max = Math.Max(max, radius);
            double next = math.dot(point, speed);
            bool rising = next > 0;
            if ((radial <= 0 && rising) || (radial >= 0 && next < 0))
            {
                double left = (i - 1) * step, right = i * step;
                // Refine a copy so the forward sampling path stays untouched.
                while (right - left > .005)
                {
                    double mid = (left + right) * .5;
                    var probe = start;
                    if (!probe.At(mu, mid, out var p, out var velocity)) return false;
                    if ((math.dot(p, velocity) > 0) == rising) right = mid;
                    else left = mid;
                }
                double time = (left + right) * .5;
                if (!start.At(mu, time, out var turn)) return false;
                if (rising && (lowTime < 0 || math.lengthsq(turn) < math.lengthsq(lowPoint)))
                {
                    lowPoint = turn;
                    lowTime = time;
                }
                if (!rising && (highTime < 0 || math.lengthsq(turn) > math.lengthsq(highPoint)))
                {
                    highPoint = turn;
                    highTime = time;
                }
            }
            radial = next;
        }
        orbit.perigeeRadius = (float)min;
        orbit.apogeeRadius = (float)max;
        if (lowTime < 0 || highTime < 0 ||
            math.length(highPoint) - math.length(lowPoint) < NearCircularUnitsThreshold) return false;

        orbit.perigeeRadius = (float)math.length(lowPoint);
        orbit.apogeeRadius = (float)math.length(highPoint);
        orbit.perigeePosition = (earth.state.position + lowPoint).ToVector3();
        orbit.apogeePosition = (earth.state.position + highPoint).ToVector3();
        orbit.timeToPerigee = (float)lowTime;
        orbit.timeToApogee = (float)highTime;
        return true;
    }

    private void ShowApogeePerigeeLines(OrbitalParameters orbitalParameters)
    {
        if (lines == null)
            return;

        bool showDirection = ResolveDisplayApsides(trackedBody, bodyService?.CentralBody, ref orbitalParameters);
        float low = orbitalParameters.perigeeRadius, high = orbitalParameters.apogeeRadius;

        Vector3 center = centralBodyCache != null && centralBodyCache.IsReady
            ? centralBodyCache.CenterPosition
            : Vector3.zero;

        lines.DrawApsides(
            orbitalParameters.apogeePosition,
            orbitalParameters.perigeePosition,
            center,
            showDirection
        );

        if (ui != null)
        {
            float apogeeKm = (high - (float)PhysicsConstants.EarthRadiusUnits) * SimulationUnits.KilometersPerUnit;
            float perigeeKm = (low - (float)PhysicsConstants.EarthRadiusUnits) * SimulationUnits.KilometersPerUnit;

            ui?.UpdateOrbitUI(
                apogeeKm,
                perigeeKm,
                orbitalParameters.semiMajorAxis,
                orbitalParameters.eccentricity,
                orbitalParameters.orbitalPeriod,
                orbitalParameters.inclination,
                orbitalParameters.RAAN,
                orbitalParameters.meanAnomaly,
                orbitalParameters.timeToPerigee,
                orbitalParameters.timeToApogee,
                showDirection
            );
        }
    }

    private void HandleTrackedBodyChanged(NBody newBody)
    {
        SetTrackedBody(newBody);
    }

    private bool IsDirtyPredictionReady()
    {
        return orbitIsDirty && dirtyDebounceCounter == 0;
    }

    private bool ShouldContinuouslyRefreshPrediction(NBody body)
    {
        if (!enableContinuousRefresh || body == null || predictionRunner.IsComputing)
            return false;

        if (body.J2Scale == 0 && dragRefreshPolicy.ShouldSuppressContinuousRefresh(body, trackedBody))
            return false;

        float simulationTime = bodyRuntimeCoordinator != null ? bodyRuntimeCoordinator.simulationTime : 0f;
        return predictionState.ShouldContinuouslyRefresh(
            body,
            latestPredictionBody,
            latestPrediction,
            Time.unscaledTime,
            simulationTime,
            minimumContinuousRefreshInterval,
            continuousPositionDriftThreshold,
            continuousVelocityDriftThreshold
        );
    }

    private void CachePredictionSourceState(NBody body, TrajectoryPredictionRequest request)
    {
        predictionState.CacheSourceState(body, request, Time.unscaledTime, minimumContinuousRefreshInterval);
    }

    private void ResetContinuousRefreshState()
    {
        predictionState.Reset();
    }

    private void PumpPredictionResults()
    {
        predictionRunner.PumpCompletedWork();
        if (!predictionRunner.TryTakeCompletedResult(out TrajectoryPredictionResult result))
            return;

        ApplyPredictionResult(result.Body, result.Points, result.Request, result.SampleDeltaTime);
    }

    private void ReplaceLatestPrediction(Vector3[] resultArray)
    {
        latestPrediction.Clear();

        if (resultArray == null || resultArray.Length == 0)
            return;

        latestPrediction.AddRange(resultArray);
    }

}
