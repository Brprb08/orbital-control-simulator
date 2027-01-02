using UnityEngine;

/// <summary>
/// Attach to a single "Bootstrap" GameObject. Assign all systems in the Inspector.
/// At runtime, builds a SimContext and calls Initialize() on each system in dependency order.
/// </summary>
public sealed class SimulationBootstrap : MonoBehaviour
{
    [SerializeField] private BootstrapReferences references = new();

    private SimContext ctx;

    /// <summary>
    /// Creates the shared context and initializes all registered systems.
    /// </summary>
    private void Awake()
    {
        string error = "[SimulationBootstrap] Missing required references object.";
        if (references == null || !references.TryValidate(out error))
        {
            Debug.LogError(error);
            enabled = false;
            return;
        }

        var transfer = SceneHandoff.Prepare(gameObject.scene);
        if (!references.cameraInfoUIController)
        {
            var camera = references.cameraMovement;
            references.cameraInfoUIController = camera.TryGetComponent(out CameraInfoUIController info)
                ? info : camera.gameObject.AddComponent<CameraInfoUIController>();
        }

        ctx = references.CreateContext();
        if (transfer?.Mission != null) ctx.ConfigureMission(transfer.Mission);
        if (ctx.CanCommandFleet) ctx.Approaches = new ConjunctionMonitor(ctx);
        InitializeFlight();

        var hud = references.uIRoot;
        var missions = hud.References.Missions;
        missions?.Initialize(ctx, references.satelliteSpawner);
        if (ctx.IsMission)
        {
            if (missions) ctx.Notify = missions.Notify;
        }
        else
        {
            hud.Scenarios = Instantiate(hud.References.simulationMenu, transform, false);
            hud.Scenarios.Initialize(ctx, references.satelliteSpawner, restoring: transfer != null);
            ctx.Notify = hud.Scenarios.Notify;
        }
        transfer?.Initialized(ctx);
    }

    // Register bodies before the camera and HUD attach to the initial selection.
    private void InitializeFlight()
    {
        references.lineVisibilityController.Initialize(references.trajectoryRenderer);
        references.bodyService.Initialize(ctx);
        var earth = references.bodyService.CentralBody;
        if (earth != null)
        {
            earth.radius = (float)PhysicsConstants.EarthRadiusUnits;
            earth.transform.localScale = 2 * earth.radius * new Vector3(1, (float)Wgs84.AxisRatio, 1);
        }
        references.bodyRuntimeCoordinator.Initialize(ctx);
        references.cameraMovement.Initialize(ctx);

        references.cameraInfoUIController.Initialize(ctx.CameraController);

        references.cameraButtonProxy.Initialize(ctx.CameraController, ctx.UIRoot,
            new ConstellationNavigationController(ctx));
        references.freeCamera.Initialize(ctx.UIRoot);
        references.uIRoot.Initialize(ctx, references.cameraInfoUIController,
            references.lineVisibilityController, references.manualVelocityPlacementUIController);
        references.cameraController.Initialize(ctx, references.freeCamera);
        references.bodyDropdownManager.Initialize(ctx);
        references.trajectoryRenderer.Initialize(ctx, references.trajectoryComputeController);
        references.maneuverNodeManager.Initialize(ctx, references.trajectoryComputeController);
        references.thrustController.Initialize(ctx);
        references.timeController.Initialize(ctx);
        references.constellationRegistry.Initialize(ctx);
        references.objectPlacementManager.Initialize(ctx, references.pendingVelocityPlacementController);
        references.manualVelocityPlacementUIController?.Initialize();
        references.pendingVelocityPlacementController.Initialize(ctx, references.manualVelocityPlacementUIController);
        references.satelliteSpawner.Initialize(ctx);
        references.randomSatelliteSpawner.Initialize(references.objectPlacementManager,
            references.uIRoot.PlacementUI, references.bodyService);
        references.rocketThrustAudio.Initialize(ctx.ThrustController);
        references.tutorialController.Initialize(ctx, references.freeCamera);
        references.attitudeUIController.Initialize(ctx.CameraController, ctx.ManeuverNodeManager,
            ctx.BodyRuntimeCoordinator, ctx.Changes);
        references.constellationTrajectoryOverlay.Initialize(ctx);
        references.constellationIndicatorController.Initialize(ctx.CameraController, ctx.ConstellationRegistry,
            ctx.UIRoot, ctx.TrajectoryRenderer);
        references.nBodyVectorOverlayController.Initialize(ctx.UIRoot, ctx.CameraController, ctx.BodyService);
    }

    private void OnDestroy()
    {
        ctx?.Approaches?.Dispose();
        ctx?.SetSurvey(null);
    }
}
