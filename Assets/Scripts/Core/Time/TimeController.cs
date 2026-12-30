using TMPro;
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
    internal bool Paused => isPaused;
    internal bool CanTogglePause => !planningHold && bodyRuntimeCoordinator?.IsTrackedSpacecraftThrusting != true;
    internal float RequestedScale => previousTimeScale;

    public bool IsPlanningHeld => planningHold;
    public float ActiveTimeScale => isPaused || planningHold ? 0f : previousTimeScale;
    public float SimulationStepSeconds => BaseFixedDeltaTime * previousTimeScale;

    public void Initialize(SimContext ctx)
    {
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
        if (planningHold) return;
        if (EventSystem.current != null &&
            EventSystem.current.currentSelectedGameObject != null &&
            EventSystem.current.currentSelectedGameObject.GetComponent<TMP_InputField>() != null)
        {
            return;
        }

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
        // A deliberate warp change during thrust supersedes the pre-burn setting.
        hasTemporaryTimeScaleRestoreValue = false;
        ApplyTimeScale(scale);
    }

    private static bool ValidScale(float scale) => float.IsFinite(scale) && scale >= MinWarp;

    private void ApplyTimeScale(float scale)
    {
        scale = Mathf.Min(scale, EffectiveMaxTimeScale);
        previousTimeScale = scale;

        if (!isPaused && !planningHold)
        {
            float unityScale = Mathf.Min(scale, MaxUnityTimeScale);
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
