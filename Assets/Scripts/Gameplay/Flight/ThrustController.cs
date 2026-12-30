using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Serialization;

/// <summary>
/// Handles manual thrust and the selected spacecraft's audio, exhaust and warp limit.
/// The physics stepper runs scheduled commands directly from each spacecraft.
/// </summary>
[DefaultExecutionOrder(-100)]
public class ThrustController : MonoBehaviour
{
    [Header("Thrust Settings")]
    [FormerlySerializedAs("maxForwardThrustMagnitude"), SerializeField, HideInInspector]
    private float legacyThrustKilonewtons = 10f;
    [FormerlySerializedAs("thrustPowerScale"), SerializeField, HideInInspector]
    private float legacyThrustScale = 1f;
    [SerializeField, Min(0.01f)] private float maxThrustTimeScale = 30f;

    /// <summary>
    /// Migration defaults only. Runtime burns read the target body's propulsion settings.
    /// </summary>
    public float LegacyDefaultThrustNewtons => legacyThrustKilonewtons * SimulationUnits.MetersPerKilometer;
    public float LegacyDefaultThrustScale => legacyThrustScale;

    [Header("Visual Feedback")]
    public ParticleSystem thrustParticles;

    [SerializeField, Min(0f)] float backOffset = 0.1f;

    [Header("References - Scripts")]
    public CameraController cameraController;
    public TrajectoryRenderer trajectoryRenderer;
    private TutorialController tutorialController;
    private TimeController timeController;

    private NBody manualBody;
    private ManeuverNode displayedBurn;

    private Vector3 burnVCache = Vector3.right;
    private Vector3 burnHCache = Vector3.up;

    [Header("Thrust Configs")]
    private bool thrustStopped = false;
    private NBody thrustParticlesParentBody;
    private Vector3 thrustParticlesBaseScale = Vector3.one;
    private bool thrustTimeScaleLimitHeld;

    private SimContext ctx;

    internal bool IsPresentingThrust => manualBody != null || displayedBurn != null;
    internal bool IsShowingScheduledBurn => displayedBurn != null;

    public void Initialize(SimContext ctx)
    {
        this.ctx = ctx;
        this.cameraController = ctx.CameraController;
        this.trajectoryRenderer = ctx.TrajectoryRenderer;
        this.tutorialController = ctx.TutorialController;
        this.timeController = ctx.TimeController;

        if (thrustParticles == null)
        {
            GameObject thrustParticleObject = GameObject.Find("Particle System");
            thrustParticles = thrustParticleObject != null
                ? thrustParticleObject.GetComponent<ParticleSystem>()
                : null;

            if (thrustParticles == null)
            {
                Debug.LogError("ThrustController: No Particle System found in the scene!");
                return;
            }
        }

        thrustParticles.transform.SetParent(null, true);
        thrustParticlesBaseScale = thrustParticles.transform.localScale;

        var main = thrustParticles.main;
        main.useUnscaledTime = true;
        main.simulationSpace = ParticleSystemSimulationSpace.Local;

        thrustParticles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        thrustParticles.Clear(true);
    }

    private void OnDisable() => StopManualThrustAndEffects();

    private void OnEnable()
    {
        if (ctx?.ManeuverNodeManager?.TrackedBurnInProgress == true)
            ShowScheduledBurn(ctx.ManeuverNodeManager.CurrentNode);
    }

    private void FixedUpdate()
    {
        if (displayedBurn != null)
        {
            var ship = displayedBurn.targetBody;
            if (!ship || !ship.IsExecutingScheduledBurn || ship.NextCommand != displayedBurn)
                ShowScheduledBurn(null);
            else
                UpdateThrustParticleSystem(ship, ResolveBurnDirection(ship));
            return;
        }
        if (manualBody == null) return;
        if (!manualBody.HasUsableThrust || cameraController?.CurrentBody != manualBody ||
            ctx?.CanUplink(manualBody) == false)
        {
            StopManualThrustAndEffects();
            return;
        }
        ApplyThrust(manualBody, manualBody.transform.forward);
    }

    private Vector3 ResolveBurnDirection(NBody ship)
    {
        var bodyService = ctx != null ? ctx.BodyService : null;
        var central = bodyService != null ? bodyService.CentralBody : null;
        Vector3 center = central != null ? central.transform.position : Vector3.zero;

        Vector3 pos = ship.state.position.ToVector3();
        Vector3 vel = ship.state.velocity.ToVector3();

        if (displayedBurn.usesVectorDirection && displayedBurn.vectorDirectionWorld.sqrMagnitude > 1e-8f)
            return displayedBurn.vectorDirectionWorld.normalized;
        return AttitudeMath.ComputeBurnDirection(
            displayedBurn.burnType,
            pos,
            vel,
            center,
            ref burnVCache,
            ref burnHCache
        );
    }

    private void StopThrustVisuals()
    {
        if (!thrustParticles) return;

        thrustParticles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        thrustParticles.Clear(true);
        thrustStopped = true;
        thrustParticlesParentBody = null;
        thrustParticles.transform.SetParent(null, true);
        thrustParticles.transform.localScale = thrustParticlesBaseScale;
    }

