using System;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Serialization;

/// <summary>Scene identity, physical state, propulsion and interpolation of one simulated body.</summary>
public class NBody : MonoBehaviour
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

    private BodyService _bodyService;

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
        ConfigurationEdited();
        return true;
    }

    private SpacecraftPlan onboard;
    internal SpacecraftPlan Onboard => onboard ??= new SpacecraftPlan(this);
    internal ManeuverNode NextCommand => onboard?.Next;

    // Only actual impulse from the solver triggers feedback, including burns shorter than a frame.
    internal float LastImpulseTime { get; private set; } = float.NegativeInfinity;

    internal bool RecentImpulse => Time.unscaledTime - LastImpulseTime < .45f;
    private bool deliveredThisIgnition;
    internal event Action<bool, double, double3, double3> ImpulseDelivered;

    internal void RecordImpulse(double deltaV, double3 startPosition, double3 startVelocity, ManeuverNode command)
    {
        // Native integration reports world units/s. Command telemetry is m/s and the HUD total is km/s.
        double metersPerSecond = deltaV * SimulationUnits.MetersPerUnit;
        LastImpulseTime = Time.unscaledTime;
        ImpulseDelivered?.Invoke(!deliveredThisIgnition, metersPerSecond, startPosition, startVelocity);
        deliveredThisIgnition = true;
        if (command != null) Onboard.RecordDelivery(command, metersPerSecond);
        cumulativeDeltaVUsed += deltaV * SimulationUnits.KilometersPerUnit;
        _ctx?.Changes.Modified();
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
            if (value) deliveredThisIgnition = false;
            _bodyService?.FlightPlanChanged();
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
    public double FuelFlowKilogramsPerSecond => EffectiveThrustNewtons / (specificImpulseSeconds * PhysicsConstants.StandardGravityMetersPerSecondSquared);
    // Rocket equation: exhaust velocity * log(total mass / dry mass).
    public double AvailableDeltaVMetersPerSecond => UnlimitedPropellant ? double.PositiveInfinity :
        specificImpulseSeconds * PhysicsConstants.StandardGravityMetersPerSecondSquared * Math.Log(1.0 + fuelMassKg / massKilograms);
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

    private void ConfigurationEdited()
    {
        _bodyService?.InvalidateCoasts();
        FlightConfigurationChanged?.Invoke(this);
    }

    internal double J2Scale => _ctx?.J2Scale ?? 0;
    internal float EffectiveDrag => _ctx?.DisableDrag == true ? 0 : dragCoefficient;
    internal bool MissionEngineLocked => _ctx?.CanEditEngines == false;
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
        ConfigurationEdited();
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
        if (changed) ConfigurationEdited();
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
        if (changed) ConfigurationEdited();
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

    public Vector3 RenderPosition => ShouldInterpolateRenderedPosition()
        ? GetInterpolatedPhysicsPosition().ToVector3() : transform.position;

    /// <summary>
    /// Binds the body and its onboard plan to the current simulation.
    /// </summary>
    internal void Initialize(SimContext ctx)
    {
        _ctx = ctx;

        // Scene bodies bypass the mass setter. Preserve any existing starting load on re-registration.
        RestoreFuelReference(FuelReferenceKg);
        _bodyService = ctx.BodyService;
        Onboard.Initialize(ctx.BodyService, ctx.BodyRuntimeCoordinator, ctx.Journal, ctx.Changes);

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
        if (!RestoredState)
            state = new OrbitalState(transform.position.ToDouble3(), velocity.ToDouble3());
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

    internal void SyncAfterBatch(double3 previousPosition, bool clearForce, bool firstBatch = true)
    {
        // Intermediate radio slices publish the physical state immediately. Only
        // the final slice moves the render transform and clears manual force.
        velocity = state.velocity.ToVector3();
        if (firstBatch) _previousPhysicsPosition = previousPosition;
        if (!clearForce) return;
        _currentPhysicsPosition = state.position;
        // Event warp advances outside Unity's fixed-time interpolation window.
        if (_ctx?.TimeController?.Destination != null) _previousPhysicsPosition = _currentPhysicsPosition;
        _hasPhysicsInterpolationState = true;

        transform.position = state.position.ToVector3();
        state.force = Vector3.zero;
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

        transform.position = GetInterpolatedPhysicsPosition().ToVector3();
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
            (_ctx.CameraController != null && _ctx.CameraController.CurrentBody == this);
    }

    // Keep the full interpolation precision until the eye and the vehicle
    // are in the same local frame. At GEO one float step can be several metres.
    internal double3 RenderPositionDouble
    {
        get
        {
            if (ShouldInterpolateRenderedPosition()) return GetInterpolatedPhysicsPosition();
            var current = transform.position;
            // A placed or edited model can lead the physics state until commit.
            return current.Equals(state.position.ToVector3()) ? state.position : current.ToDouble3();
        }
    }

    private double3 GetInterpolatedPhysicsPosition()
    {
        double alpha = Time.fixedDeltaTime > 1e-6f
            ? math.saturate((Time.timeAsDouble - Time.fixedTimeAsDouble) / Time.fixedDeltaTime)
            : 1;

        return math.lerp(_previousPhysicsPosition, _currentPhysicsPosition, alpha);
    }

    internal void StopThrust() => isThrusting = false;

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

    // Replacing motion must not replace spacecraft configuration or fuel.
    // Live propagation and predictions read those from the same body.
    public struct OrbitalState
    {
        public double3 position;
        public double3 velocity;
        public Vector3 force;

        public OrbitalState(double3 position, double3 velocity, Vector3 force = default)
        {
            this.position = position;
            this.velocity = velocity;
            this.force = force;
        }
    }
}
