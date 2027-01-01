using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

public sealed partial class ConstellationRegistry : MonoBehaviour
{
    private readonly List<ConstellationRecord> constellations = new();
    private readonly Dictionary<NBody, ConstellationPlaneRecord> planeByBody = new();
    private readonly Dictionary<string, ConstellationRecord> constellationById = new();

    private SimContext context;
    private BodyService bodyService;
    internal int LayoutVersion { get; private set; }
    internal FormationMonitor Monitor { get; private set; }

    // Membership and layout changes invalidate the tracking dropdown. A burn
    // only changes a member's flight state, leaving the same entries in place.
    public event Action Changed;

    public IReadOnlyList<ConstellationRecord> Constellations => constellations;
    internal int MemberCount => planeByBody.Count;

    internal void Initialize(SimContext ctx)
    {
        Unsubscribe();
        context = ctx;
        bodyService = ctx.BodyService;
        if (bodyService != null)
            bodyService.BodyRemoved += HandleBodyRemoved;
        if (bodyService && ctx.BodyRuntimeCoordinator)
            Monitor = new FormationMonitor(ctx, this);
    }

    private void OnDestroy() => Unsubscribe();

    private void Unsubscribe()
    {
        Monitor?.Dispose();
        Monitor = null;
        if (bodyService != null)
            bodyService.BodyRemoved -= HandleBodyRemoved;
    }

    private void LayoutChanged()
    {
        LayoutVersion++;
        Changed?.Invoke();
    }

    private void HandleBodyRemoved(NBody body)
    {
        if (ReferenceEquals(body, null) || !planeByBody.TryGetValue(body, out var plane))
            return;

        planeByBody.Remove(body);
        plane.RemoveMember(body);
        // Preserve empty plane slots while the design still has live members.
        if (constellationById.TryGetValue(plane.ConstellationId, out var group))
        {
            if (group.Planes.All(p => p.Members.Count == 0))
            {
                constellationById.Remove(group.Id);
                constellations.Remove(group);
            }
            else Monitor?.Sample(group, plane);
        }
        if (body && body.TryGetComponent<ConstellationMember>(out var member)) member.Spacing = default;
        LayoutChanged();
    }

    public ConstellationRecord RegisterConstellation(
        string id,
        ConstellationDefinition definition,
        IReadOnlyList<NBody> members)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Constellation id is required.", nameof(id));

        if (definition.Planes <= 0)
            throw new ArgumentException("Constellation must have at least one plane.", nameof(definition));

        // A layout edit can reuse both the group ID and the satellite objects.
        if (constellationById.TryGetValue(id, out var record))
            foreach (var oldPlane in record.Planes)
                foreach (var oldBody in oldPlane.Members)
                {
                    planeByBody.Remove(oldBody);
                    if (oldBody && oldBody.TryGetComponent<ConstellationMember>(out var oldMember))
                        oldMember.Spacing = default;
                }

        var planes = new List<ConstellationPlaneRecord>(definition.Planes);
        for (int plane = 0; plane < definition.Planes; plane++)
            planes.Add(new ConstellationPlaneRecord(id, definition.NamePrefix, plane));

        if (members != null)
        {
            for (int i = 0; i < members.Count; i++)
            {
                NBody body = members[i];
                if (body == null)
                    continue;

                var member = body.GetComponent<ConstellationMember>();
                if (member == null || member.constellationId != id)
                    continue;

                ConstellationPlaneRecord plane = member.planeIndex >= 0 && member.planeIndex < planes.Count
                    ? planes[member.planeIndex]
                    : null;

                if (plane == null)
                    continue;

                plane.AddMember(body);
                planeByBody[body] = plane;
            }
        }

        // Preserve references held by the map and navigation when editing a layout.
        if (record != null)
            record.ReplaceLayout(definition, planes);
        else
        {
            record = new ConstellationRecord(id, definition, planes);
            constellations.Add(record);
            constellationById[id] = record;
        }
        Monitor?.Sample(record);

        LayoutChanged();
        return record;
    }

    public bool TryGetConstellation(string id, out ConstellationRecord record)
    {
        if (!string.IsNullOrWhiteSpace(id) && constellationById.TryGetValue(id, out record))
            return true;

        record = null;
        return false;
    }

    public bool TryGetPlaneForBody(NBody body, out ConstellationRecord constellation, out ConstellationPlaneRecord plane)
    {
        constellation = null;
        plane = null;

        if (body == null || !planeByBody.TryGetValue(body, out plane) || plane == null)
            return false;

        return TryGetConstellation(plane.ConstellationId, out constellation);
    }

    internal ConstellationRecord GroupOf(NBody body) =>
        body && TryGetPlaneForBody(body, out var group, out _) ? group : null;

    public bool IsConstellationMember(NBody body)
    {
        return body != null && planeByBody.ContainsKey(body);
    }

    public bool HasDepartedIdeal(NBody body)
    {
        if (body == null || !planeByBody.ContainsKey(body))
            return false;

        var member = body.GetComponent<ConstellationMember>();
        return member != null && member.hasDepartedIdealSlot;
    }

    public void MarkDepartedIdeal(NBody body)
    {
        if (body == null || !planeByBody.ContainsKey(body))
            return;

        var member = body.GetComponent<ConstellationMember>();
        if (member == null)
            return;

        if (member.hasDepartedIdealSlot)
            return;

        member.MarkDepartedFromIdeal();
    }
}
