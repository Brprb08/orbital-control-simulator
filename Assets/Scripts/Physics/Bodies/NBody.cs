using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Serialization;

/// <summary>
/// Dynamic body in the gravity sim:
/// - Integrates motion (gravity, thrust, drag) via the batch integrator
/// - Coordinates with maneuver nodes and trajectory prediction
/// - Handles collision/escape with the central body
/// </summary>
public partial class NBody : MonoBehaviour
{
    [Header("Celestial Body Properties")]
    public Vector3 velocity = new Vector3(0f, 0f, 20f);
    // Keep the existing serialized trueMass value as dry mass.
    // The float alias preserves callers without a second editable Inspector value.
    public float mass { get => (float)trueMass; set => trueMass = value; }
    [FormerlySerializedAs("trueMass"), SerializeField]
    [InspectorName("Dry Mass (kg)")]
    [Tooltip("Starting dry mass. Set before Play; during Play use the engine panel to keep physics and maneuver validation synchronized.")]
    private double massKilograms = 5.0e21;
    [SerializeField, InspectorName("Fuel Mass (kg)")]
    [Tooltip("Starting fuel mass, added to dry mass for physics. Consumed only in Finite mode. Edit through the engine panel during Play.")]
    private double fuelMassKg;
    public double trueMass
    {
        get => massKilograms;
        set
        {
            if (!TrySetMassKilograms(value))
                throw new ArgumentException("Mass must be finite, positive, and editable (no active burn or finalized node).", nameof(value));
        }
    }
    public float radius = (float)PhysicsConstants.EarthRadiusUnits;
    public float cameraDistanceRadius = 637f;
    public bool isCentralBody = false;
    public OrbitalState state;

    [Header("Trajectory Prediction Settings")]
    public float predictionDeltaTime = 0.5f;

    [Header("References - Scripts")]
    private TrajectoryComputeController _tcc;
    private BodyRuntimeCoordinator _bodyRuntimeCoordinator;
    private LineVisibilityController _lineVisibilityController;
    private BodyService _bodyService;
    private AttitudeController _attitudeController;

    [Header("References - Relevant Bodies")]
    private List<NBody> _relevantBodies;

    [Header("Atmosphere & Drag")]
    // Legacy serialized field. Density belongs to the native reference atmosphere;
    // this value is retained only for scene/source compatibility, not as a control.
    [HideInInspector]
    public float atmosphericDensity0 = 1.225e9f;

    internal const float DefaultDragCoefficient = 2.2f;
    [Tooltip("Dimensionless drag coefficient")]
    public float dragCoefficient = DefaultDragCoefficient;

    [SerializeField, Min(0f), InspectorName("Drag Area Override (m²)")]
    [Tooltip("Effective projected drag area, independent of radius. 0 = automatic: 2 m² at 500 kg dry mass, scaled by (dry mass / 500)^(2/3). Set before Play; fuel consumption does not change area.")]
    private float dragAreaSquareMeters;

    public double DragAreaSquareMeters => float.IsFinite(dragAreaSquareMeters) && dragAreaSquareMeters > 0f
        ? dragAreaSquareMeters
        : DefaultDragAreaSquareMeters(DryMassKilograms);

    public double DragAreaSquareUnits => DragAreaSquareMeters /
        ((double)SimulationUnits.MetersPerUnit * SimulationUnits.MetersPerUnit);

    // A simulator default for geometrically similar spacecraft, not a measured spacecraft area.
    // Use dry mass so carrying or consuming propellant does not alter geometry.
    public static double DefaultDragAreaSquareMeters(double dryMassKg)
        => double.IsFinite(dryMassKg) && dryMassKg > 0.0
            ? 2.0 * Math.Pow(dryMassKg / 500.0, 2.0 / 3.0)
            : 2.0;

    public bool TrySetDragAreaSquareMeters(float areaOrZeroForAutomatic)
    {
        if (isCentralBody || !CanEditFlightConfiguration ||
            !float.IsFinite(areaOrZeroForAutomatic) || areaOrZeroForAutomatic < 0f ||
            areaOrZeroForAutomatic > SimulationLimits.MaxDragAreaM2)
            return false;
        if (dragAreaSquareMeters == areaOrZeroForAutomatic)
            return true;
        dragAreaSquareMeters = areaOrZeroForAutomatic;
        FlightConfigurationChanged?.Invoke(this);
        return true;
    }

