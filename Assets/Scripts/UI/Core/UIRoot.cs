using UnityEngine;
using UnityEngine.EventSystems;

public partial class UIRoot : MonoBehaviour
{
    [SerializeField] private UIReferences refs;
    [SerializeField] private NBodyVectorOverlayController vectorOverlayController;

    private SimContext ctx;
    private CameraController cameraTracker;
    private ObjectPlacementManager objectPlacementManager;
    private bool PendingManualPlacement => objectPlacementManager && objectPlacementManager.PendingBody;
    private TutorialController tutorialController;
    private CameraInfoUIController cameraInfo;
    private LineVisibilityController lineVisibility;
    private ManualVelocityPlacementUIController velocityUI;

    private TimeUI timeUI;
    private TrajectoryUI trajectoryUI;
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
    internal ScenarioMenu Scenarios { get; set; }
    internal bool ApproachPending => refs && refs.Missions && refs.Missions.ApproachPending;
    internal bool ViewingFleetNodes => groundTrack?.ViewingFleetNodes == true;
    internal bool FleetOpen => groundTrack?.FleetOpen == true;
    internal bool HasContact(NBody body) => ctx.Uplinks.Contact(body).Site > 0;
    internal bool FlightPickerOpen => FleetOpen || groundTrack?.FlightPickerOpen == true;
    internal bool HideCurrentOrbit => HudHidden || groundTrack?.HideCurrentOrbit == true;
    internal void InvalidateForecast() => groundTrack?.InvalidateAnalysis();
    public bool GroundTrackOpen => groundTrack != null && groundTrack.IsOpen;
    internal bool FlightViewCovered => GroundTrackOpen || (FleetOpen && !ViewingFleetNodes) ||
        (refs && refs.Missions && refs.Missions.Browsing) || Scenarios?.Open == true;
    private bool displayExpanded;
    private FlightUIController flightUI;
    private CameraModeUIController cameraModeUI;

    public TimeUI TimeUI => timeUI;
    public TrajectoryUI TrajectoryUI => trajectoryUI;
    public VectorOverlayUIController VectorUI => vectorUI;
    public TutorialUIController TutorialUI => tutorialUI;
    public PlacementUIController PlacementUI => placementUI;
    public FlightUIController FlightUI => flightUI;
    public CameraModeUIController CameraModeUI => cameraModeUI;
    public UIReferences References => refs;

    private readonly ButtonBindings buttons = new();
    private bool initialized;
    // Earth view during manual placement still belongs to the Free Cam workflow.
    public readonly struct Visibility
    {
        public readonly bool Free, Manual, Running, Navigation, Flight, Placement, BurnActive, FlightTabs;

        public Visibility(CameraMode mode, bool manual, bool running, bool rendezvous, bool burnActive, bool review = false, bool scheduled = false, bool passive = false)
        {
            Free = mode == CameraMode.Free;
            Manual = Free && manual;
            Running = running;
            Navigation = !rendezvous && !review;
            Flight = Navigation && !Free && !passive;
            FlightTabs = Flight || (rendezvous && !scheduled && !review && !Free);
            Placement = Navigation && Free;
            BurnActive = burnActive;
        }
    }

