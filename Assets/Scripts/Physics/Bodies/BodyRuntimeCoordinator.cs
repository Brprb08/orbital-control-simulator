using UnityEngine;
using System.Collections.Generic;
using TMPro;
using System.Linq;
using System;
using Unity.Mathematics;

/// <summary>
/// Coordinates runtime state and management of NBody objects.
/// Links the BodyService, UI elements, and simulation systems to maintain
/// synchronized body registration, tracking, and removal during play.
/// </summary>
public class BodyRuntimeCoordinator : MonoBehaviour
{
    public const float BaseSimulationStep = 0.02f;
    private const float MaxDistanceFromEarth = SimulationLimits.MaxBodyDistanceUnits;

    [Header("References - Scripts")]
    public NBody CentralBody => bodyService != null ? bodyService.CentralBody : null;

    private BodyService bodyService;
    private SimContext ctx;
    private ConstellationNavigationController constellationNavigation;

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
        IsTrackedBurnInProgress || ctx?.CameraTracker?.CurrentBody?.isThrusting == true;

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

    [Header("References - UI")]
    public TMP_Dropdown bodyDropdown;
    public ConfirmDialog confirmDialog;

    [Header("Satellite Impact")]
    [Tooltip("Optional explosion prefab spawned at satellite contact.")]
    [SerializeField] private GameObject impactEffectPrefab;
    [SerializeField, Min(0.01f)] private float impactEffectScale = 1f;
    [Tooltip("Grow the effect as the camera zooms out, up to Max Camera Scale.")]
    [SerializeField] private bool scaleImpactWithCameraDistance;
    [Tooltip("Camera distance in scene units at which the prefab keeps its normal size.")]
    [SerializeField, Min(0.001f)] private float impactScaleReferenceDistance = 1f;
    [SerializeField, Min(1f)] private float impactMaxCameraScale = 10f;
    [Tooltip("Real seconds to hold the impact before removing satellites and switching tracking.")]
    [SerializeField, Range(5f, 10f)] private float impactHoldSeconds = 7f;
    private readonly Dictionary<NBody, double> impactRemovalTimes = new();
    private double impactMessageUntil;
    private GUIStyle impactMessageStyle;

    private readonly List<NBody> _pendingRemovals = new();
    private readonly HashSet<NBody> _pendingRemovalSet = new();
    /// <summary>Raised after impact state is captured and before the affected satellites are removed.</summary>
    public event Action<NBody, NBody, double3> SatellitesCollided;

    /// <summary>
    /// Initializes connections between body services, visibility controllers,
    /// and dropdown managers. Called by <see cref="SimulationBootstrap"/>.
    /// </summary>
    public void Initialize(SimContext ctx)
    {
        this.ctx = ctx;
        bodyService = ctx.BodyService;
        constellationNavigation = new ConstellationNavigationController(ctx);
    }

    // Cleanup also runs while simulation time is paused or no satellites remain active.
    private void Update()
    {
        if (impactRemovalTimes.Count > 0) FlushPendingRemovals();
    }

