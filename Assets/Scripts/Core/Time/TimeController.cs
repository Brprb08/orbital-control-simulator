using UnityEngine;
using UnityEngine.EventSystems;

public class TimeController : MonoBehaviour
{
    private const float BaseFixedDeltaTime = BodyRuntimeCoordinator.BaseSimulationStep;
    // The editor rejects Time.timeScale above 100; the physics step carries extra warp.
    private const float MaxUnityTimeScale = 100f;

    [SerializeField] private UIRoot uiRoot;
    [SerializeField] private CameraController cameraController;

    [Header("Pause State")]
    private bool isPaused = false;
    private float previousTimeScale = 1.0f;

    private TutorialController tutorialController;
    private BodyRuntimeCoordinator bodyRuntimeCoordinator;
    private BodyService bodyService;
    private TimeUI timeUI;
    public const float MaxWarp = 2500f;
    public const float MinWarp = .0001f;
    private float satelliteMaxTimeScale = MaxWarp;
    private bool temporaryMaxTimeScaleActive;
    private float temporaryMaxTimeScale = float.PositiveInfinity;
    private float temporaryTimeScaleRestoreValue = 1f;
    private bool hasTemporaryTimeScaleRestoreValue;
    private bool planningHold;
    private SimContext context;
    internal CoastStop Destination { get; private set; }
    internal event System.Action<CoastStop> Arrived;
    internal bool Paused => isPaused;
    internal bool CanTogglePause => !planningHold && bodyRuntimeCoordinator?.IsTrackedSpacecraftThrusting != true;
    internal float RequestedScale => previousTimeScale;
    // A coast is a transient navigation action. Never restore its warp without its stop.
    internal float SavedScale => Destination == null ? previousTimeScale : 1f;

    public bool IsPlanningHeld => planningHold;
    public float ActiveTimeScale => isPaused || planningHold ? 0f : previousTimeScale;
    public float SimulationStepSeconds => BaseFixedDeltaTime * previousTimeScale;

    public void Initialize(SimContext ctx)
    {
        CancelWarp();
        context = ctx;
        if (bodyService != null)
            bodyService.MembershipChanged -= OnBodyMembershipChanged;

        bodyRuntimeCoordinator = ctx.BodyRuntimeCoordinator;
        tutorialController = ctx.TutorialController;
        bodyService = ctx.BodyService;

        if (cameraController == null)
            cameraController = ctx.CameraController;

        if (uiRoot == null)
            uiRoot = ctx.UIRoot;

        var controls = uiRoot != null ? uiRoot.TimeUI : null;
        if (timeUI != controls) timeUI?.Dispose();
        timeUI = controls;
        timeUI?.Initialize(OnTimeScaleChanged, TogglePause);

        if (bodyService != null)
            bodyService.MembershipChanged += OnBodyMembershipChanged;
        OnBodyMembershipChanged();
        ApplyTimeScale(previousTimeScale);
        if (isPaused || planningHold)
        {
            Time.timeScale = 0f;
            timeUI?.SetPausedLabel();
        }
        timeUI?.SetSliderInteractable(!isPaused && !planningHold);
        timeUI?.SetPauseButtonInteractable(CanTogglePause);
        timeUI?.SetPauseButtonText(isPaused);
        timeUI?.SetThrustLimitVisible(temporaryMaxTimeScaleActive && hasTemporaryTimeScaleRestoreValue);

        Application.targetFrameRate = 60;
    }

    private void OnDestroy()
    {
        ClearDestination();
        timeUI?.Dispose();
        if (bodyService != null)
            bodyService.MembershipChanged -= OnBodyMembershipChanged;
    }

    public static float MaxTimeScaleForSatelliteCount(int satelliteCount)
    {
        // Dense fleets spend more time subdividing potential close approaches.
        if (satelliteCount <= 100) return MaxWarp;
        if (satelliteCount <= 250) return 2000f;
        if (satelliteCount <= 500) return 1000f;
        return 500f;
    }

    private void OnBodyMembershipChanged()
    {
        satelliteMaxTimeScale = MaxTimeScaleForSatelliteCount(bodyService?.SatelliteCount ?? 0);
        float allowedMax = EffectiveMaxTimeScale;
        if (previousTimeScale > allowedMax)
            ApplyTimeScale(allowedMax);

        timeUI?.SetMaxTimeScale(allowedMax);
    }