    internal void Initialize(SimContext ctx, CameraInfoUIController cameraInfo,
        LineVisibilityController lineVisibility, ManualVelocityPlacementUIController velocityUI)
    {
        if (initialized) return;
        initialized = true;

        this.ctx = ctx;
        this.cameraInfo = cameraInfo;
        this.lineVisibility = lineVisibility;
        this.velocityUI = velocityUI;
        cameraTracker = ctx.CameraController;
        objectPlacementManager = ctx.ObjectPlacementManager;
        tutorialController = ctx.TutorialController;

        timeUI = new TimeUI(refs.timeControls);

        trajectoryUI = new TrajectoryUI(refs.trajectory);
        trajectoryUI.Initialize(lineVisibility, ctx.Changes);

        vectorUI = new VectorOverlayUIController(refs.trajectory, vectorOverlayController);
        vectorUI.RefreshLabel();

        tutorialUI = new TutorialUIController(refs.tutorial, tutorialController);
        tutorialUI.Initialize(ctx.IsMission);

        placementUI = new PlacementUIController(refs.placement, objectPlacementManager);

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
        if (findMember && ctx.CanCommandFleet)
            fleetLabel = findMember.GetComponentInChildren<TMPro.TMP_Text>(true);
        buttons.Bind(findMember, OpenFleet);
        buttons.Bind(commsButton, () =>
        {
            EnsureMap();
            groundTrack.ToggleFlightCommunications();
            EventSystem.current?.SetSelectedGameObject(null);
        });
        hideHudButton = Instantiate(displayButton, displayButton.transform.parent, false);
        hideHudButton.name = "Hide HUD";
        var hideLabel = hideHudButton.GetComponentInChildren<TMPro.TMP_Text>(true);
        if (hideLabel) hideLabel.text = "Hide HUD   [H]";
        buttons.Bind(hideHudButton, ToggleHud);
        buttons.Bind(displayButton, () =>
        {
            displayExpanded = !displayExpanded;
            ctx.Changes.Modified();
            ApplyDisplayControls(CurrentView());
            EventSystem.current?.SetSelectedGameObject(null);
        });
        buttons.Bind(attitudeTab, () =>
        {
            flightUI.SelectPanel(FlightUIController.ThrustUiMode.FreeThrust);
            ctx.Changes.Modified();
            RefreshFlightUi();
            EventSystem.current?.SetSelectedGameObject(null);
        });
        buttons.Bind(refs.engine.enginePanelButton, () => { RefreshFlightUi(); ctx.Changes.Modified(); });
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
        if (!ctx.CanCommandFleet || ctx.TimeController.IsPlanningHeld || ctx.BodyRuntimeCoordinator?.IsTrackedSpacecraftThrusting == true ||
            FlightPickerOpen || GroundTrackOpen || !mapButton || !mapButton.gameObject.activeInHierarchy ||
            ctx.BodyService.SatelliteCount == 0 || PendingManualPlacement) return;
        EnsureMap();
        groundTrack.OpenFleet();
    }

    internal bool DismissTool()
    {
        if (HudHidden)
        {
            SetHudHidden(false);
            return true;
        }
        if (warpMenu?.Dismiss() == true) return true;
        // The fleet console handles its own stack of commands during Tick.
        if (FleetOpen) return true;
        if (groundTrack?.Back() == true) return true;
        var removal = refs.navigation.removalDialog;
        if (removal && removal.panel && removal.panel.activeInHierarchy)
        {
            removal.Cancel();
            return true;
        }
        if (tutorialController && tutorialController.IsOpen)
        {
            tutorialUI.MinimizeTutorial();
            return true;
        }
        if (PendingManualPlacement)
        {
            objectPlacementManager.CancelPlacement();
            return true;
        }
        return false;
    }

    internal bool CanShowContactMap => !ctx.IsMission && !FleetOpen && !GroundTrackOpen &&
        mapButton && mapButton.gameObject.activeInHierarchy;

    internal void ShowContactMap(NBody body)
    {
        if (!CanShowContactMap || !ctx.BodyService.IsRegistered(body)) return;
        ToggleMap();
        if (GroundTrackOpen) groundTrack.FocusContact(body);
    }