    public void ApplyThrust(
        NBody targetBody,
        Vector3 thrustDirection,
        float rampedThrustFactor = 1f
    )
    {
        if (ctx?.IsMissionReview == true || targetBody == null || targetBody.isCentralBody || !targetBody.HasUsableThrust ||
            !float.IsFinite(rampedThrustFactor) || rampedThrustFactor <= 0f) return;

        Vector3 adjustedThrustDirection = thrustDirection.normalized;
        if (!float.IsFinite(thrustDirection.x) || !float.IsFinite(thrustDirection.y) ||
            !float.IsFinite(thrustDirection.z) || adjustedThrustDirection == Vector3.zero)
        {
            Debug.LogWarning($"[ThrustController] Invalid thrust direction: {thrustDirection}");
            return;
        }

        float scaledMagnitude = SimulationUnits.ForceNewtonsToWorld(targetBody.EffectiveThrustNewtons * rampedThrustFactor);
        if (!float.IsFinite(scaledMagnitude) || scaledMagnitude <= 0f) return;

        Vector3 F = adjustedThrustDirection * scaledMagnitude;

        targetBody.AddForce(F);
        ctx?.ConstellationRegistry?.MarkDepartedIdeal(targetBody);

        UpdateThrustParticleSystem(targetBody, adjustedThrustDirection);
        trajectoryRenderer?.RequestPredictionRefresh();

        if (tutorialController != null && tutorialController.inTutorialMode)
        {
            tutorialController.hasAppliedThrust = true;
        }
    }


    private void PositionExhaust(ParticleSystem jet,NBody targetBody,Vector3 thrustDirection)
    {
        Vector3 exhaustDirection = -thrustDirection.normalized;

        Vector3 worldPosition = targetBody.transform.position + exhaustDirection * backOffset;
        Vector3 worldUp = Mathf.Abs(Vector3.Dot(exhaustDirection, targetBody.transform.up)) > 0.98f
            ? Vector3.forward
            : targetBody.transform.up;
        if (Mathf.Abs(Vector3.Dot(exhaustDirection,worldUp))>.98f) worldUp=Vector3.right;
        jet.transform.SetPositionAndRotation(worldPosition,Quaternion.LookRotation(exhaustDirection,worldUp));
    }

    private void UpdateThrustParticleSystem(NBody targetBody, Vector3 thrustDirection)
    {
        if (!thrustParticles || !targetBody || !float.IsFinite(thrustDirection.sqrMagnitude) ||
            thrustDirection.sqrMagnitude<1e-10f) return;
        if (thrustParticlesParentBody != targetBody)
        {
            thrustParticles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            thrustParticles.Clear(true);
            thrustParticles.transform.SetParent(targetBody.transform, true);
            thrustParticles.transform.localScale = thrustParticlesBaseScale;
            thrustParticlesParentBody = targetBody;
            thrustStopped = true;
        }

        PositionExhaust(thrustParticles,targetBody,thrustDirection);

        if (!thrustParticles.isPlaying || thrustStopped)
        {
            thrustParticles.Clear(true);
            thrustParticles.Play();
            thrustStopped = false;
        }
    }

    // This callback can run twice within one physics tick for very short burns.
    // Releasing the effects must never clear the scheduled thrust or steering.
    internal void ShowScheduledBurn(ManeuverNode node)
    {
        if (displayedBurn == node) return;
        if (node != null && (!isActiveAndEnabled || ctx?.IsMissionReview == true)) return;
        displayedBurn = node;
        RefreshEffects();
    }

    private void RefreshEffects()
    {
        bool active = IsPresentingThrust;
        if (active) EnsureThrustTimeScaleLimit();
        else
        {
            ReleaseThrustTimeScaleLimit();
            StopThrustVisuals();
        }
        ctx?.RocketThrustAudio?.SetThrustActive(active);
        ctx?.UIRoot?.RefreshFlightUi();
    }

    internal void StopManualThrustAndEffects()
    {
        if (!IsPresentingThrust) return;
        if (manualBody != null)
        {
            var body = manualBody;
            manualBody = null;
            body.ThrustChanged -= OnManualThrustChanged;
            if (ctx != null) ctx.Uplinks.BeforeNextSlice -= RecheckManualContact;
            body.state.force = Vector3.zero;
            if (body.isThrusting) body.StopThrust();
        }
        displayedBurn = null;
        RefreshEffects();
    }

    private void OnManualThrustChanged(NBody body)
    {
        if (!body.isThrusting) StopManualThrustAndEffects();
    }

    public void StartForwardThrust()
    {
        var ship = cameraController?.CurrentBody;
        if (IsPresentingThrust || timeController?.ActiveTimeScale == 0 || ctx?.IsMissionReview == true ||
            !ship || ship.NextCommand != null ||
            !ship.HasUsableThrust || ctx?.CanUplink(ship) == false)
        {
            EventSystem.current?.SetSelectedGameObject(null);
            return;
        }
        manualBody = ship;
        ship.ThrustChanged += OnManualThrustChanged;
        if (ctx != null) ctx.Uplinks.BeforeNextSlice += RecheckManualContact;
        ship.isThrusting = true;
        RefreshEffects();
    }

    public void StopForwardThrust()
    {
        if (manualBody != null) StopManualThrustAndEffects();
        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void EnsureThrustTimeScaleLimit()
    {
        if (thrustTimeScaleLimitHeld)
            return;

        timeController?.BeginTemporaryMaxTimeScale(maxThrustTimeScale);
        thrustTimeScaleLimitHeld = true;
    }

    private void ReleaseThrustTimeScaleLimit()
    {
        if (!thrustTimeScaleLimitHeld)
            return;

        thrustTimeScaleLimitHeld = false;
        timeController?.EndTemporaryMaxTimeScale();
    }

    private void RecheckManualContact()
    {
        if (manualBody != null && ctx?.CanUplink(manualBody) == false)
            StopManualThrustAndEffects();
    }
}
