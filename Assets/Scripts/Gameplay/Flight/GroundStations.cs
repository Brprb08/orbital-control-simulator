using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Unity.Mathematics;
using Site = ScenarioData.Site;

internal readonly struct StationContact
{
    internal readonly int Site;
    internal readonly double Elevation, Range;
    internal StationContact(int site, double elevation, double range)
    {
        Site = site;
        Elevation = elevation;
        Range = range;
    }
}

// Station IDs survive reordering. A single record holds the direction and radio
// settings, so removing a site cannot misalign a parallel list of channel rules.
internal sealed class GroundStations
{
    private readonly List<Site> sites = new();
    private readonly Action<int> releaseStation;
    internal event Action Changed;

    internal GroundStations(Action<int> releaseStation) => this.releaseStation = releaseStation;
    internal int Count => sites.Count;
    internal int Budget { get; private set; }
    internal bool BudgetFull => Budget > 0 && Count >= Budget;
    internal int NextId { get; private set; } = 1;
    internal CoverageMask Mask { get; private set; } = new(180, 0);

    internal void SetMask(float width, float elevation)
    {
        if (Mask.Width == width && Mask.Elevation == elevation) return;
        Mask = new CoverageMask(width, elevation);
        Changed?.Invoke();
    }

    internal int Id(int index) => sites[index].id;
    internal Vector3 Direction(int index) => ScenarioSnapshot.Vec(sites[index].normal);
    internal bool HasLocalMask(int index) => sites[index].localMask;
    internal string Name(int index) => string.IsNullOrEmpty(sites[index].name)
        ? $"GS{Id(index):00}" : sites[index].name;
    internal StationRule Rule(int index, double epoch) => new(sites[index], Mask, epoch);

    // Immutable per-site inputs shared by contact forecasts and radio scheduling.
    // Workers never read the editable network or the map's current selection.
    internal readonly struct Sample
    {
        internal readonly double3 Normal, Surface;
        internal readonly StationRule Rule;
        internal Sample(double3 normal, float radius, StationRule rule)
        {
            Normal = normal;
            Surface = Wgs84.Surface(normal, radius);
            Rule = rule;
        }
        internal bool Linked(double3 position, double seconds) => Rule.Linked(position, Normal, Surface, seconds);
    }

    internal Sample[] SampleAt(double epoch, float radius)
    {
        var result = new Sample[Count];
        for (int i = 0; i < Count; i++)
            result[i] = new Sample(Direction(i).ToDouble3(), radius, Rule(i, epoch));
        return result;
    }

    internal int IndexOf(int id)
    {
        for (int i = 0; i < Count; i++)
            if (Id(i) == id) return i;
        return -1;
    }

    internal double LimitForOutages(double now, double duration)
    {
        foreach (var site in sites)
        {
            if (site.offlineFrom > now) duration = Math.Min(duration, site.offlineFrom - now);
            if (site.offlineUntil > now) duration = Math.Min(duration, site.offlineUntil - now);
        }
        return duration;
    }

    internal bool TryPlace(Vector3 direction)
    {
        if (Count >= 64 || BudgetFull || NextId >= 100000000 || !float.IsFinite(direction.sqrMagnitude)
            || direction.sqrMagnitude < 1e-8f) return false;
        direction.Normalize();
        for (int i = 0; i < Count; i++)
            if ((Direction(i) - direction).sqrMagnitude < 1e-10f) return false;
        sites.Add(new Site { id = NextId++, normal = ScenarioSnapshot.Vec(direction) });
        Changed?.Invoke();
        return true;
    }

    internal void RemoveAt(int index)
    {
        releaseStation(Id(index));
        sites.RemoveAt(index);
        Changed?.Invoke();
    }

    // Validate the entire edit before interrupting uploads. Preserve reservations
    // on unchanged sites even when the draft has reordered them.
    internal void Apply(Site[] draft, int budget, int nextId, double epoch)
    {
        GroundNetwork.Validate(draft);
        foreach (var site in sites)
        {
            var next = Array.Find(draft, s => s.id == site.id);
            if (next == null || next.Capacity != site.Capacity || next.disabled != site.disabled ||
                next.localMask != site.localMask || next.elevation != site.elevation ||
                !new StationRule(next, Mask, epoch).Online())
                releaseStation(site.id);
        }
        Restore(draft, budget, nextId);
    }

    internal Site[] Capture() => sites.Select(site => site.Copy()).ToArray();

    // Scenario validation already handled invalid IDs and missing stations.
    // Restoring the outbox is separate from editing an operating network.
    internal void Restore(Site[] saved, int budget, int nextId, CoverageMask? mask = null)
    {
        sites.Clear();
        Budget = budget;
        if (mask.HasValue) Mask = mask.Value;
        NextId = Math.Max(1, nextId);
        foreach (var original in saved)
        {
            var site = original.Copy();
            var direction = ScenarioSnapshot.Vec(site.normal).normalized;
            site.normal[0] = direction.x;
            site.normal[1] = direction.y;
            site.normal[2] = direction.z;
            sites.Add(site);
            NextId = Math.Max(NextId, site.id + 1);
        }
        Changed?.Invoke();
    }
}