    private void ToggleMap()
    {
        if (ctx.TimeController.IsPlanningHeld || ctx.IsMissionReview) return;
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

    private bool sampleAfterWarp;
    internal void RequestFlightSample() => sampleAfterWarp = true;

    private void Update()
    {
        if (Input.GetKeyDown(KeyCode.H) && !Input.GetMouseButton(0) &&
            !Input.GetKey(KeyCode.LeftControl) && !Input.GetKey(KeyCode.RightControl) &&
            !Input.GetKey(KeyCode.LeftAlt) && !Input.GetKey(KeyCode.RightAlt))
            ToggleHud();
    }

    private void LateUpdate()
    {
        // An entire trip can finish between two HUD samples. Read after
        // physics and before the compact and detailed strips copy their sources.
        if (sampleAfterWarp)
        {
            sampleAfterWarp = false;
            Scenarios?.RefreshUtcLabel(immediate: true);
            cameraInfo?.Refresh(immediate: true);
            ctx.TrajectoryRenderer?.RefreshFlightReadouts();
            nextFleetStatus = 0;
        }
        if (HudHidden && (HudRequired || Input.GetKeyDown(KeyCode.M) || Input.GetKeyDown(KeyCode.F)))
            SetHudHidden(false);
        bool covered = FlightViewCovered;
        // The 3D fleet editor manages its own temporary visibility and camera snapshot.
        if (!ViewingFleetNodes)
            Reveal(flightHud, !covered && groundTrack?.Editing != true && ctx?.CameraMovement?.ShowingImpact != true);
        if (flightUI != null) flightUI.Rendezvous.MarkersCovered = covered;
        if (Scenarios?.Open == true)
        {
            groundTrack?.TickTransfer(false);
            return;
        }
        // Authored networks can already have stations before the player opens
        // Ground Track. Build their globe layer as soon as the world is ready.
        if (groundTrack == null && mapButton && ctx.UsesWorkspace && ctx.Uplinks.Stations.Count > 0)
            EnsureMap();
        flightUI?.Tick();
        trackingPicker?.Sync();
        targetPicker?.Sync();
        groundTrack?.CheckDropdown();
        UpdateWorkspace();
        groundTrack?.TickTransfer(cameraTracker.IsEarthView && mapButton && mapButton.gameObject.activeInHierarchy &&
            ctx.CanCommandFleet && !ctx.TimeController.IsPlanningHeld && ctx.BodyRuntimeCoordinator?.IsTrackedSpacecraftThrusting != true &&
            tutorialController?.IsOpen!=true && !flightUI.Rendezvous.IsModeActive);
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
        if (Input.GetKeyDown(KeyCode.F) && !Input.GetMouseButton(0) && !UIHelpers.EditingField)
        {
            OpenFleet();
            if (FleetOpen) return;
        }
        bool mapKey = Input.GetKeyDown(KeyCode.M);
        bool coneKey = Input.GetKeyDown(KeyCode.C) && !HudHidden && !GroundTrackOpen &&
            commsButton && commsButton.isActiveAndEnabled && commsButton.interactable;
        if ((mapKey || coneKey) && groundTrack?.FlightPickerOpen != true && !Input.GetMouseButton(0) &&
            !ctx.TimeController.IsPlanningHeld && !UIHelpers.EditingField)
        {
            if (mapKey && mapButton) ToggleMap();
            else if (coneKey && !Input.GetKey(KeyCode.LeftControl) && !Input.GetKey(KeyCode.RightControl))
                CycleCones();
        }
        if (GroundTrackOpen) groundTrack.Tick();
        if (comms)
        {
            bool show = !GroundTrackOpen && mapButton.gameObject.activeInHierarchy;
            groundTrack.TickFlightCommunications(show && !folded);
            show &= groundTrack.Stations.Count > 0 || groundTrack.ConeEnabled;
            if (comms.enabled != show) comms.enabled = show;
        }
    }

    private void OnDestroy()
    {
        // Disposing a scheduled rendezvous clears its nodes and requests a HUD refresh.
        initialized = false;
        warpMenu?.Dispose();
        UnbindCameraEvents();
        buttons.Clear();
        if (refs && refs.placement.placementModeDropdown)
            refs.placement.placementModeDropdown.onValueChanged.RemoveListener(OnPlacementModeChanged);

        groundTrack?.Dispose();
        timeUI?.Dispose();
        trajectoryUI?.Dispose();
        flightUI?.Dispose();
    }

    private void BindButtons()
    {
        buttons.Bind(refs.navigation.freeCamButton, OnFreeCamPressed);
        buttons.Bind(refs.navigation.trackCamButton, EnterTrackingMode);
        buttons.Bind(refs.navigation.removeSatellite, () => refs.navigation.removalDialog.Show(
            cameraTracker.CurrentBody, ctx.BodyRuntimeCoordinator, ctx.ConstellationRegistry, ctx.TimeController));
        buttons.Bind(refs.tutorial.instructionsButton, OnInstructionsPressed);
        if (refs.placement.placementModeDropdown)
            refs.placement.placementModeDropdown.onValueChanged.AddListener(OnPlacementModeChanged);
        buttons.Bind(refs.placement.placeConstellationObjectButton, OnPlaceConstellationPressed);
        if (objectPlacementManager) buttons.Bind(refs.placement.editPlacementButton, objectPlacementManager.CancelPlacement);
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
        bool manualPlacementActive = PendingManualPlacement;
        if (mode == CameraMode.Free && !manualPlacementActive)
            objectPlacementManager?.SetFeedback(string.Empty);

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
        PendingManualPlacement,
        ctx.TimeController?.Paused != true, flightUI.Rendezvous.IsModeActive,
        ctx.BodyRuntimeCoordinator?.IsTrackedBurnInProgress == true, ctx.IsMissionReview, ctx.ManeuverNodeManager.HasRendezvousPlan,
        refs.Missions?.Passive == true);

    private void RefreshAll()
    {
        if (cameraTracker == null || cameraModeUI == null) return;

        var view = CurrentView();
        cameraModeUI.Apply(cameraTracker, view, ctx.ConstellationRegistry);
        inspectorLayout=-1;
        placementUI.Apply(view);
        velocityUI?.SetVelocityControlsVisible(view.Placement && view.Manual);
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
        bool available = !view.Free;
        displayButton.gameObject.SetActive(available);
        var label = displayButton.GetComponentInChildren<TMPro.TMP_Text>(true);
        if (label) label.text = displayExpanded ? "Collapse overlays" : "Orbit overlays";
        UIHelpers.SetActive(hideHudButton.gameObject, available && displayExpanded);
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
        if (ctx.IsMission) UIHelpers.SetActive(refs.tutorial.instructionsButton?.gameObject, !ctx.IsMissionReview);
        bool cameras = ctx.UsesWorkspace && !ctx.IsMissionReview && !view.Manual && (view.Navigation || view.FlightTabs);
        UIHelpers.SetActive(refs.navigation.cameraControls, cameras);
        UIHelpers.SetActive(refs.navigation.freeCamButton?.gameObject, cameras && ctx.CanPlace);
        bool passive = refs.Missions?.Passive == true;
        UIHelpers.SetActive(refs.navigation.trackCamButton?.gameObject, cameras && !passive);
        if (passive) UIHelpers.SetActive(refs.rendezvous.rendezvousPanelButton?.gameObject, false);
        bool inspect = !view.Free && ctx.UsesWorkspace && !ctx.IsMissionReview && !flightUI.Rendezvous.IsModeActive;
        if (mapButton) mapButton.gameObject.SetActive(inspect);
        if (commsButton) commsButton.gameObject.SetActive(inspect);
        if (editOrbitButton) editOrbitButton.gameObject.SetActive(inspect && ctx.CanEditOrbits && !view.BurnActive);
        if (GroundTrackOpen && (view.Free || !mapButton.gameObject.activeSelf)) groundTrack.Toggle();
        if (!ctx.CanPlace) UIHelpers.SetActive(refs.navigation.removeSatellite?.gameObject, false);
        if (!ctx.UsesWorkspace || ctx.IsMissionReview)
        {
            UIHelpers.SetActive(refs.navigation.trackedSatellites?.gameObject, false);
            UIHelpers.SetActive(refs.rendezvous.rendezvousPanelButton?.gameObject, false);
        }
        UIHelpers.SetInteractable(refs.navigation.freeCamButton, view.FlightTabs && !view.BurnActive);
        UIHelpers.SetInteractable(refs.navigation.trackCamButton, view.Placement && !view.Manual && !view.BurnActive);
        timeUI.SetPauseButtonInteractable(ctx.TimeController?.CanTogglePause ?? !view.BurnActive);
        UIHelpers.SetInteractable(refs.navigation.trackedSatellites, !view.BurnActive);
        ctx.ManeuverNodeManager?.SetSetupNodeButtonInteractable(!view.BurnActive);
    }

    private void OnFreeCamPressed()
    {
        if (!ctx.CanPlace) return;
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

    private void OnInstructionsPressed()
    {
        if (ctx.IsMission) refs.Missions?.ShowControls();
        else tutorialUI?.ToggleTutorial();
        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void OnPlacementModeChanged(int _)
    {
        objectPlacementManager?.SetFeedback(string.Empty);
        objectPlacementManager?.ShowPositionPreview(placementUI.IsCartesian);
        RefreshAll();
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
        ctx.Changes.Modified();
        RefreshFlightUi();
        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void OnVectorTogglePressed()
    {
        vectorUI?.Toggle();
        ctx.Changes.Modified();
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
        UIHelpers.SetInteractable(refs.placement.placementModeDropdown, !locked);
        UIHelpers.SetInteractable(refs.placement.randomSatelliteButton, !locked);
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
}