    // The solver and manual throttle own firing state. Presentation only observes it.
    private bool firing;
    internal event Action<NBody> ThrustChanged;
    public bool isThrusting
    {
        get => firing;
        internal set
        {
            if (firing == value) return;
            firing = value;
            ThrustChanged?.Invoke(this);
        }
    }
    internal bool IsExecutingScheduledBurn => firing && NextCommand != null;

    // Serialized per-body data; changes go through the validated API below.
    // Unlimited mode keeps mass constant. Finite mode consumes fuel in the shared native integrator.
    [SerializeField, HideInInspector] private bool propulsionInitialized;
    [SerializeField, HideInInspector] private float engineThrustNewtons = 10000f;
    [SerializeField, HideInInspector] private float specificImpulseSeconds = 300f;
    [SerializeField, HideInInspector] private float thrustScale = 1f;

    // Bound both input and scaled force before either reaches prediction or native integration.
    public const float MaxThrustNewtons = 100_000_000f;
    public float EngineThrustNewtons => engineThrustNewtons;
    public float SpecificImpulseSeconds => specificImpulseSeconds;
    public float ThrustScale => thrustScale;
    public float EffectiveThrustNewtons => engineThrustNewtons * thrustScale;
    [SerializeField, HideInInspector] private bool finitePropellant;
    public bool UnlimitedPropellant => !finitePropellant;
    public bool HasUsableThrust => EffectiveThrustNewtons > 0f && (UnlimitedPropellant || fuelMassKg > 0.0);
    public const double StandardGravityMetersPerSecondSquared = 9.80665;
    public double FuelFlowKilogramsPerSecond => EffectiveThrustNewtons / (specificImpulseSeconds * StandardGravityMetersPerSecondSquared);
    // Rocket equation: exhaust velocity * log(total mass / dry mass).
    public double AvailableDeltaVMetersPerSecond => UnlimitedPropellant ? double.PositiveInfinity :
        specificImpulseSeconds * StandardGravityMetersPerSecondSquared * Math.Log(1.0 + fuelMassKg / massKilograms);
    public double DryMassKilograms => massKilograms;
    public double FuelMassKilograms => fuelMassKg;
    // Explicit fuel edits set a new reference. Burns and unlimited-mode switches leave it intact.
    internal double FuelReferenceKg { get; private set; }
    internal void RestoreFuelReference(double kg)
    {
        FuelReferenceKg = kg >= fuelMassKg && kg <= SimulationLimits.MaxMassKg ? kg : fuelMassKg;
    }
    public double TotalMassKilograms => massKilograms + fuelMassKg;
    public double FullThrustAccelerationMetersPerSecondSquared => EffectiveThrustNewtons / TotalMassKilograms;
    public double DeliveredDeltaVMetersPerSecond => cumulativeDeltaVUsed * SimulationUnits.MetersPerKilometer;
    public event Action<NBody> FlightConfigurationChanged;

    internal double J2Scale => _ctx?.J2Scale ?? 0;
    internal float EffectiveDrag => _ctx?.DisableDrag == true && !_ctx.IsMission ? 0 : dragCoefficient;
    internal bool MissionEngineLocked => _ctx?.IsMission == true;
    public bool CanEditFlightConfiguration => !isThrusting && Onboard.Count == 0;

    public bool TrySetMassKilograms(double kilograms)
        => TrySetMassesKilograms(kilograms, fuelMassKg);

    public bool TrySetFuelMassKilograms(double kilograms)
        => TrySetMassesKilograms(massKilograms, kilograms);

    public bool TrySetUnlimitedPropellant(bool unlimited)
    {
        if (!CanEditFlightConfiguration || isCentralBody)
            return false;
        if (finitePropellant == !unlimited)
            return true;
        finitePropellant = !unlimited;
        FlightConfigurationChanged?.Invoke(this);
        return true;
    }

    // Physics writes consumption without firing configuration-edit events every substep.
    internal void CommitFuelFromPhysics(double remainingKg)
    {
        if (UnlimitedPropellant)
            return;
        if (!double.IsFinite(remainingKg) || remainingKg < 0.0 || remainingKg > fuelMassKg)
            throw new ArgumentOutOfRangeException(nameof(remainingKg));
        fuelMassKg = remainingKg;
        state.mass = TotalMassKilograms;
    }

