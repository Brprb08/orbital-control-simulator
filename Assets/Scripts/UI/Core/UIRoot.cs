using UnityEngine;
using UnityEngine.EventSystems;

public class UIRoot : MonoBehaviour
{
    [SerializeField] private UIReferences refs;
    [SerializeField] private NBodyVectorOverlayController vectorOverlayController;

    private SimContext ctx;
    private ICameraTracker cameraTracker;
    private ObjectPlacementManager objectPlacementManager;
    private TutorialController tutorialController;

    private TimeUI timeUI;
    private TrajectoryUI trajectoryUI;
    private InstructionsUIController instructionsUI;
    private VectorOverlayUIController vectorUI;
    private TutorialUIController tutorialUI;
    private PlacementUIController placementUI;
    private FlightUIController flightUI;
    private CameraModeUIController cameraModeUI;

    public TimeUI TimeUI => timeUI;
    public TrajectoryUI TrajectoryUI => trajectoryUI;
    public InstructionsUIController InstructionsUI => instructionsUI;
    public VectorOverlayUIController VectorUI => vectorUI;
    public TutorialUIController TutorialUI => tutorialUI;
    public PlacementUIController PlacementUI => placementUI;
    public FlightUIController FlightUI => flightUI;
    public CameraModeUIController CameraModeUI => cameraModeUI;
    public UIReferences References => refs;

    private bool initialized;
    private bool gameplayVisible = true;

    // Earth view during manual placement still belongs to the Free Cam workflow.
    public readonly struct Visibility
    {
        public readonly bool Free, Manual, Gameplay, Navigation, Flight, Placement, BurnActive;

        public Visibility(CameraMode mode, bool manual, bool gameplay, bool rendezvous, bool burnActive)
        {
            Free = mode == CameraMode.Free;
            Manual = Free && manual;
            Gameplay = gameplay;
            Navigation = gameplay && !rendezvous;
            Flight = Navigation && !Free;
            Placement = Navigation && Free;
            BurnActive = burnActive;
        }
    }

    public void Initialize(SimContext ctx)
    {
        if (initialized) return;
        initialized = true;

        this.ctx = ctx;
        cameraTracker = ctx.CameraTracker;
        objectPlacementManager = ctx.ObjectPlacementManager;
        tutorialController = ctx.TutorialController;

        timeUI = new TimeUI(refs);

        trajectoryUI = new TrajectoryUI(refs);
        trajectoryUI.Initialize();

        instructionsUI = new InstructionsUIController(refs, initialVisible: false);
        instructionsUI.Initialize();

        vectorUI = new VectorOverlayUIController(refs, vectorOverlayController);
        vectorUI.Initialize();

        tutorialUI = new TutorialUIController(refs, tutorialController);
        tutorialUI.Initialize();

        placementUI = new PlacementUIController(refs, objectPlacementManager);
        placementUI.Initialize();

        flightUI = new FlightUIController(refs, ctx, RefreshAll);
        flightUI.Initialize();

        cameraModeUI = new CameraModeUIController(refs);

        BindButtons();
        BindCameraEvents();
        RefreshAll();
    }

    public void RefreshAllUi()
    {
        RefreshAll();
    }

    private void LateUpdate()
    {
        flightUI?.Tick();
    }

    private void OnDestroy()
    {
        UnbindCameraEvents();
        UnbindButtons();

        timeUI?.Dispose();
        trajectoryUI?.Dispose();
        flightUI?.Dispose();
    }

    private void BindButtons()
    {
        if (refs.freeCamButton != null)
            refs.freeCamButton.onClick.AddListener(OnFreeCamPressed);

        if (refs.trackCamButton != null)
            refs.trackCamButton.onClick.AddListener(OnTrackCamPressed);

        if (refs.instructionsButton != null)
            refs.instructionsButton.onClick.AddListener(OnInstructionsPressed);

        if (refs.placementModeButton != null)
            refs.placementModeButton.onClick.AddListener(OnPlacementModePressed);

        if (refs.placeConstellationObjectButton != null)
            refs.placeConstellationObjectButton.onClick.AddListener(OnPlaceConstellationPressed);

        if (refs.burnControlButton != null)
            refs.burnControlButton.onClick.AddListener(OnBurnModePressed);

        if (refs.vectorToggleButton != null)
            refs.vectorToggleButton.onClick.AddListener(OnVectorTogglePressed);

        if (refs.skipButton != null)
            refs.skipButton.onClick.AddListener(OnSkipTutorialPressed);
    }

    private void UnbindButtons()
    {
        if (refs.freeCamButton != null)
            refs.freeCamButton.onClick.RemoveListener(OnFreeCamPressed);

        if (refs.trackCamButton != null)
            refs.trackCamButton.onClick.RemoveListener(OnTrackCamPressed);

        if (refs.instructionsButton != null)
            refs.instructionsButton.onClick.RemoveListener(OnInstructionsPressed);

        if (refs.placementModeButton != null)
            refs.placementModeButton.onClick.RemoveListener(OnPlacementModePressed);

        if (refs.placeConstellationObjectButton != null)
            refs.placeConstellationObjectButton.onClick.RemoveListener(OnPlaceConstellationPressed);

        if (refs.burnControlButton != null)
            refs.burnControlButton.onClick.RemoveListener(OnBurnModePressed);

        if (refs.vectorToggleButton != null)
            refs.vectorToggleButton.onClick.RemoveListener(OnVectorTogglePressed);

        if (refs.skipButton != null)
            refs.skipButton.onClick.RemoveListener(OnSkipTutorialPressed);
    }

