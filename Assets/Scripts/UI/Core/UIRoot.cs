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
    private UnityEngine.UI.Button displayButton;
    private bool displayExpanded = true;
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

    private readonly ButtonBindings buttons = new();
    private bool initialized;
    private bool gameplayVisible = true;

    // Earth view during manual placement still belongs to the Free Cam workflow.
    public readonly struct Visibility
    {
        public readonly bool Free, Manual, Gameplay, Navigation, Flight, Placement, BurnActive;

        public Visibility(CameraMode mode, bool manual, bool gameplay, bool rendezvous, bool burnActive, bool review = false)
        {
            Free = mode == CameraMode.Free;
            Manual = Free && manual;
            Gameplay = gameplay;
            Navigation = gameplay && !rendezvous && !review;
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

        timeUI = new TimeUI(refs.timeControls);

        trajectoryUI = new TrajectoryUI(refs.trajectory);
        trajectoryUI.Initialize();

        instructionsUI = new InstructionsUIController(refs.tutorial, initialVisible: false);
        instructionsUI.Initialize();

        vectorUI = new VectorOverlayUIController(refs.trajectory, vectorOverlayController);
        vectorUI.Initialize();

        tutorialUI = new TutorialUIController(refs.tutorial, tutorialController);
        tutorialUI.Initialize();

        placementUI = new PlacementUIController(refs.placement, objectPlacementManager);
        placementUI.Initialize();

        flightUI = new FlightUIController(refs, ctx, RefreshAll);
        flightUI.Initialize();

        var attitude = FlightHud.ApplyLayout(refs);
        flightUI.SetAttitudeButton(attitude);
        displayButton = FlightHud.DisplayButton(refs);
        buttons.Bind(displayButton, () =>
        {
            displayExpanded = !displayExpanded;
            ApplyDisplayControls(CurrentView());
            EventSystem.current?.SetSelectedGameObject(null);
        });
        buttons.Bind(attitude, () =>
        {
            flightUI.SelectPanel(FlightUIController.ThrustUiMode.FreeThrust);
            RefreshFlightUi();
            EventSystem.current?.SetSelectedGameObject(null);
        });
        buttons.Bind(refs.engine.enginePanelButton, RefreshFlightUi);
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
        buttons.Clear();

        timeUI?.Dispose();
        trajectoryUI?.Dispose();
        flightUI?.Dispose();
    }

    private void BindButtons()
    {
        buttons.Bind(refs.navigation.freeCamButton, OnFreeCamPressed);
        buttons.Bind(refs.navigation.trackCamButton, OnTrackCamPressed);
        buttons.Bind(refs.tutorial.instructionsButton, OnInstructionsPressed);
        buttons.Bind(refs.placement.placementModeButton, OnPlacementModePressed);
        buttons.Bind(refs.placement.placeConstellationObjectButton, OnPlaceConstellationPressed);
        buttons.Bind(refs.flight.burnControlButton, OnBurnModePressed);
        buttons.Bind(refs.trajectory.vectorToggleButton, OnVectorTogglePressed);
        buttons.Bind(refs.tutorial.skipButton, OnSkipTutorialPressed);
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
        if (mode == CameraMode.Free && !manualPlacementActive && refs.placement.feedbackText != null)
            refs.placement.feedbackText.text = string.Empty;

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
        ctx.ThrustController != null && ctx.ThrustController.IsNodeBurnActive, ctx.IsMissionReview);

    private void RefreshAll()
    {
        if (cameraTracker == null || cameraModeUI == null) return;

        var view = CurrentView();
        cameraModeUI.Apply(cameraTracker, view, ctx.ConstellationRegistry);
        placementUI.Apply(view);
        ctx.ManualVelocityPlacementUIController?.SetVelocityControlsVisible(view.Placement && view.Manual);
        tutorialUI.Apply();
        vectorUI.RefreshLabel();
        ApplyDisplayControls(view);
        ApplyFlightControls(view);
    }

    private void ApplyDisplayControls(Visibility view)
    {
        bool available = view.Gameplay && !view.Free;
        displayButton.gameObject.SetActive(available);
        var label = displayButton.GetComponentInChildren<TMPro.TMP_Text>(true);
        if (label) label.text = displayExpanded ? "Hide display tools" : "Show display tools";
        UIHelpers.SetActive(refs.trajectory.toggleOptionsPanel, available && displayExpanded);
        UIHelpers.SetActive(refs.trajectory.vectorToggleButton?.gameObject, available && displayExpanded);
    }

    public void RefreshFlightUi()
    {
        if (cameraTracker != null && cameraModeUI != null)
            ApplyFlightControls(CurrentView());
    }

    private void ApplyFlightControls(Visibility view)
    {
        flightUI.Apply(view);
        tutorialController?.SetRightSide(flightUI.Rendezvous.IsModeActive ||
            (refs.flight.maneuverNodePanel && refs.flight.maneuverNodePanel.activeSelf));
        if (ctx.IsMission)
        {
            UIHelpers.SetActive(refs.navigation.cameraControls, false);
            UIHelpers.SetActive(refs.navigation.removeSatellite?.gameObject, false);
            UIHelpers.SetActive(refs.navigation.trackedSatellites?.gameObject, false);
            UIHelpers.SetActive(refs.rendezvous.rendezvousPanelButton?.gameObject, false);
        }
        UIHelpers.SetInteractable(refs.navigation.freeCamButton, view.Flight && !view.BurnActive);
        UIHelpers.SetInteractable(refs.navigation.trackCamButton, view.Placement && !view.Manual && !view.BurnActive);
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

        var nodes = ctx?.ManeuverNodeManager;
        if (nodes != null && nodes.HasNode)
        {
            nodes.uiController?.ShowTrackingLockedFeedback();
            EventSystem.current?.SetSelectedGameObject(null);
            return;
        }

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
        flightUI?.SelectPanel(FlightUIController.ThrustUiMode.ManeuverNodes);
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
        if (refs.placement.placementModeButton != null)
            refs.placement.placementModeButton.interactable = !locked;

        if (refs.placement.randomSatelliteButton != null)
            refs.placement.randomSatelliteButton.interactable = !locked;
    }

    public void SetTrackCamButtonInteractable(bool interactable)
    {
        if (refs.navigation.trackCamButton != null)
            refs.navigation.trackCamButton.interactable = interactable;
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
