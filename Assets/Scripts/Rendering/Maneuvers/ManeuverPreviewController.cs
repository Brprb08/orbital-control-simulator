using UnityEngine;

public class ManeuverPreviewController : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private OrbitPreviewUI orbitPreviewUI;

    [Header("Preview Performance")]
    [SerializeField] private float previewRebuildDelay = 0.08f;
    [SerializeField] private float fastPreviewMinInterval = 0.15f;
    [SerializeField] private int fastPreviewSteps = 768;
    [SerializeField] private float fastPreviewDt = 6f;
    [SerializeField] private bool autoFitFinalPreviewToOrbit = true;
    [SerializeField] private int finalPreviewSteps = 6000;
    [SerializeField] private bool useFastPreviewWhileInteracting = true;
    [SerializeField, Min(1)] private int maxExactCoastSteps = 5000;
    [SerializeField, Min(1)] private int maxFinalizedExactNativeCoastSteps = 5000;
    [SerializeField, Min(60f)] private float maxFinalizedAnalyticCoastSeconds = 172800f;

    private BodyService bodyService;
    private BodyRuntimeCoordinator bodyRuntimeCoordinator;
    private TrajectoryRenderer trajectoryRenderer;
    private GroundUplinks uplinks;
    // Null in direct control. Zero is a valid station revision.
    private int? UploadRevision => uplinks?.Required == true ? uplinks.StationRevision : null;
    private int? lastUploadRevision;
    private double lastDraftEpoch, nextTurnRefresh;
    internal string UploadHint { get; private set; }

    private bool previewDirty;
    private float previewDirtyUntil;
    private ManeuverNode pendingPreviewNode;
    private float nextFastPreviewTime;
    private bool pendingRenderLine = true;

    private OrbitalParameters previewOrbitParams = new OrbitalParameters(false);
    public OrbitalParameters PreviewOrbitParams => previewOrbitParams;
    // Subscribers can distinguish a settled cutoff from the temporary sampled
    // state shown while dragging, without repeating the finite burn prediction.
    internal ManeuverNode SettledPreview => previewDirty ? null : pendingPreviewNode;
    internal int PredictionRevision { get; private set; }
    public event System.Action<bool> AccuratePreviewLimitExceededChanged;

    private readonly ManeuverBurnPredictor burnPredictor = new();

    internal void Initialize(
        BodyService bodyService,
        BodyRuntimeCoordinator bodyRuntimeCoordinator,
        TrajectoryRenderer trajectoryRenderer, GroundUplinks uplinks = null)
    {
        this.bodyService = bodyService;
        this.bodyRuntimeCoordinator = bodyRuntimeCoordinator;
        this.trajectoryRenderer = trajectoryRenderer;
        this.uplinks = uplinks;
    }

    internal void LateUpdate()
    {
        // A station edit or control mode switch can change the available
        // pointing time even while the simulation clock is paused.
        if (!previewDirty && pendingPreviewNode is { isFinalized: false } draft && draft.targetBody &&
            lastUploadRevision != UploadRevision)
            RebuildPreviewNow(draft, false, pendingRenderLine);

        if (pendingPreviewNode != null && !pendingPreviewNode.isFinalized && orbitPreviewUI != null && bodyRuntimeCoordinator != null)
        {
            double now = bodyRuntimeCoordinator.SimulationTimeSeconds;
            var node = pendingPreviewNode;
            double left = ManeuverNodeTiming.IgnitionTime(node, bodyService, now) - now;
            orbitPreviewUI.UpdateCountdown(left);
            // A draft is not onboard. While the clock runs, its available
            // turn shrinks even if the player never touches a slider.
            if (!previewDirty && !node.hasPredictionSeed && node.targetBody && now != lastDraftEpoch &&
                Time.unscaledTimeAsDouble >= nextTurnRefresh)
            {
                nextTurnRefresh = Time.unscaledTimeAsDouble + .2;
                if (node.ignitionErrorDegrees > 0 || left < ScheduledBurn.Lead(node.targetBody.GetComponent<AttitudeController>()) ||
                    uplinks?.Required == true && left < 120)
                    RebuildPreviewNow(node, false, pendingRenderLine);
            }
        }

        if (previewDirty && Time.unscaledTime >= previewDirtyUntil)
        {
            previewDirty = false;

            if (pendingPreviewNode != null)
                RebuildPreviewNow(
                    pendingPreviewNode,
                    interactionActive: false,
                    renderLine: pendingRenderLine
                );
        }
    }

    public void RequestPreview(ManeuverNode node, bool interactionActive)
    {
        RequestRebuild(node, interactionActive, renderLine: true, immediate: false);
    }

    internal void RestoreScheduledPreview(ManeuverNode node)
    {
        RequestRebuild(node, interactionActive: false, renderLine: true, immediate: true);
        trajectoryRenderer?.CommitPreviewAsPlannedManeuver();
        trajectoryRenderer?.ClearPreview();
    }

    public void RequestReadoutRefresh(ManeuverNode node, bool immediate = false)
    {
        RequestRebuild(node, interactionActive: false, renderLine: false, immediate: immediate);
    }

    private void RequestRebuild(ManeuverNode node, bool interactionActive, bool renderLine, bool immediate)
    {
        if (node == null)
            return;

        pendingPreviewNode = node;
        pendingRenderLine = renderLine;

        float now = Time.unscaledTime;

        if (immediate)
        {
            previewDirty = false;
            RebuildPreviewNow(node, interactionActive, renderLine);
            return;
        }

        if (interactionActive && useFastPreviewWhileInteracting)
        {
            if (now >= nextFastPreviewTime)
            {
                RebuildPreviewNow(node, interactionActive: true, renderLine: true);
                nextFastPreviewTime = now + fastPreviewMinInterval;
            }

            previewDirty = true;
            previewDirtyUntil = now + previewRebuildDelay;
            return;
        }

        previewDirty = true;
        previewDirtyUntil = now + previewRebuildDelay;
    }

    public void Clear()
    {
        previewDirty = false;
        pendingPreviewNode = null;
        UploadHint = null;
        lastUploadRevision = null;
        nextFastPreviewTime = 0f;
        pendingRenderLine = true;
        previewOrbitParams = new OrbitalParameters(false);
        SetAccuratePreviewLimitExceeded(false);
        orbitPreviewUI?.Clear();
    }

    private void RebuildPreviewNow(ManeuverNode node, bool interactionActive, bool renderLine)
    {
        lastUploadRevision = UploadRevision;
        UploadHint = null;
        if (trajectoryRenderer == null || node == null)
            return;
        if (node.targetBody == null)
            return;
        if (bodyService == null || bodyService.CentralBody == null)
            return;
        if (bodyRuntimeCoordinator == null)
            return;

        var body = node.targetBody;
        var central = bodyService.CentralBody;

        float scheduleDt = BodyRuntimeCoordinator.BaseSimulationStep;
        double currentTime = node.hasPredictionSeed
            ? node.predictionSeedTime : bodyRuntimeCoordinator.SimulationTimeSeconds;
        double previewBurnTime = ManeuverNodeTiming.IgnitionTime(node, bodyService, bodyRuntimeCoordinator.SimulationTimeSeconds);
        PreviewCoastMode coastMode = ResolvePreviewCoastMode(
            node,
            previewBurnTime,
            currentTime,
            scheduleDt,
            interactionActive
        );
        bool useSampledBurnStart = coastMode == PreviewCoastMode.Sampled;
        double scheduleBurnTime = useSampledBurnStart
            ? currentTime
            : previewBurnTime;
        BuildPreviewSchedule(node, scheduleBurnTime, currentTime, scheduleDt, out double burnStartTime, out double burnDuration);
        SetAccuratePreviewLimitExceeded(
            !interactionActive &&
            CoastExceedsAnalyticLimit(node, previewBurnTime, currentTime)
        );

        bool useExactPreview = node.hasPredictionSeed || !interactionActive && !useSampledBurnStart;
        lastDraftEpoch = bodyRuntimeCoordinator.SimulationTimeSeconds;
        double ignition = useSampledBurnStart ? previewBurnTime : burnStartTime;
        double pointingStart = currentTime;
        if (!node.isFinalized && lastUploadRevision.HasValue)
        {
            double receipt = ReceiptDelay(body, ignition - lastDraftEpoch, interactionActive);
            pointingStart = System.Math.Max(pointingStart, lastDraftEpoch + receipt);
        }
        var prediction = burnPredictor.Predict(
            node, central, currentTime, burnStartTime, burnDuration,
            useExactPreview, coastMode == PreviewCoastMode.Projected, ignition - pointingStart);
        Vector3 posAfterBurn = prediction.Position.ToVector3();
        Vector3 velAfterBurn = prediction.Velocity.ToVector3();

        node.hasPredictedPostBurnState = true;
        node.predictedBurnEndTime = burnStartTime + burnDuration;
        node.predictedPostBurnPosition = prediction.Position;
        node.predictedPostBurnVelocity = prediction.Velocity;
        node.predictedPostBurnMassKg = prediction.MassKg;
        node.predictedPostBurnFuelKg = prediction.FuelKg;
        node.predictedPostBurnForward = prediction.Forward;
        node.ignitionErrorDegrees = prediction.IgnitionErrorDegrees;
        if (!interactionActive) PredictionRevision++;

        node.deltaV = prediction.NetVelocityChange;
        node.predictedPropulsiveDeltaVMetersPerSecond = prediction.PropulsiveDeltaVWorld * SimulationUnits.MetersPerUnit;
        double availableFuel = node.hasPredictionSeed ? node.predictionSeedFuelKg : body.FuelMassKilograms;
        node.predictedFuelUsedKg = availableFuel - prediction.FuelKg;
        node.insufficientPropellant = !body.UnlimitedPropellant &&
            body.FuelFlowKilogramsPerSecond * burnDuration > availableFuel + 1e-9;

        previewOrbitParams = OrbitalCalculations.CalculateOrbitalParameters(
            central.TotalMassKilograms, central.state.position, prediction.Position, prediction.Velocity);

        if (orbitPreviewUI != null)
        {
            // Compare at ignition so coasting and earlier queued burns aren't attributed to this node.
            var before = OrbitalCalculations.CalculateOrbitalParameters(
                central.TotalMassKilograms, central.state.position, prediction.StartPosition, prediction.StartVelocity);
            orbitPreviewUI.Show(before, previewOrbitParams, central.radius,
                node.insufficientPropellant ? availableFuel / body.FuelFlowKilogramsPerSecond : null,
                node.isFinalized, body.UnlimitedPropellant ? null : prediction.FuelKg,
                node.predictedPropulsiveDeltaVMetersPerSecond);
            if (!node.isFinalized) orbitPreviewUI.UpdateCountdown(previewBurnTime - bodyRuntimeCoordinator.SimulationTimeSeconds);
        }

        int previewSteps;
        float previewDt;

        if (useFastPreviewWhileInteracting && interactionActive)
        {
            previewSteps = fastPreviewSteps;
            previewDt = fastPreviewDt;
        }
        else
        {
            if (autoFitFinalPreviewToOrbit)
            {
                previewSteps = 0;
                previewDt = 0f;
            }
            else
            {
                previewSteps = finalPreviewSteps;
                previewDt = trajectoryRenderer.predictionDeltaTime > 0f
                    ? trajectoryRenderer.predictionDeltaTime
                    : 0.5f;
            }
        }

        if (renderLine)
        {
            trajectoryRenderer.QuickPreviewOnceLong(
                startPos: posAfterBurn,
                startVel: velAfterBurn,
                bodyMass: (float)prediction.MassKg,
                steps: previewSteps,
                dt: previewDt,
                singleOrbit: true
            );
        }
    }

    private static void BuildPreviewSchedule(
        ManeuverNode node,
        double burnTime,
        double currentTime,
        float scheduleDt,
        out double burnStartTime,
        out double burnDuration)
    {
        if (node.isFinalized)
        {
            double burnEndTime = ManeuverBurnMath.GetBurnEndTime(node);
            burnStartTime = System.Math.Max(currentTime, node.burnTime);
            burnDuration = System.Math.Max(0, burnEndTime - burnStartTime);
            return;
        }

        // Drafts run on the same simulation ticks that Schedule burn will commit.
        // Existing onboard commands above keep their original, possibly fractional times.
        burnStartTime = ManeuverNodeTiming.ManualStartStep(burnTime, currentTime) * scheduleDt;
        burnDuration = ManeuverNodeTiming.DurationSteps(node.duration) * scheduleDt;
    }

    private double ReceiptDelay(NBody body, double delay, bool interacting)
    {
        if (delay <= GroundUplinks.Seconds)
        {
            UploadHint = "Allow more than 6 s for the upload before ignition.";
            return GroundUplinks.Seconds;
        }
        // Keep dragging responsive, even with a busy station network. A
        // partial search must never be presented as a confirmed contact.
        if (!interacting)
        {
            double until = Time.realtimeSinceStartupAsDouble + .003;
            var route = new UplinkForecast(uplinks, new[] { body }, delay);
            while (route.Step() && Time.realtimeSinceStartupAsDouble < until) { }
            if (route.Receipts.TryGetValue(body, out double seconds))
            {
                UploadHint = $"Expected upload +{seconds:0.#} s. Pointing starts after receipt.";
                return seconds;
            }
        }
        UploadHint = "Contact unconfirmed. Preview assumes a 6 s upload.";
        return GroundUplinks.Seconds;
    }

    private enum PreviewCoastMode
    {
        ExactNative,
        Projected,
        Sampled
    }

    private PreviewCoastMode ResolvePreviewCoastMode(
        ManeuverNode node,
        double resolvedBurnTime,
        double currentTime,
        float scheduleDt,
        bool interactionActive)
    {
        if (node == null)
            return PreviewCoastMode.ExactNative;

        if (node.hasPredictionSeed) return PreviewCoastMode.Projected;

        float tolerance = Mathf.Max(0.001f, scheduleDt * 0.5f);
        if (resolvedBurnTime > node.burnTime + tolerance)
            return PreviewCoastMode.Sampled;

        double scheduledStartTime = node.isFinalized ? node.burnTime : resolvedBurnTime;
        double coastSteps = System.Math.Ceiling(System.Math.Max(0, scheduledStartTime - currentTime) / scheduleDt);
        if (coastSteps <= maxExactCoastSteps)
            return PreviewCoastMode.ExactNative;

        if (interactionActive)
            return PreviewCoastMode.Sampled;

        if (node.isFinalized && coastSteps <= maxFinalizedExactNativeCoastSteps)
            return PreviewCoastMode.ExactNative;

        double coastSeconds = System.Math.Max(0, scheduledStartTime - currentTime);
        return coastSeconds <= maxFinalizedAnalyticCoastSeconds
            ? PreviewCoastMode.Projected
            : PreviewCoastMode.Sampled;
    }

    private bool CoastExceedsAnalyticLimit(
        ManeuverNode node,
        double resolvedBurnTime,
        double currentTime)
    {
        if (node == null)
            return false;

        double scheduledStartTime = node.isFinalized ? node.burnTime : resolvedBurnTime;
        double coastSeconds = System.Math.Max(0, scheduledStartTime - currentTime);
        return coastSeconds > maxFinalizedAnalyticCoastSeconds;
    }

    private void SetAccuratePreviewLimitExceeded(bool exceeded)
    {
        AccuratePreviewLimitExceededChanged?.Invoke(exceeded);
    }
}