    // Native integration excludes masses <= 1e-6 kg; prediction buffers also use floats.
    public static bool IsValidMassComposition(double dryKg, double fuelKg)
        => double.IsFinite(dryKg) && dryKg > 1e-6 && double.IsFinite(fuelKg) && fuelKg >= 0.0 &&
           double.IsFinite(dryKg + fuelKg) && dryKg + fuelKg <= float.MaxValue;

    public bool TrySetMassesKilograms(double dryKg, double fuelKg)
    {
        if (!IsValidMassComposition(dryKg, fuelKg) || !CanEditFlightConfiguration)
            return false;
        bool changed = massKilograms != dryKg || fuelMassKg != fuelKg;
        if (fuelMassKg != fuelKg || FuelReferenceKg < fuelKg) FuelReferenceKg = fuelKg;
        massKilograms = dryKg;
        fuelMassKg = fuelKg;
        state.mass = TotalMassKilograms;
        if (changed) FlightConfigurationChanged?.Invoke(this);
        return true;
    }

    public bool TryConfigurePropulsion(float thrustNewtons, float ispSeconds, float scale = 1f)
    {
        if (isCentralBody || !CanEditFlightConfiguration ||
            !float.IsFinite(thrustNewtons) || thrustNewtons < 0f || thrustNewtons > MaxThrustNewtons ||
            !float.IsFinite(ispSeconds) || ispSeconds < SimulationLimits.MinIspSeconds ||
            ispSeconds > SimulationLimits.MaxIspSeconds || !float.IsFinite(scale) ||
            scale < 0f || scale > SimulationLimits.MaxThrustScale || thrustNewtons * scale > MaxThrustNewtons)
            return false;
        bool changed = engineThrustNewtons != thrustNewtons || specificImpulseSeconds != ispSeconds || thrustScale != scale;
        engineThrustNewtons = thrustNewtons;
        specificImpulseSeconds = ispSeconds;
        thrustScale = scale;
        propulsionInitialized = true;
        if (changed) FlightConfigurationChanged?.Invoke(this);
        return true;
    }

    [Header("Constants")]

    [Header("Flags")]
    public bool isReferenceOrbit = false;

    [Header("Render Smoothing")]
    [SerializeField] private bool interpolateRenderedPosition = true;

    [Header("Telemetry")]
    [Tooltip("Accumulated thrust delta-v in km/s; excludes gravity and drag.")]
    public double cumulativeDeltaVUsed = 0.0;

    // Caches & components
    private SimContext _ctx;
    private double3 _previousPhysicsPosition;
    private double3 _currentPhysicsPosition;
    private bool _hasPhysicsInterpolationState;
    private bool _nearCameraForSmoothing;
    private int _smoothingProximityFrame = -1;
    private bool _renderWasInterpolated;
    // Selection guarantees smoothing even when the pair view places the target far away.
    internal bool IsRendezvousRenderTarget { get; set; }

    public Vector3 RenderPosition => GetRenderPosition();

    /// <summary>
    /// Injects context dependencies used by integration, prediction, and UI systems.
    /// </summary>
    public void Initialize(SimContext ctx)
    {
        _ctx = ctx;

        _bodyRuntimeCoordinator = ctx.BodyRuntimeCoordinator;
        _lineVisibilityController = ctx.LineVisibilityController;
        _tcc = ctx.TrajectoryComputeController;
        _bodyService = ctx.BodyService;

        // Migrate the old scene-wide settings once; later edits belong to this body.
        if (!propulsionInitialized && !isCentralBody)
        {
            var thrustController = ctx.ThrustController;
            float defaultThrust = thrustController != null ? thrustController.LegacyDefaultThrustNewtons : 10000f;
            float defaultScale = ctx.ManeuverNodeManager != null
                ? ctx.ManeuverNodeManager.LegacyDefaultThrustScale
                : (thrustController != null ? thrustController.LegacyDefaultThrustScale : 1f);
            TryConfigurePropulsion(defaultThrust, specificImpulseSeconds, defaultScale);
        }
    }

    internal void RecordThrustChange() => _ctx?.Scenarios?.Modified();
    internal string ScenarioId { get; set; } = Guid.NewGuid().ToString("N");
    internal float ConfiguredArea => dragAreaSquareMeters;
    internal bool RestoredState { get; set; }

