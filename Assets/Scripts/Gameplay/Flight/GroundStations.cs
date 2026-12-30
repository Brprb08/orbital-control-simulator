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

    internal bool Editable { get; }
    internal GroundStations(Action<int> releaseStation, bool editable = true)
    {
        this.releaseStation = releaseStation;
        Editable = editable;
    }
    internal int Count => sites.Count;
    internal int Budget { get; private set; }
    internal bool BudgetFull => Budget > 0 && Count >= Budget;
    internal int NextId { get; private set; } = 1;
    internal CoverageMask Mask { get; private set; } = new(180, 0);

    internal void SetMask(float width, float elevation)
    {
        if (!Editable || (Mask.Width == width && Mask.Elevation == elevation)) return;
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

    // One frozen set of site geometry and radio rules. Both flight and review
    // retain existing reservations before assigning free channels by elevation.
    internal sealed class ChannelPool
    {
        private readonly Sample[] sites;
        private readonly int[] ids, free;
        private readonly double[] transitions;
        internal int Available { get; private set; }
        internal int Count => sites.Length;

        internal ChannelPool(GroundStations stations, double epoch, float radius)
        {
            sites = stations.SampleAt(epoch, radius);
            ids = new int[Count];
            free = new int[Count];
            for (int i = 0; i < Count; i++) ids[i] = stations.Id(i);
            transitions = stations.sites.SelectMany(s => new[] { s.offlineFrom - epoch, s.offlineUntil - epoch })
                .Where(t => t > 0).OrderBy(t => t).ToArray();
        }

        internal double Begin(double now, double duration, bool continuous = false)
        {
            Available = 0;
            for (int i = 0; i < Count; i++)
            {
                ref readonly var rule = ref sites[i].Rule;
                bool available = continuous ? rule.Available(now, duration) : rule.Online(now);
                free[i] = available ? rule.Capacity : 0;
                Available += free[i];
            }
            foreach (double change in transitions)
                if (change > now) return Math.Min(duration, change - now);
            return duration;
        }

        internal bool Linked(double3 p, double seconds)
        {
            foreach (var site in sites) if (site.Linked(p, seconds)) return true;
            return false;
        }

        internal bool Visible(double3 p, int id)
        {
            int i = Array.IndexOf(ids, id);
            if (i < 0) return false;
            ref readonly var s = ref sites[i];
            return s.Rule.Mask.Linked(p, s.Normal, s.Surface);
        }

        // A command is already using this channel. The survey can only use
        // the remaining capacity, regardless of who originally held the link.
        internal void Reserve(int id)
        {
            int index = Array.IndexOf(ids, id);
            if (index < 0 || free[index] == 0) return;
            free[index]--;
            Available--;
        }

        internal int Claim(double3 p, int required = 0)
        {
            int best = -1;
            double elevation = -2;
            for (int i = 0; i < Count; i++)
            {
                if (free[i] == 0 || (required != 0 && ids[i] != required)) continue;
                ref readonly var s = ref sites[i];
                if (!s.Rule.Mask.Linked(p, s.Normal, s.Surface)) continue;
                double score = math.dot(math.normalize(p - s.Surface), s.Normal);
                if (score > elevation) { best = i; elevation = score; }
            }
            if (best < 0) return 0;
            free[best]--;
            Available--;
            return ids[best];
        }
    }

    internal bool TryPlace(Vector3 direction)
    {
        if (!Editable || Count >= 64 || BudgetFull || NextId >= 100000000 || !float.IsFinite(direction.sqrMagnitude)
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
        if (!Editable) return;
        releaseStation(Id(index));
        sites.RemoveAt(index);
        Changed?.Invoke();
    }

    // Validate the entire edit before interrupting uploads. Preserve reservations
    // on unchanged sites even when the draft has reordered them.
    internal void Apply(Site[] draft, int budget, int nextId, double epoch)
    {
        if (!Editable) throw new InvalidOperationException("Ground stations are fixed for this mission.");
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
