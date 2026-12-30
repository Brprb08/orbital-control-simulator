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
        if (!BootstrapValidator.TryValidate(references, out string error))
        {
            Debug.LogError(error);
            enabled = false;
            return;
        }

        var mission = MissionSession.Prepare(gameObject.scene);
        if (mission == null) ScenarioTransition.Prepare(gameObject.scene);
        ctx = SimContextFactory.Create(references);
        if (mission != null) ctx.ConfigureMission(mission.Rules);
        if (ctx.CanCommandFleet) ctx.Approaches = new ConjunctionMonitor(ctx);
        BootstrapSequence.Initialize(ctx, references, gameObject);
        references.uIRoot.References.Missions?.Initialize(ctx, references.satelliteSpawner);
        if (mission == null)
        {
            ctx.Scenarios = gameObject.AddComponent<ScenarioMenu>();
            ctx.Scenarios.Initialize(ctx, references.satelliteSpawner);
        }
    }

    private void OnDestroy()
    {
        ctx?.Approaches?.Dispose();
        ctx?.SetSurvey(null);
    }
}
