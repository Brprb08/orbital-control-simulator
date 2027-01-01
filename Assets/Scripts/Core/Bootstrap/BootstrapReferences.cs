using System;
using UnityEngine;
using System.Text;

/// <summary>
/// Inspector-assigned scene references required to compose the simulation.
/// </summary>
[Serializable]
public sealed class BootstrapReferences
{
    [Header("Core")]
    public BodyService bodyService;
    public BodyRuntimeCoordinator bodyRuntimeCoordinator;
    public LineVisibilityController lineVisibilityController;
    public TimeController timeController;

    [Header("Camera")]
    public CameraController cameraController;
    public CameraMovement cameraMovement;
    public FreeCamera freeCamera;
    public CameraInfoUIController cameraInfoUIController;
    public CameraButtonProxy cameraButtonProxy;

    [Header("UI")]
    public UIRoot uIRoot;
    public BodyDropdownManager bodyDropdownManager;
    public AttitudeUIController attitudeUIController;
    public NBodyVectorOverlayController nBodyVectorOverlayController;

    [Header("Trajectory And Maneuvers")]
    public ManeuverNodeManager maneuverNodeManager;
    public ThrustController thrustController;
    public TrajectoryComputeController trajectoryComputeController;
    public TrajectoryRenderer trajectoryRenderer;

    [Header("Placement")]
    public ObjectPlacementManager objectPlacementManager;
    public ConstellationRegistry constellationRegistry;
    public ManualVelocityPlacementUIController manualVelocityPlacementUIController;
    public PendingVelocityPlacementController pendingVelocityPlacementController;
    public RandomSatelliteSpawner randomSatelliteSpawner;
    public SatelliteSpawner satelliteSpawner;

    [Header("Constellation Visuals")]
    public ConstellationTrajectoryOverlay constellationTrajectoryOverlay;
    public ConstellationIndicatorController constellationIndicatorController;

    [Header("Other")]
    public RocketThrustAudio rocketThrustAudio;
    public TutorialController tutorialController;

    internal bool TryValidate(out string error)
    {
        var missing = new StringBuilder();
        void Require(UnityEngine.Object component, string name)
        {
            if (!component) missing.Append("- ").AppendLine(name);
        }

        Require(lineVisibilityController, nameof(lineVisibilityController));
        Require(bodyService, nameof(bodyService));
        Require(bodyRuntimeCoordinator, nameof(bodyRuntimeCoordinator));
        Require(cameraMovement, nameof(cameraMovement));
        Require(cameraButtonProxy, nameof(cameraButtonProxy));
        Require(freeCamera, nameof(freeCamera));
        Require(uIRoot, nameof(uIRoot));
        Require(cameraController, nameof(cameraController));
        Require(bodyDropdownManager, nameof(bodyDropdownManager));
        Require(trajectoryRenderer, nameof(trajectoryRenderer));
        Require(maneuverNodeManager, nameof(maneuverNodeManager));
        Require(thrustController, nameof(thrustController));
        Require(timeController, nameof(timeController));
        Require(trajectoryComputeController, nameof(trajectoryComputeController));
        Require(objectPlacementManager, nameof(objectPlacementManager));
        Require(constellationRegistry, nameof(constellationRegistry));
        Require(pendingVelocityPlacementController, nameof(pendingVelocityPlacementController));
        Require(randomSatelliteSpawner, nameof(randomSatelliteSpawner));
        Require(satelliteSpawner, nameof(satelliteSpawner));
        Require(constellationTrajectoryOverlay, nameof(constellationTrajectoryOverlay));
        Require(constellationIndicatorController, nameof(constellationIndicatorController));
        Require(rocketThrustAudio, nameof(rocketThrustAudio));
        Require(tutorialController, nameof(tutorialController));
        Require(attitudeUIController, nameof(attitudeUIController));
        Require(nBodyVectorOverlayController, nameof(nBodyVectorOverlayController));

        error = missing.Length == 0 ? null : "[SimulationBootstrap] Missing required references:\n" + missing;
        return error == null;
    }

    // Keep components that only need wiring out of the flight-wide context.
    internal SimContext CreateContext()
    {
        return new SimContext
        {
            BodyRuntimeCoordinator = bodyRuntimeCoordinator,
            CameraController = cameraController,
            CameraMovement = cameraMovement,
            ManeuverNodeManager = maneuverNodeManager,
            ThrustController = thrustController,
            TimeController = timeController,
            UIRoot = uIRoot,
            TrajectoryRenderer = trajectoryRenderer,
            ObjectPlacementManager = objectPlacementManager,
            ConstellationRegistry = constellationRegistry,
            TutorialController = tutorialController,
            BodyService = bodyService,
        };
    }
}
