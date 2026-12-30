using System;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("EditModeTesting")]

public class SimContext
{
    // Set before bootstrap so bodies, forecasts, radio and HUD see the same flight settings.
    internal MissionRules Mission { get; private set; }
    internal void ConfigureMission(MissionRules rules)
    {
        if (Mission != null || uplinks != null)
            throw new InvalidOperationException("Set mission rules before initializing the flight.");
        Mission = rules ?? throw new ArgumentNullException(nameof(rules));
    }

    private bool enableJ2, disableDrag, requireUplink;
    internal bool EnableJ2
    {
        get => Mission?.EnableJ2 ?? enableJ2;
        set { if (enableJ2 != value) BodyService?.InvalidateCoasts(); enableJ2 = value; }
    }
    internal bool DisableDrag
    {
        get => Mission?.DisableDrag ?? disableDrag;
        set { if (disableDrag != value) BodyService?.InvalidateCoasts(); disableDrag = value; }
    }
    internal bool RequireUplink { get => Mission?.GroundControl ?? requireUplink; set => requireUplink = value; }
    internal bool GroundControl => RequireUplink;
    internal bool UsesWorkspace => Mission?.UsesWorkspace ?? true;
    internal bool CanCommandFleet => !IsMissionReview && (Mission?.FleetCommands ?? true);
    internal bool CanPlace => !IsMissionReview && (Mission?.AllowPlacement ?? true);
    internal bool CanEditOrbits => !IsMissionReview && (Mission?.AllowOrbitEdit ?? true);
    internal bool CanEditEngines => !IsMissionReview && (Mission?.AllowEngineEdit ?? true);
    private GroundUplinks uplinks;
    internal GroundUplinks Uplinks => uplinks ??= new GroundUplinks(this);
    private OnboardMaintenance maintenance;
    internal OnboardMaintenance Maintenance => maintenance ??= new OnboardMaintenance(this);

    internal bool CanUplink(NBody body)
    {
        if (!GroundControl || Uplinks.Contact(body).Site!=0) return true;
        Notify(CanCommandFleet ? "No ground contact. Check Fleet Operations [F] for the next pass."
            : "No ground contact. Check the ground track [M] for the next pass.");
        return false;
    }

    internal void Notify(string message)
    {
        if (IsMission) UIRoot?.References?.Missions?.Notify(message);
        else Scenarios?.Notify(message);
    }
    internal double J2Scale => EnableJ2 ? PhysicsConstants.EarthJ2Scale : 0;
    internal ScenarioMenu Scenarios { get; set; }
    internal ConjunctionMonitor Approaches { get; set; }
    internal SurfaceSurvey Survey { get; private set; }

    internal void SetSurvey(SurfaceSurvey survey)
    {
        if (Survey == survey) return;
        Survey?.Dispose();
        Survey = survey;
        Survey?.Connect();
    }
    internal SimulationSky Sky { get; set; }
    public bool IsMission => Mission != null;
    public bool IsMissionReview { get; internal set; }
    public BodyService BodyService { get; set; }
    public BodyRuntimeCoordinator BodyRuntimeCoordinator { get; set; }
    public CameraController CameraController { get; set; }
    public CameraMovement CameraMovement { get; set; }
    public FreeCamera FreeCamera { get; set; }
    public CameraInfoUIController CameraInfoUIController { get; set; }
    public BodyDropdownManager BodyDropdownManager { get; set; }
    public ManeuverNodeManager ManeuverNodeManager { get; set; }
    public ThrustController ThrustController { get; set; }
    public TimeController TimeController { get; set; }
    // public UIManager UIManager { get; set; }
    public UIRoot UIRoot { get; set; }
    public LineVisibilityController LineVisibilityController { get; set; }
    public TrajectoryComputeController TrajectoryComputeController { get; set; }
    public TrajectoryRenderer TrajectoryRenderer { get; set; }
    public ObjectPlacementManager ObjectPlacementManager { get; set; }
    public ConstellationRegistry ConstellationRegistry { get; set; }
    public ConstellationTrajectoryOverlay ConstellationTrajectoryOverlay { get; set; }
    public ConstellationIndicatorController ConstellationIndicatorController { get; set; }
    public ManualVelocityPlacementUIController ManualVelocityPlacementUIController { get; set; }
    public PendingVelocityPlacementController PendingVelocityPlacementController { get; set; }
    public RocketThrustAudio RocketThrustAudio { get; set; }
    public TutorialController TutorialController { get; set; }
    public ICameraTracker CameraTracker => CameraController;
    public RandomSatelliteSpawner RandomSatelliteSpawner { get; set; }
    public CameraButtonProxy CameraButtonProxy { get; set; }
    public AttitudeUIController AttitudeUIController { get; set; }
    public NBodyVectorOverlayController NBodyVectorOverlayController { get; set; }
}
