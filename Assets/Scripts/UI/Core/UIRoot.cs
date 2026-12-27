using UnityEngine;
using UnityEngine.EventSystems;

public partial class UIRoot : MonoBehaviour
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
    [SerializeField] private UnityEngine.UI.Button displayButton;
    [SerializeField] private UnityEngine.UI.Button mapButton, editOrbitButton;
    [SerializeField] private UnityEngine.UI.Button attitudeTab, simulationButton;
    internal UnityEngine.UI.Button SimulationButton => simulationButton;
    private GroundTrackMap groundTrack;
    private FleetDropdown trackingPicker, targetPicker;

    // Keep TMP's value, caption and change listeners. For long lists route clicks
    // and navigation to the ten reusable search rows instead of cloning every row.
    private sealed class FleetDropdown
    {
        private readonly TMPro.TMP_Dropdown source;
        private readonly UnityEngine.UI.Button button;
        private UnityEngine.UI.Navigation navigation;

        internal FleetDropdown(UIRoot ui, TMPro.TMP_Dropdown source, string title)
        {
            this.source = source;
            var rect = (RectTransform)new GameObject("Search fleet", typeof(RectTransform)).transform;
            rect.SetParent(source.transform, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            var image = rect.gameObject.AddComponent<UnityEngine.UI.Image>();
            image.color = Color.clear;
            button = rect.gameObject.AddComponent<UnityEngine.UI.Button>();
            button.targetGraphic = source.targetGraphic;
            button.gameObject.SetActive(false);
            button.onClick.AddListener(() =>
            {
                if (!source.isActiveAndEnabled || !source.IsInteractable()) return;
                ui.EnsureMap();
                ui.groundTrack.OpenDropdown(source, title);
            });
            Sync();
        }

        internal void Sync()
        {
            if (!source) return;
            bool large = source.enabled && source.options.Count > 50;
            if (large != button.gameObject.activeSelf)
            {
                if (large)
                {
                    navigation = source.navigation;
                    button.navigation = navigation;
                    source.navigation = new UnityEngine.UI.Navigation { mode = UnityEngine.UI.Navigation.Mode.None };
                }
                else source.navigation = navigation;
                button.gameObject.SetActive(large);
            }
            if (large) button.interactable = source.interactable;
        }
    }
    [SerializeField] private UnityEngine.UI.Button commsButton, findMember;
    private GlobeComms comms;
    internal bool ViewingFleetNodes => groundTrack?.ViewingFleetNodes == true;
    internal bool FleetOpen => groundTrack?.FleetOpen == true;
    internal bool HasContact(NBody body) => ctx.Uplinks.Contact(body).Site > 0;
    internal bool FlightPickerOpen => FleetOpen || groundTrack?.FlightPickerOpen == true;
    internal bool HideCurrentOrbit => groundTrack?.HideCurrentOrbit == true;
    internal void InvalidateForecast() => groundTrack?.InvalidateAnalysis();
    public bool GroundTrackOpen => groundTrack != null && groundTrack.IsOpen;
    private bool displayExpanded;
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
        public readonly bool Free, Manual, Gameplay, Navigation, Flight, Placement, BurnActive, FlightTabs;

        public Visibility(CameraMode mode, bool manual, bool gameplay, bool rendezvous, bool burnActive, bool review = false, bool scheduled = false)
        {
            Free = mode == CameraMode.Free;
            Manual = Free && manual;
            Gameplay = gameplay;
            Navigation = gameplay && !rendezvous && !review;
            Flight = Navigation && !Free;
            FlightTabs = Flight || (gameplay && rendezvous && !scheduled && !review && !Free);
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
        // Exit an unscheduled search before the engine button handles the click.
        buttons.Bind(refs.engine.enginePanelButton, () => flightUI.Rendezvous.LeaveDraft());
        flightUI.Initialize();
        if (mapButton && refs.navigation.trackedSatellites)
            trackingPicker = new FleetDropdown(this, refs.navigation.trackedSatellites, "Track body");
        if (mapButton && refs.rendezvous.rendezvousTargetDropdown)
            targetPicker = new FleetDropdown(this, refs.rendezvous.rendezvousTargetDropdown, "Rendezvous target");

        flightUI.SetAttitudeButton(attitudeTab);
        buttons.Bind(mapButton, ToggleMap);
        buttons.Bind(editOrbitButton, () =>
        {
            EnsureMap();
            groundTrack.CloseFlightCommunications();
            groundTrack.OpenEditor(cameraTracker.CurrentBody);
        });
        if (findMember && !ctx.IsMission)
            fleetLabel = findMember.GetComponentInChildren<TMPro.TMP_Text>(true);
        buttons.Bind(findMember, OpenFleet);
        buttons.Bind(commsButton, () =>
        {
            EnsureMap();
            groundTrack.ToggleFlightCommunications();
            EventSystem.current?.SetSelectedGameObject(null);
        });
        buttons.Bind(displayButton, () =>
        {
            displayExpanded = !displayExpanded;
            ctx.Scenarios?.Modified();
            ApplyDisplayControls(CurrentView());
            EventSystem.current?.SetSelectedGameObject(null);
        });
        buttons.Bind(attitudeTab, () =>
        {
            flightUI.SelectPanel(FlightUIController.ThrustUiMode.FreeThrust);
            ctx.Scenarios?.Modified();
            RefreshFlightUi();
            EventSystem.current?.SetSelectedGameObject(null);
        });
        buttons.Bind(refs.engine.enginePanelButton, () => { RefreshFlightUi(); ctx.Scenarios?.Modified(); });
        BindWorkspace();
        cameraModeUI = new CameraModeUIController(refs);

        BindButtons();
        BindCameraEvents();
        RefreshAll();
    }

    public void RefreshAllUi()
    {
        RefreshAll();
    }

    private void OpenFleet()
    {
        if (ctx.IsMission || ctx.TimeController.IsPlanningHeld || ctx.BodyRuntimeCoordinator?.IsTrackedSpacecraftThrusting == true ||
            FlightPickerOpen || GroundTrackOpen || !mapButton || !mapButton.gameObject.activeInHierarchy ||
            ctx.BodyService.SatelliteCount == 0 || ctx.PendingVelocityPlacementController?.IsManualVelocityPlacementActive == true) return;
        EnsureMap();
        groundTrack.OpenFleet();
    }

    private void ToggleMap()
    {
        if (!GroundTrackOpen && (!mapButton || !mapButton.gameObject.activeInHierarchy)) return;
        EventSystem.current?.SetSelectedGameObject(null);
        EnsureMap();
        groundTrack.Toggle();
        UpdateWorkspace();
    }

    internal void CaptureCommunicationsView(ScenarioData.Communications data)
    {
        if (groundTrack == null) return;
        data.globe = comms.DisplayMode;
        groundTrack.CaptureView(data);
    }

    internal void RestoreCommunicationsView(ScenarioData.Communications data, System.Collections.Generic.Dictionary<string,NBody> bodies)
    {
        EnsureMap();
        comms.DisplayMode = data.globe;
        groundTrack.RestoreView(data, bodies);
    }

    private void EnsureMap()
    {
        if (groundTrack == null)
        {
            groundTrack = new GroundTrackMap(ctx, mapButton.GetComponentInParent<Canvas>().rootCanvas,
                refs.timeControls.timeControlsPanel.transform);
            comms = gameObject.AddComponent<GlobeComms>();
            comms.Initialize(ctx, groundTrack, groundTrack.GlobeDisplayLabel);
            groundTrack.GlobeDisplayChanged = comms.Cycle;
        }
    }

    private void LateUpdate()
    {
        if (ctx?.Scenarios?.Open == true)
        {
            groundTrack?.TickTransfer(false);
            return;
        }
        flightUI?.Tick();
        trackingPicker?.Sync();
        targetPicker?.Sync();
        groundTrack?.CheckDropdown();
        groundTrack?.TickTransfer(cameraTracker.IsEarthView && mapButton && mapButton.gameObject.activeInHierarchy &&
            !ctx.IsMission && !ctx.TimeController.IsPlanningHeld && ctx.BodyRuntimeCoordinator?.IsTrackedSpacecraftThrusting != true &&
            tutorialController?.IsOpen!=true && !flightUI.Rendezvous.IsModeActive,
            flightUI.PanelState!=0 && gameplayVisible);
        UpdateWorkspace();
        if (groundTrack != null && groundTrack.Editing)
        {
            groundTrack.TickEditor();
            return;
        }
        if (FleetOpen)
        {
            groundTrack.TickFleet();
            return;
        }
        if (Input.GetKeyDown(KeyCode.F) && !Input.GetMouseButton(0) &&
            !EventSystem.current?.currentSelectedGameObject?.GetComponentInParent<TMPro.TMP_InputField>())
        {
            OpenFleet();
            if (FleetOpen) return;
        }
        bool mapKey = Input.GetKeyDown(KeyCode.M);
        bool coneKey = Input.GetKeyDown(KeyCode.C) && !GroundTrackOpen &&
            commsButton && commsButton.isActiveAndEnabled && commsButton.interactable;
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
            bool show = !GroundTrackOpen &&
                (mapButton.gameObject.activeInHierarchy || (!gameplayVisible && !cameraTracker.IsFree &&
                 !ctx.IsMission && !flightUI.Rendezvous.IsModeActive));
            groundTrack.TickFlightCommunications(show && !folded);
            show &= groundTrack.Stations.Count > 0 || groundTrack.ConeEnabled;
            if (comms.enabled != show) comms.enabled = show;
        }
    }

    private void OnDestroy()
    {
        // Disposing a scheduled rendezvous clears its nodes and requests a HUD refresh.
        initialized = false;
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
        ctx.BodyRuntimeCoordinator?.IsTrackedBurnInProgress == true, ctx.IsMissionReview, ctx.ManeuverNodeManager.HasRendezvousPlan);

    private void RefreshAll()
    {
        if (cameraTracker == null || cameraModeUI == null) return;

        var view = CurrentView();
        cameraModeUI.Apply(cameraTracker, view, ctx.ConstellationRegistry);
        inspectorLayout=-1;
        placementUI.Apply(view);
        ctx.ManualVelocityPlacementUIController?.SetVelocityControlsVisible(view.Placement && view.Manual);
        tutorialUI.Apply();
        vectorUI.RefreshLabel();
        ApplyDisplayControls(view);
        ApplyFlightControls(view);
        UpdateWorkspace();
    }

    private void CycleCones()
    {
        EnsureMap();
        groundTrack.CycleCones();
    }

    private void ApplyDisplayControls(Visibility view)
    {
        bool available = !view.Free && (view.Gameplay || (!ctx.IsMission && !ctx.IsMissionReview));
        displayButton.gameObject.SetActive(available);
        var label = displayButton.GetComponentInChildren<TMPro.TMP_Text>(true);
        if (label) label.text = displayExpanded ? "Collapse overlays" : "Orbit overlays";
        UIHelpers.SetActive(refs.trajectory.toggleOptionsPanel, available && displayExpanded);
        UIHelpers.SetActive(refs.trajectory.vectorToggleButton?.gameObject, available && displayExpanded);
    }

    public void RefreshFlightUi()
    {
        if (initialized && cameraTracker != null && cameraModeUI != null)
            ApplyFlightControls(CurrentView());
    }

    private void ApplyFlightControls(Visibility view)
    {
        flightUI.Apply(view);
        // Starting or canceling a plan refreshes flight controls without changing camera mode.
        bool cameras = !ctx.IsMission && (view.Navigation || view.FlightTabs);
        UIHelpers.SetActive(refs.navigation.cameraControls, cameras);
        UIHelpers.SetActive(refs.navigation.freeCamButton?.gameObject, cameras);
        UIHelpers.SetActive(refs.navigation.trackCamButton?.gameObject, cameras);
        bool inspect = !view.Free && !ctx.IsMission && !ctx.IsMissionReview && !flightUI.Rendezvous.IsModeActive;
        if (mapButton) mapButton.gameObject.SetActive(inspect);
        if (commsButton) commsButton.gameObject.SetActive(inspect);
        if (editOrbitButton) editOrbitButton.gameObject.SetActive(inspect && !view.BurnActive);
        if (GroundTrackOpen && (view.Free || (gameplayVisible && !mapButton.gameObject.activeSelf))) groundTrack.Toggle();
        tutorialController?.SetRightSide(flightUI.Rendezvous.IsModeActive ||
            (view.Flight && flightUI.PanelState != 0));
        if (ctx.IsMission)
        {
            UIHelpers.SetActive(refs.navigation.removeSatellite?.gameObject, false);
            UIHelpers.SetActive(refs.navigation.trackedSatellites?.gameObject, false);
            UIHelpers.SetActive(refs.rendezvous.rendezvousPanelButton?.gameObject, false);
        }
        UIHelpers.SetInteractable(refs.navigation.freeCamButton, view.FlightTabs && !view.BurnActive);
        UIHelpers.SetInteractable(refs.navigation.trackCamButton, view.Placement && !view.Manual && !view.BurnActive);
        timeUI.SetPauseButtonInteractable(!view.BurnActive && ctx.TimeController?.IsPlanningHeld != true);
        ctx.BodyDropdownManager?.SetInteractable(!view.BurnActive);
        ctx.ManeuverNodeManager?.SetSetupNodeButtonInteractable(!view.BurnActive);
    }

    private void OnFreeCamPressed()
    {
        if (ctx?.BodyRuntimeCoordinator?.IsTrackedBurnInProgress == true)
        {
            EventSystem.current?.SetSelectedGameObject(null);
            return;
        }

        var nodes = ctx?.ManeuverNodeManager;
        if (nodes != null && nodes.LocksTracking)
        {
            nodes.uiController?.ShowTrackingLockedFeedback();
            EventSystem.current?.SetSelectedGameObject(null);
            return;
        }

        if (!flightUI.Rendezvous.LeaveDraft()) return;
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
        ctx.Scenarios?.Modified();
        RefreshFlightUi();
        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void OnVectorTogglePressed()
    {
        vectorUI?.Toggle();
        ctx.Scenarios?.Modified();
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
