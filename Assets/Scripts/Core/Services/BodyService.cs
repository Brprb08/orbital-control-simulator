using UnityEngine;
using System.Collections.Generic;
using System.Linq;
using System;

/// <summary>Discovers and registers simulation bodies and publishes membership changes.</summary>
public class BodyService : MonoBehaviour, IBodyService
{
    private readonly List<NBody> _bodies = new();
    private readonly HashSet<NBody> registered = new();
    private readonly List<NBody> predictionSources = new();
    private int sourceFrame = -1;
    internal int MembershipVersion { get; private set; }

    // Prediction and the Kepler display must agree about additional attractors.
    internal static bool IsPredictionSource(NBody body) => body.isCentralBody || body.CompareTag("Planet");

    // A bulk spawn runs Start for the entire fleet in one frame. Scan once,
    // preserving the existing per-body snapshot and central-body ordering.
    internal List<NBody> PredictionSourcesFor(NBody owner)
    {
        if (sourceFrame != Time.frameCount)
        {
            predictionSources.Clear();
            foreach (var body in _bodies)
            {
                if (!body || !IsPredictionSource(body)) continue;
                if (body.isCentralBody) predictionSources.Insert(0, body);
                else predictionSources.Add(body);
            }
            sourceFrame = Time.frameCount;
        }
        var result = new List<NBody>(predictionSources);
        result.Remove(owner);
        return result;
    }
    public IReadOnlyList<NBody> Bodies => _bodies;
    internal bool IsRegistered(NBody body) => body && registered.Contains(body);
    public NBody CentralBody => _central;
    public int SatelliteCount { get; private set; }
    private int SatelliteLimit => ctx?.Mission?.SatelliteLimit ?? SimulationLimits.MaxSatellites;
    public int RemainingSatelliteSlots => Math.Max(0, SatelliteLimit - SatelliteCount);
    internal string LimitMessage => SatelliteLimit == SimulationLimits.MaxSatellites
        ? SimulationLimits.SatelliteLimitMessage : $"Mission satellite limit reached ({SatelliteLimit}).";
    private static bool CountsTowardLimit(NBody body) => !body.isCentralBody && !body.CompareTag("Planet");
    private NBody _central;
    private SimContext ctx;
    private BodyPhysicsStepper physicsStepper;
    private int _bulkRegistrationDepth;
    private bool _membershipDirty;

    // Retained here to preserve scene serialization and the existing fixed-update order.
    public bool DrivePhysics = true;

    public event Action<NBody> BodyAdded;
    public event Action<NBody> BodyRemoved;
    internal event Action MembershipChanged;

    public void Initialize(SimContext ctx)
    {
        physicsStepper?.Dispose();
        this.ctx = ctx;

        var bodies = FindObjectsByType<NBody>(FindObjectsSortMode.None)
            .OrderByDescending(b => b.isCentralBody)
            .ThenBy(b => b.name, StringComparer.OrdinalIgnoreCase);

        foreach (var body in bodies)
            Register(body);

        physicsStepper = new BodyPhysicsStepper(this, ctx);
    }

    private void FixedUpdate()
    {
        // Unity may still dispatch queued ticks when warp drops just before a pause.
        if (DrivePhysics && (ctx?.TimeController == null || ctx.TimeController.ActiveTimeScale > 0))
        {
            float stepDt = ctx?.TimeController != null
                ? ctx.TimeController.SimulationStepSeconds
                : Time.fixedDeltaTime;
            physicsStepper?.Step(Mathf.Max(0f, stepDt));
        }
    }

    private void OnDestroy() => physicsStepper?.Dispose();

    public void Register(NBody body)
    {
        if (!body || registered.Contains(body)) return;
        if (ctx == null) { Debug.LogError("[BodyService] ctx is NULL at Register!"); return; }
        bool satellite = CountsTowardLimit(body);
        if (satellite && RemainingSatelliteSlots == 0)
        {
            Debug.LogWarning(LimitMessage);
            return;
        }

        body.Initialize(ctx);
        SatelliteSizing.ApplyVisualScale(body);

        _bodies.Add(body);
        registered.Add(body);
        MembershipVersion++;
        sourceFrame = -1;
        if (satellite) SatelliteCount++;
        if (body.isCentralBody) { _central = body; }

        if (!body.TryGetComponent(out AttitudeController att))
            att = body.gameObject.AddComponent<AttitudeController>();

        if (!body.isCentralBody)
        {
            att.Initialize(ctx);
        }
        else
        {
            // Central body, no attitude logic
            att.enabled = false;
        }

        ctx.LineVisibilityController?.RegisterNBody(body);
        BodyAdded?.Invoke(body);

        NotifyMembershipChanged();
    }

    public void Deregister(NBody body)
    {
        if (!body) return;
        if (!_bodies.Remove(body)) return;
        if (body.isThrusting) body.StopThrust();
        // Deregistration can precede destruction or leave an object alive for reuse.
        if (body.TryGetComponent<AttitudeController>(out var attitude))
        {
            attitude.UnbindTrackingEvents();
            attitude.enabled = false;
        }
        ctx?.Uplinks.RemoveBody(body);
        if (ctx?.ManeuverNodeManager != null) ctx.ManeuverNodeManager.CancelFor(body);
        else body.ClearOnboard();
        registered.Remove(body);
        MembershipVersion++;
        sourceFrame = -1;
        if (CountsTowardLimit(body)) SatelliteCount--;

        if (body == _central) { _central = null; }

        BodyRemoved?.Invoke(body);
        NotifyMembershipChanged();
    }

    public void BeginBulkRegistration()
    {
        _bulkRegistrationDepth++;
    }

    public void EndBulkRegistration()
    {
        if (_bulkRegistrationDepth <= 0)
            return;

        _bulkRegistrationDepth--;
        if (_bulkRegistrationDepth > 0)
            return;

        if (_membershipDirty)
        {
            _membershipDirty = false;
            MembershipChanged?.Invoke();
        }
    }

    private void NotifyMembershipChanged()
    {
        if (_bulkRegistrationDepth > 0)
        {
            _membershipDirty = true;
            return;
        }

        MembershipChanged?.Invoke();
    }

    /// <summary>
    /// Returns all registered bodies tagged as <c>Satellite</c>.
    /// </summary>
    public IReadOnlyList<NBody> GetSatellites()
        => _bodies.Where(b => b.CompareTag("Satellite")).ToList();

}
