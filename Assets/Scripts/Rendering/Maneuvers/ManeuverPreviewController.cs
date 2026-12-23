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

    private bool previewDirty;
    private float previewDirtyUntil;
    private ManeuverNode pendingPreviewNode;
    private float nextFastPreviewTime;
    private bool pendingRenderLine = true;

    private OrbitalParameters previewOrbitParams = new OrbitalParameters(false);
    public OrbitalParameters PreviewOrbitParams => previewOrbitParams;
    public event System.Action<bool> AccuratePreviewLimitExceededChanged;

    private readonly ManeuverBurnPredictor burnPredictor = new();

    public void Initialize(
        BodyService bodyService,
        BodyRuntimeCoordinator bodyRuntimeCoordinator,
        TrajectoryRenderer trajectoryRenderer)
    {
        this.bodyService = bodyService;
        this.bodyRuntimeCoordinator = bodyRuntimeCoordinator;
        this.trajectoryRenderer = trajectoryRenderer;
    }

    private void LateUpdate()
    {
        if (pendingPreviewNode != null && !pendingPreviewNode.isFinalized && orbitPreviewUI != null && bodyRuntimeCoordinator != null)
            orbitPreviewUI.UpdateCountdown((float)GetTimeToNode(pendingPreviewNode));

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
        trajectoryRenderer.CommitPreviewAsPlannedManeuver();
        trajectoryRenderer.ClearPreview();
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
        nextFastPreviewTime = 0f;
        pendingRenderLine = true;
        burnPredictor.ResetDirectionCaches();
        previewOrbitParams = new OrbitalParameters(false);
        SetAccuratePreviewLimitExceeded(false);
        orbitPreviewUI?.Clear();
    }

    private void RebuildPreviewNow(ManeuverNode node, bool interactionActive, bool renderLine)
    {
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
        double previewBurnTime = ResolvePreviewBurnTime(node);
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
        var prediction = burnPredictor.Predict(
            node, central, currentTime, burnStartTime, burnDuration,
            useExactPreview, coastMode == PreviewCoastMode.Analytic);
        Vector3 posAfterBurn = prediction.Position.ToVector3();
        Vector3 velAfterBurn = prediction.Velocity.ToVector3();

        node.hasPredictedPostBurnState = true;
        node.predictedBurnEndTime = burnStartTime + burnDuration;
        node.predictedPostBurnPosition = prediction.Position;
        node.predictedPostBurnVelocity = prediction.Velocity;
        node.predictedPostBurnMassKg = prediction.MassKg;
        node.predictedPostBurnFuelKg = prediction.FuelKg;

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
                node.insufficientPropellant ? availableFuel / body.FuelFlowKilogramsPerSecond : null, node.isFinalized);
            if (!node.isFinalized) orbitPreviewUI.UpdateCountdown((float)GetTimeToNode(node));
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
        if (node != null && node.isFinalized)
        {
            double burnEndTime = ManeuverBurnMath.GetBurnEndTime(node);
            burnStartTime = System.Math.Max(currentTime, node.burnTime);
            burnDuration = System.Math.Max(0, burnEndTime - burnStartTime);
            return;
        }

        burnStartTime = System.Math.Max(currentTime, burnTime);
        burnDuration = System.Math.Max(scheduleDt, node != null ? node.duration : scheduleDt);
    }

    private double ResolvePreviewBurnTime(ManeuverNode node)
    {
        if (node == null || bodyRuntimeCoordinator == null)
            return 0f;

        if (node.hasPredictionSeed) return node.burnTime;
        return ManeuverNodeTiming.TryGetBoundOrbitPeriod(bodyService, node.targetBody, out float orbitalPeriod)
            ? ManeuverNodeTiming.ResolveFutureBurnTime(
                node.burnTime,
                bodyRuntimeCoordinator.SimulationTimeSeconds,
                orbitalPeriod
            )
            : node.burnTime;
    }

    private enum PreviewCoastMode
    {
        ExactNative,
        Analytic,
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

        if (node.hasPredictionSeed)
            return node.targetBody != null && node.targetBody.dragCoefficient > 0f &&
                node.targetBody.DragAreaSquareUnits > 0
                ? PreviewCoastMode.ExactNative : PreviewCoastMode.Analytic;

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
            ? PreviewCoastMode.Analytic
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

    private double GetTimeToNode(ManeuverNode node)
    {
        if (node == null || bodyRuntimeCoordinator == null)
            return float.NaN;

        double simTime = bodyRuntimeCoordinator.SimulationTimeSeconds;
        if (node.isFinalized || node.hasPredictionSeed)
            return node.burnTime - simTime;

        return ManeuverNodeTiming.TryGetBoundOrbitPeriod(bodyService, node.targetBody, out float orbitalPeriod)
            ? ManeuverNodeTiming.GetTimeToNode(node.burnTime, simTime, orbitalPeriod)
            : node.burnTime - simTime;
    }

}