    private void Start()
    {
        if (isCentralBody)
        {
            velocity = Vector3.zero;
            Debug.Log($"[NBODY]: {gameObject.name} is the central body and will not move.");
        }


        // A restored state already has full double precision. The transform is only a render proxy.
        if (!RestoredState) state = new OrbitalState(
            new double3(transform.position.x, transform.position.y, transform.position.z),
            new double3(velocity.x, velocity.y, velocity.z),
            0f,
            TotalMassKilograms,
            radius,
            dragCoefficient,
            Vector3.zero
        );

        _attitudeController = GetComponent<AttitudeController>();

        // Build the list of attractors used by GPU prediction.
        _relevantBodies = _bodyService != null ? _bodyService.PredictionSourcesFor(this) : new List<NBody>();
    }

    /// <summary>
    /// Applies state produced by the batch integrator to the Unity <see cref="Transform"/>,
    /// updates render interpolation state, and clears consumed force.
    /// Call this once per body after the manager’s native batch step completes.
    /// </summary>
    public void SyncAfterBatch()
    {
        SyncAfterBatch(state.position);
    }

    public void SyncAfterBatch(double3 previousPosition) => SyncAfterBatch(previousPosition, clearForce: true);

    internal void SyncAfterBatch(double3 previousPosition, bool clearForce)
    {
        _previousPhysicsPosition = previousPosition;
        _currentPhysicsPosition = state.position;
        _hasPhysicsInterpolationState = true;

        transform.position = state.position.ToVector3();
        velocity = state.velocity.ToVector3();

        if (clearForce) state.force = Vector3.zero;
    }

    private void LateUpdate()
    {
        if (!ShouldInterpolateRenderedPosition())
        {
            // Leaving the smooth region between physics ticks must not leave an old
            // interpolated transform behind until the next batch sync.
            if (_renderWasInterpolated && _hasPhysicsInterpolationState)
                transform.position = _currentPhysicsPosition.ToVector3();
            _renderWasInterpolated = false;
            return;
        }

        transform.position = GetInterpolatedPhysicsPosition();
        _renderWasInterpolated = true;
    }

    private bool ShouldInterpolateRenderedPosition()
    {
        if (!interpolateRenderedPosition)
            return false;

        if (isCentralBody || isReferenceOrbit)
            return false;

        if (!_hasPhysicsInterpolationState)
            return false;

        if (_ctx == null || _ctx.BodyService == null || !_ctx.BodyService.DrivePhysics)
            return false;

        if (!Application.isPlaying)
            return false;
        if (_smoothingProximityFrame != Time.frameCount)
        {
            _smoothingProximityFrame = Time.frameCount;
            _nearCameraForSmoothing = _ctx.CameraMovement != null &&
                _ctx.CameraMovement.ShouldSmoothNearbySatellite(_currentPhysicsPosition.ToVector3(), _nearCameraForSmoothing);
        }
        return _nearCameraForSmoothing || IsRendezvousRenderTarget ||
            (_ctx.CameraTracker != null && _ctx.CameraTracker.CurrentBody == this);
    }

    private Vector3 GetRenderPosition()
    {
        if (!ShouldInterpolateRenderedPosition())
            return transform.position;

        return GetInterpolatedPhysicsPosition();
    }

    private Vector3 GetInterpolatedPhysicsPosition()
    {
        float alpha = Time.fixedDeltaTime > 1e-6f
            ? Mathf.Clamp01((Time.time - Time.fixedTime) / Time.fixedDeltaTime)
            : 1f;

        double3 position = math.lerp(_previousPhysicsPosition, _currentPhysicsPosition, alpha);
        return position.ToVector3();
    }

    internal void StopThrust()
    {
        isThrusting = false;
        if (_attitudeController == null) TryGetComponent(out _attitudeController);
        if (_attitudeController != null) _attitudeController.lockNormalParity = false;
    }

    /// <summary>
    /// Clean up line-visibility registration for this body.
    /// </summary>
    private void OnDestroy()
    {
        if (_lineVisibilityController != null)
        {
            _lineVisibilityController.DeregisterNBody(this);
        }
    }

