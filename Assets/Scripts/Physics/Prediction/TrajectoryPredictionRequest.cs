using UnityEngine;

public enum TrajectoryPredictionBackend
{
    GpuGravity,
    NativeMatched
}

public readonly struct TrajectoryPredictionRequest
{
    public int Steps { get; }
    public float DeltaTime { get; }
    public float Epoch { get; }
    public float RefreshInterval { get; }
    public bool RequiresContinuousRefresh { get; }
    public TrajectoryPredictionBackend Backend { get; }
    public int MaxOutputPoints { get; }

    public TrajectoryPredictionRequest(
        int steps,
        float deltaTime,
        float epoch,
        float refreshInterval,
        bool requiresContinuousRefresh,
        TrajectoryPredictionBackend backend,
        int maxOutputPoints)
    {
        Steps = steps;
        DeltaTime = deltaTime;
        Epoch = epoch;
        RefreshInterval = refreshInterval;
        RequiresContinuousRefresh = requiresContinuousRefresh;
        Backend = backend;
        MaxOutputPoints = Mathf.Max(2, maxOutputPoints);
    }

    public TrajectoryPredictionRequest WithMaxOutputPoints(int maxOutputPoints)
    {
        return new TrajectoryPredictionRequest(
            Steps,
            DeltaTime,
            Epoch,
            RefreshInterval,
            RequiresContinuousRefresh,
            Backend,
            maxOutputPoints
        );
    }

}

public static class TrajectoryPredictionPlanner
{
    private const int MaxSteps = 100000;
    private const float DaySeconds = 24f * 60f * 60f;
    private const float MaxHorizonSeconds = 10f * DaySeconds;
    private const float MinHorizonSeconds = 20000f;
    private const float MaxFastHorizonSeconds = 2f * DaySeconds;
    // Beyond this length the renderer refreshes drag passages separately.
    private const float LongTransferSeconds = 20000f;
    // A full revolution at the 400,000 km boundary plus the planner's 25% margin.
    private const float MaxCoastSeconds = 40f * DaySeconds;
    private const float DragRefreshNearSeconds = 0.6f;
    private const float DragRefreshMidSeconds = 1.2f;
    private const float DragRefreshFarSeconds = 2.5f;
    private const float BallisticRefreshSeconds = 4f;
    public const float DragPeriapsisThresholdKm = PhysicsConstants.AtmosphericDragCutoffAltitudeKm;
    private const int FastMinSteps = 2000;
    private const int FastMaxSteps = 12000;
    private const int DefaultGpuMaxOutputPoints = 2500;

    // The kernel emits step zero, then every stride-th step before Steps.
    public static int GpuSampleStride(int steps) =>
        steps <= 1 ? 1 : 1 + (steps - 1) / DefaultGpuMaxOutputPoints;
    private const int MatchedRealtimeMaxOutputPoints = 1200;
    private const int MatchedFinalMaxOutputPoints = 2200;

    public const float FastTimescaleThreshold = 5f;

    public static bool TryBuildRealtimeRequest(
        NBody body,
        BodyService bodyService,
        BodyRuntimeCoordinator runtimeCoordinator,
        float preferredDeltaTime,
        bool isThrusting,
        float timeScale,
        out TrajectoryPredictionRequest request)
    {
        request = default;

        if (body == null)
            return false;

        OrbitalParameters orbitalParameters = BodyOrbit.Parameters(body, bodyService);
        if (!orbitalParameters.isValid)
            return false;

        bool useFastPath = isThrusting || timeScale > FastTimescaleThreshold;
        float horizonSeconds = ComputeHorizonSeconds(orbitalParameters, useFastPath);
        bool useMatchedBackend = ShouldUseMatchedBackend(body, bodyService, orbitalParameters, isThrusting);
        float refreshInterval = ResolveRefreshInterval(body, bodyService, orbitalParameters, useMatchedBackend);

        float effectiveDeltaTime = preferredDeltaTime;
        int steps = Mathf.CeilToInt(horizonSeconds / effectiveDeltaTime);

        if (useFastPath)
        {
            steps = Mathf.Clamp(steps, FastMinSteps, FastMaxSteps);
            effectiveDeltaTime = Mathf.Max(0.0001f, horizonSeconds / steps);
        }
        else
        {
            if (steps > MaxSteps)
            {
                steps = MaxSteps;
                effectiveDeltaTime = Mathf.Max(0.0001f, horizonSeconds / steps);
            }
            else
            {
                steps = Mathf.Max(500, steps);
            }
        }

        float epoch = runtimeCoordinator ? runtimeCoordinator.simulationTime : 0f;
        request = new TrajectoryPredictionRequest(
            steps,
            effectiveDeltaTime,
            epoch,
            refreshInterval,
            useMatchedBackend || body.J2Scale != 0,
            useMatchedBackend ? TrajectoryPredictionBackend.NativeMatched : TrajectoryPredictionBackend.GpuGravity,
            ResolveMaxOutputPoints(useMatchedBackend, isFinalPass: false)
        );
        return true;
    }