    internal float EffectiveMaxTimeScale => temporaryMaxTimeScaleActive
        ? Mathf.Min(satelliteMaxTimeScale, temporaryMaxTimeScale)
        : satelliteMaxTimeScale;

    private void Update()
    {
        if (planningHold || UIHelpers.EditingField) return;

        if (Input.GetKeyDown(KeyCode.R))
            SetTimeScale(1.0f);
    }

    public void OnTimeScaleChanged(float newTimeScale)
    {
        if (!ValidScale(newTimeScale)) return;
        SetTimeScale(newTimeScale);

        if (tutorialController != null && tutorialController.inTutorialMode)
            tutorialController.hasChangedTimeScale = true;
    }

    public void SetTimeScale(float scale)
    {
        if (!ValidScale(scale)) return;
        if (Destination != null || (previousTimeScale > 1 && scale == 1))
            uiRoot?.RequestFlightSample();
        ClearDestination();
        // A deliberate warp change during thrust supersedes the pre-burn setting.
        hasTemporaryTimeScaleRestoreValue = false;
        ApplyTimeScale(scale);
    }

    internal bool WarpTo(CoastStop destination)
    {
        if (destination == null || context == null || !CanTogglePause || !destination.StillValid(context) ||
            !double.IsFinite(destination.At) || CoastStop.Reached(destination.At, bodyRuntimeCoordinator.SimulationTimeSeconds) ||
            context.ManeuverNodeManager?.EditingNode?.isFinalized == false) return false;

        ClearDestination();
        Destination = destination;
        hasTemporaryTimeScaleRestoreValue = false;
        ApplyTimeScale(EffectiveMaxTimeScale);
        destination.WatchRadio(context.GroundControl ? context.Uplinks : null);
        destination.Body.FlightConfigurationChanged += CancelChangedCoast;
        if (destination.Other) destination.Other.FlightConfigurationChanged += CancelChangedCoast;
        if (isPaused) Resume();
        timeUI?.SetEventWarpLabel();
        return true;
    }

    private void CancelChangedCoast(NBody _) => CancelWarp();

    private void ClearDestination()
    {
        if (Destination == null) return;
        if (Destination.Body) Destination.Body.FlightConfigurationChanged -= CancelChangedCoast;
        if (Destination.Other) Destination.Other.FlightConfigurationChanged -= CancelChangedCoast;
        Destination = null;
    }

    private void CancelWarp()
    {
        if (Destination != null) SetTimeScale(1);
    }

    // The slider's fleet cap keeps interactive frames short. Event warp
    // already yields on a wall-clock budget. Use the same 50 s ceiling as
    // a small fleet, with full subdivision for power, impacts and contacts.
    internal float EventStepSeconds => temporaryMaxTimeScaleActive || context.Uplinks.Active
        ? SimulationStepSeconds : BaseFixedDeltaTime * MaxWarp;

    internal double NextPhysicsStep()
    {
        if (Destination == null) return SimulationStepSeconds;
        if (!Destination.StillValid(context))
        {
            CancelWarp();
            return SimulationStepSeconds;
        }
        // A forecast can put the start of the warning window between warp
        // ticks. Keep the entire warning lead available to the operator.
        double until = System.Math.Min(Destination.At, context.Approaches?.NextWarningTime ?? double.PositiveInfinity);
        double remaining = until - bodyRuntimeCoordinator.SimulationTimeSeconds;
        return System.Math.Clamp(remaining, 0, EventStepSeconds);
    }

    internal void CheckArrival(CoastStop stepped = null)
    {
        // An accepted engine change invalidates the original route during
        // delivery. The receipt remains a valid reason to end warp.
        var stop = stepped?.Receipt != null ? stepped : Destination;
        if (stop == null) return;
        if (stop.Receipt == null)
        {
            if (!stop.StillValid(context)) { CancelWarp(); return; }
            if (!CoastStop.Reached(stop.At, bodyRuntimeCoordinator.SimulationTimeSeconds)) return;
        }
        else if (context.IsMissionReview || stop.Body != context.CameraTracker.CurrentBody)
        {
            CancelWarp();
            return;
        }
        CancelWarp();
        if (!CanTogglePause) return;
        Arrived?.Invoke(stop);
    }

