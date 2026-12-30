using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

// A paused edit owns a snapshot of the affected slots. No scene writes until Commit.
internal sealed class OrbitEdit
{
    private readonly SimContext ctx;
    internal readonly NBody Target, Earth;
    internal readonly ConstellationRecord Group;
    internal readonly List<NBody> Members = new();
    private readonly HashSet<string> memberIds = new();
    internal readonly double Mu;
    internal readonly double RadiusKm;
    internal readonly double Unit = SimulationUnits.MetersPerUnit;
    internal IReadOnlyList<ConstellationGenerator.MemberSpawn> Draft { get; private set; }
    internal ConstellationDefinition Design { get; private set; }
    internal int Focus { get; private set; }
    internal bool ClearsPlan => Members.Exists(ctx.ManeuverNodeManager.PlanUses) ||
        ctx.Uplinks.UsesOrbit(memberIds) || ctx.Maintenance.UsesOrbit(memberIds);
    internal int Delta => Draft.Count - Members.Count;
    internal int Limit => Group == null ? 1 : Math.Min(ctx.ObjectPlacementManager.ConstellationLimit,
        Members.Count + ctx.BodyService.RemainingSatelliteSlots);

    internal OrbitEdit(SimContext context, NBody target, ConstellationRecord group)
    {
        ctx = context;
        Target = target;
        Earth = ctx.BodyService.CentralBody;
        Group = group;
        Mu = PhysicsConstants.MuMeters(Earth);
        // Orbital element inputs reference the equatorial radius at every latitude.
        RadiusKm = PhysicsConstants.EarthRadiusMeters / SimulationUnits.MetersPerKilometer;
        if (group == null) Members.Add(target);
        else foreach (var plane in group.Planes) Members.AddRange(plane.Members);
        foreach (var body in Members) memberIds.Add(body.ScenarioId);
    }

    private static double Angle(double3 from, double3 to, double3 axis)
    {
        double degrees = math.degrees(math.atan2(math.dot(math.cross(from, to), axis), math.dot(from, to)));
        return (degrees + 360) % 360;
    }

    internal bool Read(out ConstellationDefinition value)
    {
        if (Group != null) { value = Group.Definition; return true; }
        value = default;
        var r = (Target.state.position - Earth.state.position).xzy * Unit;
        var v = (Target.state.velocity - Earth.state.velocity).xzy * Unit;
        var h = math.cross(r, v);
        var normal = math.normalizesafe(h);
        var ecc = math.cross(v, h) / Mu - math.normalizesafe(r);
        double e = math.length(ecc);
        double a = 1 / (2 / math.length(r) - math.lengthsq(v) / Mu);
        if (!(a > 0 && e < 1 && math.lengthsq(normal) > .5)) return false;
        var north = new double3(0, 0, 1);
        var node = math.cross(north, normal);
        // At the singularities use longitude or argument of latitude.
        if (math.length(node) < 1e-8) node = new double3(1, 0, 0);
        var peri = e < 1e-8 ? node : ecc;
        value = new ConstellationDefinition(Target.name, Target.DryMassKilograms, a, e,
            math.degrees(math.acos(math.clamp(normal.z, -1, 1))), Angle(node, peri, normal),
            Angle(new double3(1, 0, 0), node, north), 360, 1, 1, 0, Angle(peri, r, normal), Target.FuelMassKilograms);
        return true;
    }

    internal bool Prepare(ConstellationDefinition design, out string error)
    {
        Draft = null;
        if (!PlacementSafety.TryValidateOrbit(design.SemiMajorAxisMeters, design.Eccentricity,
            RadiusKm * 1000, Unit, out error)) return false;
        if (Group != null)
        {
            error = design.ValidationError();
            if (error != null) return false;
        }
        try
        {
            var proposed = ConstellationGenerator.Generate(design, Mu, Unit, Limit);
            var slot = Target.GetComponent<ConstellationMember>();
            Focus = 0;
            foreach (var item in proposed)
            {
                if (!PlacementSafety.TryValidateGeneratedOrbit(item.Spawn, Mu, RadiusKm * 1000, Unit, out error))
                    return false;
                if (slot && item.PlaneIndex == slot.planeIndex && item.SlotIndex == slot.slotIndex)
                    Focus = item.MemberIndex - 1;
            }
            Design = design;
            Draft = proposed;
            if (Group != null && !PlacementSafety.ClearAtEpoch(proposed, ctx.BodyService, out error, Members, AssignSlots(out _)))
            {
                Draft = null;
                return false;
            }
            return true;
        }
        catch (ArgumentException ex) { error = ex.Message; return false; }
    }

