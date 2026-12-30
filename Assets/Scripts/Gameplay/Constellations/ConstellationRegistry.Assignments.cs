using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Slot assignments are ground records. They do not change flight state,
// transmit a command, enlist a survey recorder or declare a transfer complete.
public sealed partial class ConstellationRegistry
{
    internal string CheckSlotChange(NBody body, ConstellationRecord group, int plane, int slot, bool release)
    {
        if (context == null || context.IsMission || !context.CanCommandFleet)
            return "Slot changes are available in the sandbox.";
        if (group == null || !TryGetConstellation(group.Id, out var live) || group != live ||
            group.GetPlane(plane) == null || slot < 0 || slot >= group.Definition.SatellitesPerPlane)
            return "The slot is no longer available.";
        if (!body || !bodyService.IsRegistered(body) || !body.isActiveAndEnabled || body.isCentralBody ||
            body.isReferenceOrbit || context.BodyRuntimeCoordinator.IsPendingRemoval(body))
            return "The spacecraft is no longer available.";

        if (release)
        {
            if (!planeByBody.TryGetValue(body, out var record) || record != group.GetPlane(plane) ||
                !body.TryGetComponent<ConstellationMember>(out var member) || member.slotIndex != slot)
                return "The assignment changed.";
            if (group.Planes.Sum(p => p.Members.Count) <= 1)
                return "Keep one member to retain this constellation.";
        }
        else
        {
            if (IsConstellationMember(body) || body.TryGetComponent<ConstellationMember>(out _))
                return "Choose an independent spacecraft.";
            foreach (var other in group.GetPlane(plane).Members)
                if (other && other.TryGetComponent<ConstellationMember>(out var taken) && taken.slotIndex == slot)
                    return "The slot is already occupied.";
        }
        if (body.isThrusting || body.NextCommand != null ||
            context.ManeuverNodeManager && context.ManeuverNodeManager.PlanUses(body))
            return "Finish or cancel this spacecraft's maneuver first.";
        var ids = new HashSet<string> { body.ScenarioId };
        if (context.Uplinks.UsesOrbit(ids) || context.Maintenance.UsesOrbit(ids))
            return "A radio command or correction still uses this spacecraft.";
        return null;
    }

    internal string AssignSlot(NBody body, ConstellationRecord group, int plane, int slot)
    {
        string error = CheckSlotChange(body, group, plane, slot, false);
        if (error != null) return error;
        var metadata = body.gameObject.AddComponent<ConstellationMember>();
        metadata.Configure(group.Id, group.Name, plane, slot, plane * group.Definition.SatellitesPerPlane + slot + 1);
        metadata.MarkDepartedFromIdeal();
        var record = group.GetPlane(plane);
        record.AddMember(body);
        planeByBody.Add(body, record);
        Monitor?.Sample(group, record);
        LayoutChanged();
        return null;
    }

    internal string ReleaseSlot(NBody body, ConstellationRecord group, int plane, int slot)
    {
        string error = CheckSlotChange(body, group, plane, slot, true);
        if (error != null) return error;
        var metadata = body.GetComponent<ConstellationMember>();
        // Destroy is deferred in Play Mode. A same-frame snapshot must
        // already see an independent spacecraft.
        metadata.Configure(null, null, 0, 0, 0);
        if (Application.isPlaying) Destroy(metadata);
        else DestroyImmediate(metadata);
        HandleBodyRemoved(body);
        return null;
    }
}