    private void OnGUI()
    {
        if (!Application.isPlaying || Time.realtimeSinceStartupAsDouble >= impactMessageUntil)
            return;
        if (impactMessageStyle == null)
            impactMessageStyle = new GUIStyle(GUI.skin.box)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 24,
                fontStyle = FontStyle.Bold
            };
        GUI.Box(new Rect((Screen.width - 320f) * 0.5f, 32f, 320f, 56f), "Impact confirmed", impactMessageStyle);
    }

    internal event System.Action SimulationAdvanced;

    public void AdvanceSimulation(float deltaTime)
    {
        if (!float.IsFinite(deltaTime) || deltaTime < 0f) return;
        // The legacy save counter has a narrower range than the flight clock.
        if (simulationStep < int.MaxValue) simulationStep++;
        accumulatedSimulationTime += deltaTime;
        // Sandbox suspends transmission, but deadlines still advance with the flight clock.
        if (ctx?.GroundControl == false) ctx.Uplinks.Expire();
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

    internal bool IsPendingRemoval(NBody body) => _pendingRemovalSet.Contains(body);

    internal void HandleSatelliteCollision(NBody a, NBody b, double3 position)
    {
        if (a == null || b == null || IsPendingRemoval(a) || IsPendingRemoval(b))
            return;
        QueueRemoval(a);
        QueueRemoval(b);
        if (Application.isPlaying)
        {
            float hold = Mathf.Clamp(impactHoldSeconds, 5f, 10f);
            double deadline = Time.realtimeSinceStartupAsDouble + hold;
            impactMessageUntil = deadline;
            HoldImpactBody(a, position, deadline);
            HoldImpactBody(b, position, deadline);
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

    private void HoldImpactBody(NBody body, double3 position, double deadline)
    {
        impactRemovalTimes[body] = deadline;
        body.StopThrust();
        body.state.position = position;
        body.state.velocity = double3.zero;
        body.SyncAfterBatch(position);
        body.enabled = false;
        if (body.TryGetComponent(out AttitudeController attitude)) attitude.enabled = false;
        foreach (Renderer visual in body.GetComponentsInChildren<Renderer>(true))
            visual.enabled = false;
        foreach (Collider collider in body.GetComponentsInChildren<Collider>(true))
            collider.enabled = false;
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

    internal bool HasHeldImpacts => impactRemovalTimes.Count != 0;
    internal bool IsImpactHeld(NBody body) => HasHeldImpacts && body != null && impactRemovalTimes.ContainsKey(body);

    internal void CheckPostStepRemoval(NBody body)
    {
        if (body == null || body.isCentralBody)
            return;

        NBody earth = bodyService != null ? bodyService.CentralBody : null;
        if (earth == null || earth == body)
            return;

        CheckSatellitePosition(body, earth);
    }

    internal void CheckSatellitePosition(NBody body, NBody earth)
    {
        double3 offset = body.state.position - earth.state.position;
        double distanceSq = math.lengthsq(offset);
        if (Wgs84.Inside(offset, earth.radius, Math.Max(0, body.radius)))
        {
            Debug.Log($"[NBODY]: [COLLISION] {body.name} collided with Earth");
            HandleCollision(body, earth);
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
            _pendingRemovals.Add(body);
        }
    }

    public void FlushPendingRemovals()
    {
        if (_pendingRemovals.Count == 0)
            return;

        bool removedAny = false;
        for (int i = 0; i < _pendingRemovals.Count;)
        {
            var remove = _pendingRemovals[i];
            if (remove != null && impactRemovalTimes.TryGetValue(remove, out double deadline) &&
                Time.realtimeSinceStartupAsDouble < deadline)
            {
                i++;
                continue;
            }
            if (remove == null || !bodyService.Bodies.Contains(remove))
            {
                _pendingRemovals.RemoveAt(i);
                _pendingRemovalSet.Remove(remove);
                if (!ReferenceEquals(remove, null)) impactRemovalTimes.Remove(remove);
                continue;
            }

            remove.StopThrust();
            ClearNodeStateForBody(remove);

            RetargetBeforeRemoval(remove);

            bodyService.Deregister(remove);

            _pendingRemovals.RemoveAt(i);
            _pendingRemovalSet.Remove(remove);
            impactRemovalTimes.Remove(remove);
            removedAny = true;

            // Edit Mode has no end-of-frame destruction queue.
            if (Application.isPlaying) Destroy(remove.gameObject);
            else DestroyImmediate(remove.gameObject);
        }

        if (removedAny) ctx.BodyDropdownManager?.UpdateDropdownSelection();
    }

    public void RemoveSatellite()
    {
        var target = ctx.CameraTracker?.CurrentBody;
        if (!CanRemove(target) || ctx.TimeController?.IsPlanningHeld == true) return;
        // Freeze the target and membership while the player reviews the selection.
        // A planning hold preserves an existing pause or warp on either exit.
        ctx.TimeController?.BeginPlanningHold();
        void ResumeClock() => ctx.TimeController?.EndPlanningHold();
        var registry = ctx.ConstellationRegistry;
        if (!registry || !registry.TryGetPlaneForBody(target, out var group, out var plane))
        {
            confirmDialog.Show($"Remove {target.name}?", () =>
            {
                if (CanRemove(target)) RemoveConfirmed(new[] { target });
            }, ResumeClock);
            return;
        }

        var planeMembers = plane.Members.ToArray();
        var allMembers = group.Planes.SelectMany(p => p.Members).ToArray();
        confirmDialog.ShowRemoval(target.name, plane.DisplayName, planeMembers.Length, group.Name, allMembers.Length, scope =>
        {
            // A collision or a layout change can invalidate the displayed count while the panel is open.
            if (!CanRemove(target) || !registry.TryGetPlaneForBody(target, out var current, out var currentPlane) ||
                current != group || currentPlane != plane) return;
            if (scope == RemovalScope.Satellite) RemoveConfirmed(new[] { target });
            else if (scope == RemovalScope.Plane && plane.Members.SequenceEqual(planeMembers)) RemoveConfirmed(planeMembers);
            else if (scope == RemovalScope.Constellation && group.Planes.SelectMany(p => p.Members).SequenceEqual(allMembers))
                RemoveConfirmed(allMembers);
        }, ResumeClock);
    }

    private bool CanRemove(NBody target) =>
        ctx.CanPlace && target && !target.isCentralBody && target.CompareTag("Satellite") &&
        target == ctx.CameraTracker?.CurrentBody && !IsPendingRemoval(target) &&
        bodyService.Bodies.Contains(target);

    private void RemoveConfirmed(NBody[] members)
    {
        if (members.Any(b => !b || IsPendingRemoval(b))) return;
        // Mark the entire selection before retargeting so the camera only moves once.
        foreach (var body in members) QueueRemoval(body);
        bodyService.BeginBulkRegistration();
        try { FlushPendingRemovals(); }
        finally { bodyService.EndBulkRegistration(); }
    }

    private void RetargetBeforeRemoval(NBody removed)
    {
        var tracker = ctx.CameraTracker;
        if (tracker == null || tracker.CurrentBody != removed)
            return;

        NBody replacement = constellationNavigation.FindRemovalReplacement(removed, _pendingRemovalSet);
        if (replacement == null)
        {
            tracker.BreakToFreeCam();
            return;
        }

        bool removingConstellationMember = ctx.ConstellationRegistry != null &&
            ctx.ConstellationRegistry.IsConstellationMember(removed);
        if (removingConstellationMember && ctx.CameraController != null)
            ctx.CameraController.TrackBodyPreservingCameraMode(replacement);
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