    internal bool CanApply(out string error)
    {
        if (!ctx.CanEditOrbits || (!ctx.CanPlace && Draft != null && Delta != 0))
        {
            error = "This edit is locked for the mission.";
            return false;
        }
        error = "Selection changed. Cancel and reopen the editor.";
        if (!Target || Draft == null || Draft.Count > Limit || !ctx.TimeController.IsPlanningHeld) return false;
        foreach (var body in Members)
        {
            if (!body || !body.isActiveAndEnabled || ctx.BodyRuntimeCoordinator.IsPendingRemoval(body)) return false;
            if (body.isThrusting || ctx.BodyRuntimeCoordinator.IsTrackedBurnInProgress)
            {
                error = "Stop thrust or finish the active burn before editing.";
                return false;
            }
        }
        error = null;
        return true;
    }

    private void SetState(NBody body, PlacementSpawnBuilder.SpawnData spawn)
    {
        body.state.position = Earth.state.position + spawn.ExactPosition;
        body.state.velocity = Earth.state.velocity + spawn.ExactVelocity;
        ctx.Survey?.OrbitEdited(body);
        body.RestoredState = true;
        body.SyncAfterBatch();
    }

    internal NBody Commit()
    {
        if (!CanApply(out string error)) throw new InvalidOperationException(error);
        ctx.Scenarios?.Modified();
        ctx.Uplinks.WithdrawForOrbitEdit(memberIds);
        ctx.Maintenance.OrbitEdited(memberIds);
        foreach (var b in Members) ctx.ManeuverNodeManager.CancelFor(b);
        NBody focus = Target;
        if (Group == null)
        {
            SetState(Target, Draft[0].Spawn);
            ctx.ConstellationRegistry?.MarkDepartedIdeal(Target);
        }
        else focus = Reform();
        ctx.BodyService.InvalidateCoasts();
        if (Members.Contains(ctx.CameraTracker.CurrentBody) || ctx.CameraTracker.CurrentBody == focus)
            ctx.TrajectoryRenderer.RefreshEditedOrbit();
        return focus;
    }

    // The forecast and commit must reuse the same spacecraft in each slot.
    internal NBody[] AssignSlots(out List<NBody> spare)
    {
        spare = new List<NBody>(Members);
        if (Group == null) return new[] { Target };
        var slots = new Dictionary<(int, int), NBody>();
        foreach (var body in Members)
        {
            var meta = body.GetComponent<ConstellationMember>();
            slots.Add((meta.planeIndex, meta.slotIndex), body);
        }
        var assigned = new NBody[Draft.Count];
        foreach (var item in Draft)
            if (slots.TryGetValue((item.PlaneIndex, item.SlotIndex), out var same))
            {
                assigned[item.MemberIndex - 1] = same;
                spare.Remove(same);
            }

        for (int i = 0; i < assigned.Length && spare.Count > 0; i++)
        {
            if (assigned[i]) continue;
            var reuse = spare.Contains(ctx.CameraTracker.CurrentBody) ? ctx.CameraTracker.CurrentBody :
                spare.Contains(Target) ? Target : spare[0];
            assigned[i] = reuse;
            spare.Remove(reuse);
        }
        return assigned;
    }

    private NBody Reform()
    {
        var assigned = AssignSlots(out var spare);
        // Reuse displaced members before creating anything, even at the fleet limit.
        var spawner = ctx.ObjectPlacementManager.OrbitSpawner;
        spawner.BeginBulkSpawn();
        try
        {
            foreach (var item in Draft)
            {
                int i = item.MemberIndex - 1;
                var spawn = item.Spawn;
                if (!assigned[i])
                    assigned[i] = spawner.SpawnOrbit(spawn, false);
                var body = assigned[i];
                body.name = spawn.Name;
                SetState(body, spawn);
                if (!body.TryGetComponent<ConstellationMember>(out var meta))
                    meta = body.gameObject.AddComponent<ConstellationMember>();
                meta.Configure(Group.Id, Design.NamePrefix, item.PlaneIndex, item.SlotIndex, item.MemberIndex);
            }
            if (spare.Contains(ctx.CameraTracker.CurrentBody))
                ctx.CameraController.TrackBodyPreservingCameraMode(assigned[0]);
            foreach (var removed in spare)
            {
                ctx.BodyService.Deregister(removed);
                UnityEngine.Object.Destroy(removed.gameObject);
            }
            ctx.ConstellationRegistry.RegisterConstellation(Group.Id, Design, assigned);
        }
        finally { spawner.EndBulkSpawn(); }
        ctx.BodyDropdownManager.RebuildOptionsAndSelection();
        return spare.Contains(Target) ? assigned[0] : Target;
    }
}