    private void BindCameraEvents()
    {
        if (cameraTracker == null) return;

        cameraTracker.OnModeChanged += HandleModeChanged;
        cameraTracker.OnTrackedBodyChanged += HandleTrackedBodyChanged;
        cameraTracker.OnTrackedPlaceholderChanged += HandleTrackedPlaceholderChanged;
    }

    private void UnbindCameraEvents()
    {
        if (cameraTracker == null) return;

        cameraTracker.OnModeChanged -= HandleModeChanged;
        cameraTracker.OnTrackedBodyChanged -= HandleTrackedBodyChanged;
        cameraTracker.OnTrackedPlaceholderChanged -= HandleTrackedPlaceholderChanged;
    }

    private void HandleModeChanged(CameraMode mode)
    {
        // A return to Free Cam starts a fresh placement session. Clear stale
        // results once on the transition, not on ordinary UI refreshes/errors.
        bool manualPlacementActive = ctx?.PendingVelocityPlacementController != null &&
                                     ctx.PendingVelocityPlacementController.IsManualVelocityPlacementActive;
        if (mode == CameraMode.Free && !manualPlacementActive && refs.feedbackText != null)
            refs.feedbackText.text = string.Empty;

        RefreshAll();
    }

    private void HandleTrackedBodyChanged(NBody _)
    {
        cameraModeUI?.HandleTrackedBodyChanged(cameraTracker);
        RefreshAll();
    }

    private void HandleTrackedPlaceholderChanged(Transform _)
    {
        RefreshAll();
    }

    private Visibility CurrentView() => new Visibility(cameraTracker.Mode,
        ctx.PendingVelocityPlacementController != null && ctx.PendingVelocityPlacementController.IsManualVelocityPlacementActive,
        gameplayVisible, flightUI.Rendezvous.IsModeActive,
        ctx.ThrustController != null && ctx.ThrustController.IsNodeBurnActive);

    private void RefreshAll()
    {
        if (cameraTracker == null || cameraModeUI == null) return;

        var view = CurrentView();
        cameraModeUI.Apply(cameraTracker, view, ctx.ConstellationRegistry);
        placementUI.Apply(view);
        ctx.ManualVelocityPlacementUIController?.SetVelocityControlsVisible(view.Placement && view.Manual);
        tutorialUI.Apply();
        vectorUI.Apply(cameraTracker.Mode);
        ApplyFlightControls(view);
    }

    public void RefreshFlightUi()
    {
        if (cameraTracker != null && cameraModeUI != null)
            ApplyFlightControls(CurrentView());
    }

    private void ApplyFlightControls(Visibility view)
    {
        flightUI.Apply(view);
        UIHelpers.SetInteractable(refs.freeCamButton, view.Flight && !view.BurnActive);
        UIHelpers.SetInteractable(refs.trackCamButton, view.Placement && !view.Manual && !view.BurnActive);
        timeUI.SetPauseButtonInteractable(!view.BurnActive && ctx.TimeController?.IsPlanningHeld != true);
        ctx.BodyDropdownManager?.SetInteractable(!view.BurnActive);
        ctx.ManeuverNodeManager?.SetSetupNodeButtonInteractable(!view.BurnActive);
    }

    private void OnFreeCamPressed()
    {
        if (ctx != null && ctx.ThrustController != null && ctx.ThrustController.IsNodeBurnActive)
        {
            EventSystem.current?.SetSelectedGameObject(null);
            return;
        }

        if (ctx != null && ctx.ManeuverNodeManager != null && ctx.ManeuverNodeManager.HasNode)
            ctx.ManeuverNodeManager.ClearNode();

        cameraTracker?.BreakToFreeCam();
        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void OnTrackCamPressed()
    {
        cameraTracker?.ReturnToTracking();
        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void OnInstructionsPressed()
    {
        tutorialUI?.ToggleTutorial();
        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void OnPlacementModePressed()
    {
        placementUI?.CyclePlacementMode();

        if (cameraTracker != null && cameraTracker.Mode == CameraMode.Free)
            objectPlacementManager?.ClearAllFields();

        RefreshAll();

        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void OnPlaceConstellationPressed()
    {
        objectPlacementManager?.PlaceConstellation();
        RefreshAll();
        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void OnBurnModePressed()
    {
        flightUI?.ToggleBurnMode();
        RefreshFlightUi();
        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void OnVectorTogglePressed()
    {
        vectorUI?.Toggle();
        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void OnSkipTutorialPressed()
    {
        tutorialUI?.MinimizeTutorial();
        EventSystem.current?.SetSelectedGameObject(null);
    }

    // PLACEMENT
    public void SetPlacementButtonsLocked(bool locked)
    {
        if (refs.placementModeButton != null)
            refs.placementModeButton.interactable = !locked;

        if (refs.randomSatelliteButton != null)
            refs.randomSatelliteButton.interactable = !locked;
    }

    public void SetTrackCamButtonInteractable(bool interactable)
    {
        if (refs.trackCamButton != null)
            refs.trackCamButton.interactable = interactable;
    }

    public void EnterTrackingMode()
    {
        cameraTracker?.ReturnToTracking();
        EventSystem.current?.SetSelectedGameObject(null);
    }

    // TIME CONTROLS
    public void SetGameplayUiVisibleForPause(bool show)
    {
        if (gameplayVisible == show) return;
        gameplayVisible = show;
        flightUI?.Rendezvous.SetGameplayVisible(show);
        RefreshAll();
    }
}