    public static bool TryBuildFinalPassRequest(
        NBody body,
        BodyService bodyService,
        BodyRuntimeCoordinator runtimeCoordinator,
        float preferredDeltaTime,
        out TrajectoryPredictionRequest request)
    {
        request = default;

        if (body == null)
            return false;

        OrbitalParameters orbitalParameters = BodyOrbit.Parameters(body, bodyService);
        if (!orbitalParameters.isValid)
            return false;

        float horizonSeconds = ComputeHorizonSeconds(orbitalParameters, fast: false);
        bool useMatchedBackend = ShouldUseMatchedBackend(body, bodyService, orbitalParameters, isThrusting: false);

        float refreshInterval = ResolveRefreshInterval(body, bodyService, orbitalParameters, useMatchedBackend);

        float effectiveDeltaTime = preferredDeltaTime;
        int steps = Mathf.CeilToInt(horizonSeconds / effectiveDeltaTime);

        if (steps > MaxSteps)
        {
            effectiveDeltaTime = horizonSeconds / MaxSteps;
            steps = MaxSteps;
        }

        steps = Mathf.Clamp(steps + 8, 1500, MaxSteps);

        float epoch = runtimeCoordinator ? runtimeCoordinator.simulationTime : 0f;
        request = new TrajectoryPredictionRequest(
            steps,
            effectiveDeltaTime,
            epoch,
            refreshInterval,
            useMatchedBackend || body.J2Scale != 0,
            useMatchedBackend ? TrajectoryPredictionBackend.NativeMatched : TrajectoryPredictionBackend.GpuGravity,
            ResolveMaxOutputPoints(useMatchedBackend, isFinalPass: true)
        );
        return true;
    }

    public static bool ShouldContinuouslyRefresh(TrajectoryPredictionRequest request)
    {
        return request.RequiresContinuousRefresh && request.RefreshInterval > 0f;
    }

    public static bool IsLongDragTransferOrbit(NBody body, BodyService bodyService)
    {
        OrbitalParameters orbitalParameters = BodyOrbit.Parameters(body, bodyService);
        if (!orbitalParameters.isValid)
            return false;

        return IsLongDragTransferOrbit(body, bodyService, orbitalParameters);
    }

    public static bool IsLongDragTransferOrbit(
        NBody body,
        BodyService bodyService,
        OrbitalParameters orbitalParameters)
    {
        if (bodyService == null || bodyService.CentralBody == null)
            return false;

        if (!IsDragRelevant(body, bodyService.CentralBody, orbitalParameters))
            return false;

        float horizonSeconds = ComputeHorizonSeconds(orbitalParameters, fast: false);
        return horizonSeconds > LongTransferSeconds;
    }

