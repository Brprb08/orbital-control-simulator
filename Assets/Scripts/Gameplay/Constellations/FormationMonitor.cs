using System;

// Bridges live flight state to the plane calculation. No panel or camera
// needs to be open. A large step samples only the state that actually exists.
internal sealed class FormationMonitor : IDisposable
{
    internal const double IntervalSeconds = 100;
    private readonly SimContext ctx;
    private readonly ConstellationRegistry registry;
    private readonly BodyRuntimeCoordinator clock;
    private readonly FormationSpacing spacing = new();
    private FormationSpacing.Sample[] samples = Array.Empty<FormationSpacing.Sample>();
    private ConstellationMember[] members = Array.Empty<ConstellationMember>();
    private double nextSample;

    internal FormationMonitor(SimContext ctx, ConstellationRegistry registry)
    {
        this.ctx = ctx;
        this.registry = registry;
        clock = ctx.BodyRuntimeCoordinator;
        nextSample = NextBoundary(clock.SimulationTimeSeconds);
        clock.SimulationAdvanced += Tick;
    }

    public void Dispose() => clock.SimulationAdvanced -= Tick;

    private static double NextBoundary(double now) => (Math.Floor(now / IntervalSeconds) + 1) * IntervalSeconds;

    private void Tick()
    {
        if (clock.SimulationTimeSeconds >= nextSample) Refresh();
    }

    internal void Refresh()
    {
        nextSample = NextBoundary(clock.SimulationTimeSeconds);
        var groups = registry.Constellations;
        for (int i = 0; i < groups.Count; i++) Sample(groups[i]);
    }

    // Read a fresh snapshot for planning without advancing the live drift timer.
    internal FormationSpacing.Sample Read(NBody body, ConstellationMember member, string receivingBatch = null)
    {
        if (!body.isActiveAndEnabled || clock.IsPendingRemoval(body) || clock.IsImpactHeld(body))
            return new FormationSpacing.Sample { Slot = -1 };
        var manager = ctx.ManeuverNodeManager;
        var ticket = ctx.Uplinks?.First(body);
        return new FormationSpacing.Sample {
            Slot = member.slotIndex, Plane = member.planeIndex,
            Position = body.state.position,
            Velocity = body.state.velocity,
            Busy = body.isThrusting || (manager ? manager.PlanUses(body) : body.NextCommand != null) ||
                   ticket != null && (receivingBatch == null || ticket.Data.batch != receivingBatch &&
                       ticket.Data.cancelMaintenance != receivingBatch) ||
                   ctx.Maintenance.Busy(body, receivingBatch),
            Excluded = member.MaintenanceExcluded,
            Reading = member.Spacing
        };
    }

    internal void Sample(ConstellationRecord group)
    {
        var earth = ctx.BodyService.CentralBody;
        if (!earth || !ctx.CanCommandFleet) return;
        double mu = PhysicsConstants.GDouble * earth.TotalMassKilograms;
        for (int plane = 0; plane < group.Planes.Count; plane++)
        {
            var record = group.Planes[plane];
            var bodies = record.Members;
            if (bodies.Count == 0) continue;
            if (bodies.Count > samples.Length)
            {
                samples = new FormationSpacing.Sample[bodies.Count];
                members = new ConstellationMember[bodies.Count];
            }
            int count = 0;
            for (int i = 0; i < bodies.Count; i++)
            {
                var body = bodies[i];
                if (!body || !body.TryGetComponent<ConstellationMember>(out var member)) continue;
                members[count] = member;
                samples[count++] = Read(body, member);
            }
            record.Spacing = spacing.Measure(samples, count, group.Definition, mu, clock.SimulationTimeSeconds);
            for (int i = 0; i < count; i++)
            {
                members[i].Spacing = samples[i].Reading;
                members[i] = null;
            }
        }
    }
}