    private static bool ValidScale(float scale) => float.IsFinite(scale) && scale >= MinWarp;

    private void ApplyTimeScale(float scale)
    {
        scale = Mathf.Min(scale, EffectiveMaxTimeScale);
        previousTimeScale = scale;

        if (!isPaused && !planningHold)
        {
            // Event warp runs its own ticks in Update. Scaling Unity as well
            // leaves up to two seconds in its fixed-step accumulator, which
            // would run immediately when the normal 20 ms step is restored.
            float unityScale = Destination == null ? Mathf.Min(scale, MaxUnityTimeScale) : 1f;
            Time.timeScale = unityScale;
            ApplyFixedDeltaTimeForScale(unityScale);
            timeUI?.SetTimeScaleText(scale);
        }

        timeUI?.SetSliderValue(scale);
    }

    // Keep the planning snapshot current without hiding the gameplay UI.
    public void BeginPlanningHold()
    {
        if (planningHold) return;
        CancelWarp();
        planningHold = true;
        Time.timeScale = 0f;
        timeUI?.SetSliderInteractable(false);
        timeUI?.SetPauseButtonInteractable(false);
        timeUI?.SetPausedLabel();
    }

    public void EndPlanningHold()
    {
        if (!planningHold) return;
        planningHold = false;
        timeUI?.SetSliderInteractable(!isPaused);
        timeUI?.SetPauseButtonInteractable(CanTogglePause);
        if (!isPaused) ApplyTimeScale(previousTimeScale);
    }

    public bool BeginTemporaryMaxTimeScale(float maxScale)
    {
        if (!ValidScale(maxScale))
            return false;

        CancelWarp();
        float currentScale = previousTimeScale;
        bool reducedTimeScale = currentScale > maxScale;

        if (!temporaryMaxTimeScaleActive)
        {
            temporaryTimeScaleRestoreValue = currentScale;
            hasTemporaryTimeScaleRestoreValue = reducedTimeScale;
            temporaryMaxTimeScale = maxScale;
            temporaryMaxTimeScaleActive = true;
        }
        else
        {
            temporaryMaxTimeScale = Mathf.Min(temporaryMaxTimeScale, maxScale);
        }

        if (reducedTimeScale)
        {
            ApplyTimeScale(maxScale);
            timeUI?.SetThrustLimitVisible(true);
        }

        timeUI?.SetMaxTimeScale(EffectiveMaxTimeScale);

        return reducedTimeScale;
    }

    public void EndTemporaryMaxTimeScale()
    {
        if (!temporaryMaxTimeScaleActive)
            return;

        bool shouldRestore = hasTemporaryTimeScaleRestoreValue;
        float restoreValue = temporaryTimeScaleRestoreValue;

        temporaryMaxTimeScaleActive = false;
        temporaryMaxTimeScale = float.PositiveInfinity;
        temporaryTimeScaleRestoreValue = 1f;
        hasTemporaryTimeScaleRestoreValue = false;

        timeUI?.SetMaxTimeScale(EffectiveMaxTimeScale);

        timeUI?.SetThrustLimitVisible(false);
        if (shouldRestore)
            ApplyTimeScale(restoreValue);
    }

    public void TogglePause()
    {
        if (!CanTogglePause)
        {
            EventSystem.current?.SetSelectedGameObject(null);
            return;
        }

        CancelWarp();
        if (isPaused) Resume();
        else Pause();

        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void Pause()
    {
        timeUI?.SetSliderInteractable(false);

        Time.timeScale = 0f;
        ApplyFixedDeltaTimeForScale(Mathf.Min(previousTimeScale, MaxUnityTimeScale));

        // Pause the physics clock. The planning tools stay available at this epoch.
        isPaused = true;
        uiRoot?.RefreshFlightUi();

        timeUI?.SetPausedLabel();
        timeUI?.SetPauseButtonText(true);
    }

    private void Resume()
    {
        timeUI?.SetSliderInteractable(true);

        isPaused = false;
        uiRoot?.RefreshFlightUi();
        timeUI?.SetPauseButtonText(false);
        ApplyTimeScale(previousTimeScale);
    }

    private static void ApplyFixedDeltaTimeForScale(float scale)
    {
        Time.fixedDeltaTime = BaseFixedDeltaTime * Mathf.Max(MinWarp, scale);
    }
}
