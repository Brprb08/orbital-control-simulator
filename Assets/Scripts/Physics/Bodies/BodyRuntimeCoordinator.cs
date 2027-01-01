using UnityEngine;
using System.Collections.Generic;
using System;
using Unity.Mathematics;

/// <summary>
/// Advances the simulation clock and coordinates collisions, removal and retargeting.
/// </summary>
public class BodyRuntimeCoordinator : MonoBehaviour
{
    public const float BaseSimulationStep = 0.02f;
    private const float MaxDistanceFromEarth = SimulationLimits.MaxBodyDistanceUnits;

    [Header("References - Scripts")]
    public NBody CentralBody => bodyService != null ? bodyService.CentralBody : null;

    private BodyService bodyService;
    private SimContext ctx;

    [Header("Body Tracking")]
    public IReadOnlyList<NBody> Bodies => bodyService != null ? bodyService.Bodies : Array.Empty<NBody>();

    [Header("Simulation Settings")]
    public int simulationStep = 0;
    [SerializeField] private double accumulatedSimulationTime;
    // Keep the legacy float view for UI/node storage; prediction and integration use the exact clock.
    public float simulationTime => (float)accumulatedSimulationTime;
    internal void RestoreClock(int step, double seconds)
    {
        simulationStep = step;
        accumulatedSimulationTime = seconds;
    }

    public double SimulationTimeSeconds => accumulatedSimulationTime;
    // Tracking constraints apply only to the displayed schedule. Saving must
    // also check for background thrust, including simultaneous fleet burns.
    public bool IsTrackedBurnInProgress => ctx?.ManeuverNodeManager?.TrackedBurnInProgress == true;
    internal bool IsTrackedSpacecraftThrusting =>
        IsTrackedBurnInProgress || ctx?.CameraController?.CurrentBody?.isThrusting == true;

    internal bool AnySpacecraftThrusting
    {
        get
        {
            var bodies = Bodies;
            for (int i = 0; i < bodies.Count; i++)
                if (bodies[i]?.isThrusting == true && bodies[i] != null) return true;
            return false;
        }
    }

    [Header("Satellite Impact")]
    [Tooltip("Optional explosion prefab spawned at satellite contact.")]
    [SerializeField] private GameObject impactEffectPrefab;
    [SerializeField, Min(0.01f)] private float impactEffectScale = 1f;
    [Tooltip("Grow the effect as the camera zooms out, up to Max Camera Scale.")]
    [SerializeField] private bool scaleImpactWithCameraDistance;
    [Tooltip("Camera distance in scene units at which the prefab keeps its normal size.")]
    [SerializeField, Min(0.001f)] private float impactScaleReferenceDistance = 1f;
    [SerializeField, Min(1f)] private float impactMaxCameraScale = 10f;
    [Tooltip("Real seconds before the detached particle effect is cleaned up.")]
    [SerializeField, Range(5f, 10f)] private float impactHoldSeconds = 7f;

    // The exact impact epoch is needed for observation samples earlier in
    // the same batch. A visual effect must never keep a spacecraft in flight.
    private readonly Dictionary<NBody, double> impactTimes = new();
    internal event Action<NBody, NBody, double, double> Impact;

    private readonly Queue<NBody> _pendingRemovals = new();
    private readonly HashSet<NBody> _pendingRemovalSet = new();
    /// <summary>Reports both satellites and their surface contact point before removal.</summary>
    public event Action<NBody, NBody, double3> SatellitesCollided;

    /// <summary>
    /// Initializes connections between body services, visibility controllers,
    /// and dropdown managers. Called by <see cref="SimulationBootstrap"/>.
    /// </summary>
    internal void Initialize(SimContext ctx)
    {
        this.ctx = ctx;
        bodyService = ctx.BodyService;
    }


    internal event System.Action SimulationAdvanced;