    /// <summary>
    /// Asynchronously samples a forward trajectory (GPU) from a given state with external bodies.
    /// </summary>
    /// <param name="steps">Number of integration steps.</param>
    /// <param name="deltaTime">Step size.</param>
    /// <param name="onComplete">Callback with sampled positions.</param>
    /// <param name="overrideStartPosition">Optional start position override.</param>
    /// <param name="overrideStartVelocity">Optional start velocity override.</param>
    public void CalculatePredictedTrajectoryGPU_Async(
        int steps,
        float deltaTime,
        Action<Vector3[]> onComplete,
        Vector3? overrideStartPosition = null,
        Vector3? overrideStartVelocity = null,
        string coalesceKey = "TrackedOrbitPrediction"
    )
    {
        _relevantBodies?.RemoveAll(body => body == null);
        if (_relevantBodies == null || _relevantBodies.Count == 0)
        {
            onComplete?.Invoke(Array.Empty<Vector3>());
            return;
        }

        int relevantBodyCount = _relevantBodies.Count;
        Vector3[] otherPositions = new Vector3[relevantBodyCount];
        float[] otherMasses = new float[relevantBodyCount];
        for (int i = 0; i < relevantBodyCount; i++)
        {
            NBody relevantBody = _relevantBodies[i];
            otherPositions[i] = relevantBody.state.position.ToVector3();
            otherMasses[i] = (float)relevantBody.TotalMassKilograms;
        }

        if (_tcc == null)
        {
            Debug.LogError(
                "[NBODY]: TrajectoryComputeController (_tcc) is null. " +
                "Ensure it is assigned before calling this method."
            );
            onComplete?.Invoke(Array.Empty<Vector3>());
            return;
        }

        _tcc.CalculateTrajectoryGPU_Async(
            startPos: overrideStartPosition ?? state.position.ToVector3(),
            startVel: overrideStartVelocity ?? state.velocity.ToVector3(),
            bodyMass: (float)state.mass,
            otherBodyPositions: otherPositions,
            otherBodyMasses: otherMasses,
            dt: deltaTime,
            steps: steps,
            coalesceKey: coalesceKey, j2Scale: (float)J2Scale,
            onComplete: positionsArray =>
            {
                if (positionsArray == null)
                    onComplete?.Invoke(Array.Empty<Vector3>());
                else
                    onComplete?.Invoke(positionsArray);
            }
        );
    }

    /// <summary>
    /// Accumulates an external force to be applied this physics step (e.g., thrust).
    /// </summary>
    public void AddForce(Vector3 additionalForce)
    {
        if (additionalForce != Vector3.zero)
            _ctx?.ManeuverNodeManager?.InvalidateLaterManualNodes(this);
        state.force += additionalForce;
    }

    /// <summary>
    /// Altitude above the WGS84 ellipsoid (sim units).
    /// </summary>
    public double altitude
    {
        get
        {
            var earth = _bodyService?.CentralBody;
            return Wgs84.Height(earth == null ? state.position : state.position - earth.state.position);
        }
    }

    /// <summary>
    /// Lightweight orbital state used by the batch integrator.
    /// </summary>
    public struct OrbitalState
    {
        public double3 position;
        public double3 velocity;
        public float centralBodyMass;
        public double mass;
        public double radius;
        public float dragCoefficient;
        public Vector3 force;

        public OrbitalState(
            double3 position,
            double3 velocity,
            float centralBodyMass,
            double mass,
            double radius,
            float dragCoefficient,
            Vector3 force
        )
        {
            this.position = position;
            this.velocity = velocity;
            this.centralBodyMass = centralBodyMass > 0f ? centralBodyMass : 5.972e24f;
            this.mass = mass;
            this.radius = radius;
            this.dragCoefficient = dragCoefficient;
            this.force = force;
        }
    }


    public void ComputePredictionForNodes(
        int steps,
        float dt,
        Action<List<Vector3>, double, float> onComplete)
    {
        double startTime = _bodyRuntimeCoordinator != null
            ? _bodyRuntimeCoordinator.SimulationTimeSeconds
            : 0f;

        float sampleDt = dt * TrajectoryPredictionPlanner.GpuSampleStride(steps);

        CalculatePredictedTrajectoryGPU_Async(
            steps,
            dt,
            positionsArray =>
            {
                onComplete?.Invoke(
                    positionsArray != null ? new List<Vector3>(positionsArray) : new List<Vector3>(),
                    startTime,
                    sampleDt
                );
            },
            coalesceKey: "ManeuverNodeSnapshot");
    }

}
