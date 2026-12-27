using System;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("EditModeTesting")]

public class SimContext
{
    internal bool EnableJ2 { get; set; }
    internal bool RequireUplink { get; set; }
    internal bool GroundControl => RequireUplink && !IsMission;
    private GroundUplinks uplinks;
    internal GroundUplinks Uplinks => uplinks ??= new GroundUplinks(this);
    private OnboardMaintenance maintenance;
    internal OnboardMaintenance Maintenance => maintenance ??= new OnboardMaintenance(this);

    internal bool CanUplink(NBody body)
    {
        if (!GroundControl || Uplinks.Contact(body).Site!=0) return true;
        Scenarios?.Notify("No ground contact. Check Fleet Operations [F] for the next pass.");
        return false;
    }
    internal bool DisableDrag { get; set; }
    internal double J2Scale => EnableJ2 && !IsMission ? PhysicsConstants.EarthJ2Scale : 0;
    internal ScenarioMenu Scenarios { get; set; }
    internal SimulationSky Sky { get; set; }
    public bool IsMission { get; internal set; }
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
