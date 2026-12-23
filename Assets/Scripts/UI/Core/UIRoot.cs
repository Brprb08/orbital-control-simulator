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
    private UnityEngine.UI.Button mapButton, editOrbitButton;
    private GroundTrackMap groundTrack;
    private UnityEngine.UI.Button commsButton, conesButton, findMember;
    private TMPro.TMP_Text coneCaption;
    private GlobeComms comms;
    internal bool HideCurrentOrbit => groundTrack?.HideCurrentOrbit == true;
    public bool GroundTrackOpen => groundTrack != null && groundTrack.IsOpen;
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
        mapButton = Instantiate(refs.flight.burnControlButton, refs.trajectory.toggleOptionsPanel.transform.parent);
        mapButton.name = "Btn_GroundTrack";
        FlightHud.Fit(mapButton, 224, 42, -270, 475);
        var mapLabel = mapButton.GetComponentInChildren<TMPro.TMP_Text>(true);
        if (mapLabel) mapLabel.text = "Ground Track   [M]";
        buttons.Bind(mapButton, ToggleMap);
        editOrbitButton = Instantiate(mapButton, mapButton.transform.parent);
        editOrbitButton.name = "Btn_EditOrbit";
        FlightHud.Fit(editOrbitButton, 174, 42, 222, 475);
        editOrbitButton.GetComponentInChildren<TMPro.TMP_Text>(true).text = "Edit Orbit";
        buttons.Bind(editOrbitButton, () =>
        {
            EnsureMap();
            groundTrack.OpenEditor(cameraTracker.CurrentBody);
        });
        conesButton = Instantiate(mapButton, mapButton.transform.parent);
        conesButton.name = "Btn_Cones";
        FlightHud.Fit(conesButton, 214, 42, 428, 475);
        findMember = Instantiate(mapButton, mapButton.transform.parent);
        findMember.name = "Btn_FindMember";
        FlightHud.Fit(findMember, 220, 38, 810, -139);
        findMember.GetComponentInChildren<TMPro.TMP_Text>(true).text = "Find satellite";
        buttons.Bind(findMember, () =>
        {
            EnsureMap();
            groundTrack.FindMember();
        });
        coneCaption = conesButton.GetComponentInChildren<TMPro.TMP_Text>(true);
        buttons.Bind(conesButton, CycleCones);
        commsButton = Instantiate(refs.flight.burnControlButton, mapButton.transform.parent);
        commsButton.name = "Btn_GlobeComms";
        FlightHud.Fit(commsButton, 224, 42, -506, 475);
        commsButton.gameObject.SetActive(false);
        buttons.Bind(commsButton, () =>
        {
            if (comms) comms.Cycle();
            EventSystem.current?.SetSelectedGameObject(null);
        });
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

    private void ToggleMap()
    {
        if (!GroundTrackOpen && (!mapButton || !mapButton.gameObject.activeInHierarchy)) return;
        EventSystem.current?.SetSelectedGameObject(null);
        EnsureMap();
        groundTrack.Toggle();
    }

    internal ScenarioData.Communications CaptureCommunications() =>
        groundTrack?.CaptureSettings(comms.DisplayMode) ?? new ScenarioData.Communications();

    internal void LoadCommunications(ScenarioData.Communications data, System.Collections.Generic.Dictionary<string,NBody> bodies)
    {
        EnsureMap();
        comms.DisplayMode = data.globe;
        groundTrack.LoadSettings(data, bodies);
    }

    private void EnsureMap()
    {
        if (groundTrack == null)
        {
            groundTrack = new GroundTrackMap(ctx, mapButton.GetComponentInParent<Canvas>().rootCanvas,
                refs.timeControls.timeControlsPanel.transform);
            comms = gameObject.AddComponent<GlobeComms>();
            comms.Initialize(ctx, groundTrack, commsButton.GetComponentInChildren<TMPro.TMP_Text>(true));
        }
    }

    private void LateUpdate()
    {
        if (ctx?.Scenarios?.Open == true) return;
        flightUI?.Tick();
        if (groundTrack != null && groundTrack.Editing)
        {
            groundTrack.TickEditor();
            return;
        }
        bool mapKey = Input.GetKeyDown(KeyCode.M);
        bool coneKey = Input.GetKeyDown(KeyCode.C) && !GroundTrackOpen &&
            conesButton && conesButton.isActiveAndEnabled && conesButton.interactable;
        if ((mapKey || coneKey) && groundTrack?.FlightPickerOpen != true && !Input.GetMouseButton(0))
        {
            var focus = EventSystem.current?.currentSelectedGameObject;
            if (!focus || (!focus.GetComponentInParent<TMPro.TMP_InputField>() &&
                !focus.GetComponentInParent<UnityEngine.UI.InputField>()))
            {
                if (mapKey && mapButton) ToggleMap();
                else if (coneKey && !Input.GetKey(KeyCode.LeftControl) && !Input.GetKey(KeyCode.RightControl))
                    CycleCones();
            }
        }
        if (GroundTrackOpen) groundTrack.Tick();
        if (comms)
        {
            if (!GroundTrackOpen) RefreshConeButton();
            bool show = !GroundTrackOpen &&
                (mapButton.gameObject.activeInHierarchy || (!gameplayVisible && !cameraTracker.IsFree &&
                 !ctx.IsMission && !flightUI.Rendezvous.IsModeActive));
            UIHelpers.SetActive(commsButton.gameObject, show && groundTrack.Stations.Count > 0);
            show &= groundTrack.Stations.Count > 0 || groundTrack.ConeEnabled;
            if (comms.enabled != show) comms.enabled = show;
        }
    }

    private void OnDestroy()
    {
        UnbindCameraEvents();
        buttons.Clear();

        groundTrack?.Dispose();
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

    private void CycleCones()
    {
        EnsureMap();
        groundTrack.CycleCones();
        RefreshConeButton();
    }

    private void RefreshConeButton()
    {
        if (coneCaption) coneCaption.text = groundTrack?.ConeCaption ?? "Cones: Off  [C]";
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
        bool inspect = !view.Free && !ctx.IsMission && !ctx.IsMissionReview && !flightUI.Rendezvous.IsModeActive;
        if (mapButton) mapButton.gameObject.SetActive(inspect);
        if (conesButton) conesButton.gameObject.SetActive(inspect);
        if (findMember) findMember.gameObject.SetActive(view.Flight && !ctx.IsMission && !view.BurnActive &&
            CameraVisibilityPolicy.TryGetSelectedConstellation(cameraTracker, ctx.ConstellationRegistry, out _, out _));
        RefreshConeButton();
        if (editOrbitButton) editOrbitButton.gameObject.SetActive(inspect && !view.BurnActive);
        if (GroundTrackOpen && (view.Free || (gameplayVisible && !mapButton.gameObject.activeSelf))) groundTrack.Toggle();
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