    // A flight observer may request an earlier synchronized sample within a
    // large tick. The integrator still advances the whole fleet and clock.
    internal Func<double> ObservationInterval { get; set; }
    internal bool EndTickRequested { get; private set; }
    internal void EndTickAtCurrentSample() => EndTickRequested = true;

    public void AdvanceSimulation(float deltaTime)
    {
        if (!float.IsFinite(deltaTime) || deltaTime < 0f) return;
        // The legacy save counter has a narrower range than the flight clock.
        if (simulationStep < int.MaxValue) simulationStep++;
        accumulatedSimulationTime += deltaTime;
        // Sandbox suspends transmission, but deadlines still advance with the flight clock.
        if (ctx?.GroundControl == false) ctx.Uplinks.Expire();
        EndTickRequested = false;
        SimulationAdvanced?.Invoke();
    }

    /// <summary>
    /// Handles body collisions, removes the lighter object, updates visuals and tracking,
    /// and ensures the camera and UI remain consistent.
    /// </summary>
    public void HandleCollision(NBody a, NBody b)
    {
        if (a == null || b == null || a == b || (a.isCentralBody && b.isCentralBody))
            return;

        // The central body is fixed and cannot be removed by an impact or escape.
        // Mass comparison only applies when both participants are satellites.
        var remove = a.isCentralBody ? b : b.isCentralBody ? a
            : (a.TotalMassKilograms < b.TotalMassKilograms ? a : b);
        QueueRemoval(remove);
    }

    internal bool IsPendingRemoval(NBody body) => _pendingRemovalSet.Count != 0 && _pendingRemovalSet.Contains(body);

    internal bool LostAt(NBody body, double at) => IsPendingRemoval(body) &&
        (!impactTimes.TryGetValue(body, out double impact) || impact <= at);

    internal void HandleEarthImpact(NBody body, double time)
    {
        if (!body || body.isCentralBody || IsPendingRemoval(body)) return;
        impactTimes[body] = time;
        QueueRemoval(body);
        Impact?.Invoke(body, CentralBody, time, 0);
    }

    internal void ResolveCollision(NBody a, NBody b, double3 position, double time, double speed)
    {
        if (!a || !b || a == b || IsPendingRemoval(a) || IsPendingRemoval(b)) return;
        impactTimes[a] = impactTimes[b] = time;
        QueueRemoval(a);
        QueueRemoval(b);
        Impact?.Invoke(a, b, time, speed);
        if (Application.isPlaying)
        {
            float hold = Mathf.Clamp(impactHoldSeconds, 5f, 10f);
            if (impactEffectPrefab != null)
            {
                GameObject effect = Instantiate(impactEffectPrefab, position.ToVector3(), Quaternion.identity);
                effect.SetActive(true);
                foreach (ParticleSystem particles in effect.GetComponentsInChildren<ParticleSystem>(true))
                {
                    var main = particles.main;
                    main.useUnscaledTime = true;
                    main.scalingMode = ParticleSystemScalingMode.Hierarchy;
                    particles.Play();
                }
                StartCoroutine(CleanupImpactEffect(effect, hold, effect.transform.localScale * Mathf.Max(0.01f, impactEffectScale)));
            }
        }
        SatellitesCollided?.Invoke(a, b, position);
        Debug.Log($"[NBODY]: [SATELLITE COLLISION] {a.name} and {b.name}");
    }

    private System.Collections.IEnumerator CleanupImpactEffect(GameObject effect, float hold, Vector3 baseScale)
    {
        double deadline = Time.realtimeSinceStartupAsDouble + hold;
        while (effect != null && Time.realtimeSinceStartupAsDouble < deadline)
        {
            Camera camera = Camera.main;
            float factor = scaleImpactWithCameraDistance && camera != null
                ? Mathf.Clamp(Vector3.Distance(camera.transform.position, effect.transform.position) /
                    Mathf.Max(0.001f, impactScaleReferenceDistance), 1f, Mathf.Max(1f, impactMaxCameraScale))
                : 1f;
            effect.transform.localScale = baseScale * factor;
            yield return null;
        }
        if (effect != null) Destroy(effect);
    }