    // Placement supplies a tentative position and velocity before there is a live body.
    // Bound previews cover 1.25 periods. Open paths keep the 60,000 second fallback.
    internal static (int steps, float dt) PreviewSampling(Vector3 offset, Vector3 velocity,
        double centralMass, bool quick)
    {
        const float sampleSeconds = 7f;
        const int minSteps = 500;
        if (offset.sqrMagnitude < 1e-6f || velocity.sqrMagnitude < 1e-10f) return (minSteps, sampleSeconds);

        double period = OrbitalCalculations.OsculatingPeriod(offset.ToDouble3(), velocity.ToDouble3(),
            PhysicsConstants.GDouble * centralMass);
        float horizon = period > 0
            ? Mathf.Clamp((float)(period * 1.25), MinHorizonSeconds, MaxHorizonSeconds)
            : 60000f;

        int limit = quick ? 6000 : MaxSteps;
        int steps = Mathf.CeilToInt(horizon / sampleSeconds);
        if (steps > limit) return (limit, horizon / limit);
        return (Mathf.Max(minSteps, steps), sampleSeconds);
    }

    private static float ComputeHorizonSeconds(OrbitalParameters orbitalParameters, bool fast)
    {
        if (!orbitalParameters.isValid)
            return Mathf.Clamp(30000f, MinHorizonSeconds, MaxHorizonSeconds);

        // Already computed from the central body's double-precision mass and state.
        float orbitalPeriodSeconds = orbitalParameters.orbitalPeriod > 0 ? orbitalParameters.orbitalPeriod : 60000f;

        if (fast)
        {
            float fastHorizon = Mathf.Clamp(orbitalPeriodSeconds * 1.2f, 10000f, MaxFastHorizonSeconds);
            return Mathf.Min(fastHorizon, MaxHorizonSeconds);
        }

        // Keep a complete orbit for every legal Earth placement, while bounding
        // native work for near-parabolic states reached during flight.
        float fullOrbitHorizon = orbitalPeriodSeconds * 1.25f;
        if (float.IsNaN(fullOrbitHorizon) || float.IsInfinity(fullOrbitHorizon))
            return MaxHorizonSeconds;

        return Mathf.Clamp(fullOrbitHorizon, MinHorizonSeconds, MaxCoastSeconds);
    }

    private static bool ShouldUseMatchedBackend(
        NBody body,
        BodyService bodyService,
        OrbitalParameters orbitalParameters,
        bool isThrusting)
    {
        if (body == null || bodyService == null || bodyService.CentralBody == null)
            return false;

        if (isThrusting)
            return false;

        if (!bodyService.DrivePhysics)
            return false;

        return body.J2Scale != 0 || IsDragRelevant(body, bodyService.CentralBody, orbitalParameters);
    }

    private static float ResolveRefreshInterval(
        NBody body,
        BodyService bodyService,
        OrbitalParameters orbitalParameters,
        bool useMatchedBackend)
    {
        if (!useMatchedBackend || body == null || bodyService == null || bodyService.CentralBody == null)
            return BallisticRefreshSeconds;

        float currentAltitudeKm = (float)body.altitude * SimulationUnits.KilometersPerUnit;
        float periapsisAltitudeKm = (float)OrbitalCalculations.RadialAltitudeKm(orbitalParameters.perigeeRadius, bodyService.CentralBody.radius);
        float representativeAltitudeKm = Mathf.Min(currentAltitudeKm, periapsisAltitudeKm);

        if (representativeAltitudeKm <= 300f)
            return DragRefreshNearSeconds;

        if (representativeAltitudeKm <= 1000f)
            return DragRefreshMidSeconds;

        return DragRefreshFarSeconds;
    }

    private static bool IsDragRelevant(NBody body, NBody centralBody, OrbitalParameters orbitalParameters)
    {
        if (body == null || centralBody == null || !orbitalParameters.isValid)
            return false;

        if (!(body.EffectiveDrag > 0f))
            return false;

        float periapsisAltitudeKm = (float)OrbitalCalculations.RadialAltitudeKm(orbitalParameters.perigeeRadius, centralBody.radius);
        return periapsisAltitudeKm <= DragPeriapsisThresholdKm;
    }

    private static int ResolveMaxOutputPoints(bool useMatchedBackend, bool isFinalPass)
    {
        if (!useMatchedBackend)
            return DefaultGpuMaxOutputPoints;

        return isFinalPass
            ? MatchedFinalMaxOutputPoints
            : MatchedRealtimeMaxOutputPoints;
    }
}
