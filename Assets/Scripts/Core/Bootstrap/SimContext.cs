using System;

// Shared by systems that coordinate a flight. Leaf components get their
// individual dependencies in SimulationBootstrap or when their body registers.
internal sealed class SimContext
{
    // Set before bootstrap so bodies, forecasts, radio and HUD see the same flight settings.
    internal MissionRules Mission { get; private set; }
    internal void ConfigureMission(MissionRules rules)
    {
        if (Mission != null || uplinks != null)
            throw new InvalidOperationException("Set mission rules before initializing the flight.");
        Mission = rules ?? throw new ArgumentNullException(nameof(rules));
    }

    private bool enableJ2, disableDrag, groundControl;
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
    internal bool GroundControl { get => Mission?.GroundControl ?? groundControl; set => groundControl = value; }
    internal bool UsesWorkspace => Mission?.UsesWorkspace ?? true;
    internal bool CanCommandFleet => !IsMissionReview && (Mission?.FleetCommands ?? true);
    internal bool CanPlace => !IsMissionReview && (Mission?.AllowPlacement ?? true);
    internal bool CanEditOrbits => !IsMissionReview && (Mission?.AllowOrbitEdit ?? true);
    internal bool CanEditEngines => !IsMissionReview && (Mission?.AllowEngineEdit ?? true);
    internal readonly FleetJournal Journal = new();
    private GroundUplinks uplinks;
    internal GroundUplinks Uplinks => uplinks ??= new GroundUplinks(this);
    private OnboardMaintenance maintenance;
    internal OnboardMaintenance Maintenance => maintenance ??= new OnboardMaintenance(this);

    // Bootstrap connects this flight to its mission or sandbox status line.
    internal Action<string> Notify { get; set; } = _ => { };
    internal double J2Scale => EnableJ2 ? PhysicsConstants.EarthJ2Scale : 0;
    internal readonly ScenarioChanges Changes = new();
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
    internal bool IsMission => Mission != null;
    internal bool IsMissionReview { get; set; }
    internal BodyService BodyService { get; set; }
    internal BodyRuntimeCoordinator BodyRuntimeCoordinator { get; set; }
    internal CameraController CameraController { get; set; }
    internal CameraMovement CameraMovement { get; set; }
    internal ManeuverNodeManager ManeuverNodeManager { get; set; }
    internal ThrustController ThrustController { get; set; }
    internal TimeController TimeController { get; set; }
    internal UIRoot UIRoot { get; set; }
    internal TrajectoryRenderer TrajectoryRenderer { get; set; }
    internal ObjectPlacementManager ObjectPlacementManager { get; set; }
    internal ConstellationRegistry ConstellationRegistry { get; set; }
    internal TutorialController TutorialController { get; set; }
}