    internal void CheckSatellitePosition(NBody body, NBody earth)
    {
        double3 offset = body.state.position - earth.state.position;
        double distanceSq = math.lengthsq(offset);
        if (Wgs84.Inside(offset, earth.radius, Math.Max(0, body.radius)))
        {
            Debug.Log($"[NBODY]: [COLLISION] {body.name} collided with Earth");
            HandleEarthImpact(body, SimulationTimeSeconds);
            return;
        }

        if (distanceSq > MaxDistanceFromEarth * MaxDistanceFromEarth)
        {
            Debug.Log(
                $"[NBODY]: [ESCAPE] {body.name} exceeded {MaxDistanceFromEarth * SimulationUnits.KilometersPerUnit:N0} km and is removed."
            );

            HandleCollision(body, earth);
        }
    }

    public void QueueRemoval(NBody body)
    {
        if (body == null || body.isCentralBody)
            return;

        if (_pendingRemovalSet.Add(body))
        {
            bodyService?.InvalidateCoasts();
            _pendingRemovals.Enqueue(body);
        }
    }

    public void FlushPendingRemovals()
    {
        if (_pendingRemovals.Count == 0)
            return;

        // BodyRemoved still fires in queue order. Rebuild the solver and UI
        // membership caches once, including removals queued by those callbacks.
        bodyService.BeginBulkRegistration();
        try
        {
            while (_pendingRemovals.Count > 0)
            {
                var remove = _pendingRemovals.Dequeue();
                try
                {
                    if (!ReferenceEquals(remove, null)) impactTimes.Remove(remove);
                    if (!bodyService.IsRegistered(remove)) continue;

                    remove.StopThrust();
                    ClearNodeStateForBody(remove);
                    RetargetBeforeRemoval(remove);
                    bodyService.Deregister(remove);
                }
                finally { _pendingRemovalSet.Remove(remove); }

                // Edit Mode has no end-of-frame destruction queue.
                if (Application.isPlaying) Destroy(remove.gameObject);
                else DestroyImmediate(remove.gameObject);
            }
        }
        finally { bodyService.EndBulkRegistration(); }
    }

    internal bool CanRemove(NBody target) =>
        ctx.CanPlace && target && !target.isCentralBody && target.CompareTag("Satellite") &&
        target == ctx.CameraController?.CurrentBody && !IsPendingRemoval(target) &&
        bodyService.IsRegistered(target);

    internal void RemoveConfirmed(NBody target, NBody[] members)
    {
        if (!CanRemove(target)) return;
        foreach (var body in members)
            if (!bodyService.IsRegistered(body) || body.isCentralBody || IsPendingRemoval(body)) return;

        // Mark the entire selection before retargeting so the camera only moves once.
        foreach (var body in members) QueueRemoval(body);
        FlushPendingRemovals();
    }

    private void RetargetBeforeRemoval(NBody removed)
    {
        var tracker = ctx.CameraController;
        if (tracker == null || tracker.CurrentBody != removed)
            return;

        NBody replacement = ConstellationNavigationController.FindRemovalReplacement(
            bodyService, ctx.ConstellationRegistry, removed, _pendingRemovalSet);
        if (replacement == null)
        {
            tracker.BreakToFreeCam();
            return;
        }

        bool removingConstellationMember = ctx.ConstellationRegistry != null &&
            ctx.ConstellationRegistry.IsConstellationMember(removed);
        if (removingConstellationMember)
            tracker.TrackBodyPreservingCameraMode(replacement);
        else
            tracker.TrackBody(replacement);
    }

    private void ClearNodeStateForBody(NBody body)
    {
        if (body == null || ctx == null)
            return;

        ManeuverNodeManager nodeManager = ctx.ManeuverNodeManager;
        ManeuverNode node = nodeManager != null ? nodeManager.CurrentNode : null;
        if (node == null || node.targetBody != body)
            return;

        nodeManager.ClearNode();
    }
}
