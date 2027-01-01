using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Mathematics;

// The fleet list has three distinct orders. Commands use registration order,
// search uses sorted matches, and paging includes collapsed group headers.
// A filter never silently removes a checked spacecraft from a command.
internal sealed class FleetRoster
{
    internal const int PageSize = 10;
    internal enum Status { All, InContact, OutOfContact, FiniteFuel, Scheduled, Pending, Missed }

    internal sealed class Entry
    {
        internal readonly NBody Body;
        internal StationContact Link;
        internal GroundUplinks.Ticket Upload;
        internal readonly ConstellationMember Member;
        internal readonly AttitudeController Attitude;
        internal ManeuverNode Node;
        internal string Name, Group, Plane;
        internal readonly Item Row;
        private string groupId;
        private int planeIndex;

        internal Entry(NBody body)
        {
            Body = body;
            Attitude = body.GetComponent<AttitudeController>();
            var member = body.GetComponent<ConstellationMember>();
            if (member && !string.IsNullOrEmpty(member.constellationId)) Member = member;
            Row = new Item { Craft = this };
        }

        // Fetch the native name once per refresh. Sorting can compare a row many times.
        internal void RefreshIdentity()
        {
            Name = Body.name;
            if (!Member)
            {
                Group = "solo";
                Plane = null;
                return;
            }
            if (Plane != null && groupId == Member.constellationId && planeIndex == Member.planeIndex) return;
            groupId = Member.constellationId;
            planeIndex = Member.planeIndex;
            Group = "g:" + groupId;
            Plane = Group + ":" + planeIndex;
        }
        internal string Mode => Attitude ? Attitude.mode.ToDisplayName() : "-";
        internal double Fraction => Body.FuelReferenceKg>0 ? Body.FuelMassKilograms/Body.FuelReferenceKg : 0;
        internal string Fuel => Body.UnlimitedPropellant ? "Unlimited" : $"{Fraction*100:0}%   {Body.FuelMassKilograms:N1} kg";
        internal string Reserve => Body.UnlimitedPropellant ? "Unlimited" : $"{Body.AvailableDeltaVMetersPerSecond:N1} m/s";
        internal string FuelDetail => Body.UnlimitedPropellant ? "Unlimited" : $"{Fraction*100:0.#}%   {Body.FuelMassKilograms:N2} kg";
        internal string Station => Link.Site>0 ? $"GS{Link.Site:00} linked" : "Offline";
        internal string Engine => Body.isThrusting ? "Firing" : Body.HasUsableThrust ? "Ready" : "Unavailable";
        internal string Slot => Member ? $"{Member.constellationName}   /   P{Member.planeIndex+1:00}-{Member.slotIndex+1:00}" : "Independent";
    }

    internal sealed class Item
    {
        internal bool Expanded;
        internal int Scheduled, Checked;
        internal string Key, Name;
        internal Entry Craft;
        internal int Depth, Total, Online, Finite;
        internal double Fuel, Reference;
    }

    private readonly BodyService bodies;
    private readonly ConstellationRegistry registry;
    private readonly GroundUplinks uplinks;
    private readonly HashSet<string> expanded = new();
    private readonly HashSet<NBody> chosen = new();
    private readonly HashSet<NBody> live = new();
    private readonly Dictionary<string, string> scopes = new();
    private readonly Dictionary<NBody, Entry> cache = new();
    private readonly List<Entry> all = new();
    private readonly List<Entry> matches = new();
    private readonly List<Item> items = new();
    private int cacheVersion = -1, layoutVersion = -1;
    private bool overview, reveal;

    internal IReadOnlyList<Entry> All => all;
    internal IReadOnlyList<Entry> Matches => matches;
    internal IReadOnlyList<Item> Items => items;
    internal IReadOnlyDictionary<string, string> Scopes => scopes;
    internal string GroupKey { get; private set; }
    internal string SelectedId { get; private set; }
    internal Entry Current { get; private set; }
    internal Status Filter { get; private set; }
    internal int SortKey { get; private set; }
    internal bool Descending { get; private set; }
    internal bool Flat { get; private set; } = true;
    internal int Page { get; private set; }
    internal int Total { get; private set; }
    internal int Online { get; private set; }
    internal int Empty { get; private set; }
    internal int Firing { get; private set; }
    internal int SelectedCount => chosen.Count;
    internal int HiddenCount => chosen.Count - matches.Count(e => chosen.Contains(e.Body));
    internal bool ShowAltitude => overview && uplinks.Stations.Count == 0;

    internal FleetRoster(BodyService bodies, ConstellationRegistry registry, GroundUplinks uplinks)
    {
        this.bodies = bodies;
        this.registry = registry;
        this.uplinks = uplinks;
        expanded.Add("solo");
    }

    internal ScenarioData.FleetView Capture(int tab, string query) => new()
    {
        body = SelectedId, groupKey = GroupKey, search = query, page = Page, tab = tab,
        filter = (int)Filter, sort = SortKey, descending = Descending, flat = Flat, expanded = expanded.ToArray()
    };

    internal void Restore(ScenarioData.FleetView state)
    {
        Reset();
        if (state == null) return;
        GroupKey = state.groupKey;
        SelectedId = state.body;
        Page = Math.Max(0, state.page);
        Filter = (Status)Math.Clamp(state.filter, 0, (int)Status.Missed);
        SortKey = Math.Clamp(state.sort, 0, 3);
        Descending = state.descending;
        Flat = state.flat;
        expanded.Clear();
        if (state.expanded != null)
            foreach (var key in state.expanded.Take(2 * SimulationLimits.MaxSatellites + 1))
                if (!string.IsNullOrEmpty(key) && key.Length <= 128) expanded.Add(key);
    }

    internal void Reset()
    {
        SelectScope(null);
        SortKey = 0;
        Descending = false;
        expanded.Clear();
        expanded.Add("solo");
    }

    internal void SelectScope(string key)
    {
        GroupKey = key;
        SetFilter(Status.All);
        Flat = true;
    }

    internal void SetFilter(Status status)
    {
        Filter = status;
        Page = 0;
    }

    internal void ShowOrders(Status status)
    {
        SelectScope(null);
        Filter = status;
        SelectedId = null;
        SortKey = 0;
        Descending = false;
    }

    internal void ToggleGrouping()
    {
        Flat = !Flat;
        Page = 0;
    }

    internal void SortBy(int key)
    {
        Descending = SortKey == key && !Descending;
        SortKey = key;
        Flat = true;
        Page = 0;
    }

    internal static string[] Orbit(NBody body, BodyService bodies)
    {
        var orbit=BodyOrbit.Parameters(body,bodies);
        string Alt(double radius) => radius>0 && double.IsFinite(radius) ?
            $"{OrbitalCalculations.RadialAltitudeKm(radius,bodies.CentralBody.radius):N1} km" : "-";
        return orbit.isValid ? new[]{Alt(orbit.apogeeRadius),Alt(orbit.perigeeRadius),$"{orbit.inclination:F2}°",
            orbit.orbitalPeriod>0 ? TimeFormatUtils.FleetClock(orbit.orbitalPeriod) : "-"} : new[]{"-","-","-","-"};
    }

    internal double AltitudeKm(Entry e)
    {
        var central = bodies.CentralBody;
        return (math.distance(e.Body.state.position, central.state.position) - central.radius) *
            SimulationUnits.KilometersPerUnit;
    }

    private double SortFuel(Entry e) => e.Body.UnlimitedPropellant ? double.PositiveInfinity :
        overview ? e.Fraction : e.Body.FuelMassKilograms;

    private int Compare(Entry a, Entry b)
    {
        int order = SortKey switch
        {
            1 when ShowAltitude => AltitudeKm(a).CompareTo(AltitudeKm(b)),
            1 => a.Link.Site.CompareTo(b.Link.Site),
            2 => SortFuel(a).CompareTo(SortFuel(b)),
            3 => a.Body.AvailableDeltaVMetersPerSecond.CompareTo(b.Body.AvailableDeltaVMetersPerSecond),
            _ => 0
        };
        if (order == 0) order = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
        if (order == 0) order = string.CompareOrdinal(a.Body.ScenarioId, b.Body.ScenarioId);
        return Descending ? -order : order;
    }

    private static int CompareSlots(Entry a, Entry b)
    {
        int group = string.CompareOrdinal(a.Group, b.Group);
        if (group != 0) return group;
        if (!a.Member) return string.CompareOrdinal(a.Name, b.Name);
        int plane = a.Member.planeIndex.CompareTo(b.Member.planeIndex);
        return plane != 0 ? plane : a.Member.slotIndex.CompareTo(b.Member.slotIndex);
    }

    internal void ReleaseRows()
    {
        cache.Clear();
        live.Clear();
        all.Clear();
        scopes.Clear();
        matches.Clear();
        items.Clear();
        Current = null;
    }

    private void RefreshMembers()
    {
        int layout = registry ? registry.LayoutVersion : 0;
        if (cacheVersion != bodies.MembershipVersion || layoutVersion != layout)
        {
            layoutVersion = layout;
            cacheVersion = bodies.MembershipVersion;
            cache.Clear();
        }
        all.Clear();
        scopes.Clear();
        live.Clear();
        foreach (var body in bodies.Satellites)
        {
            if (!body || !body.isActiveAndEnabled || body.isReferenceOrbit) continue;
            if (!cache.TryGetValue(body, out var e))
            {
                e = new Entry(body);
                cache.Add(body, e);
            }
            e.RefreshIdentity();
            e.Upload = null;
            all.Add(e);
            live.Add(body);
            if (!scopes.ContainsKey(e.Group)) scopes.Add(e.Group, e.Member ? e.Member.constellationName : "Independent");
            if (e.Member && !scopes.ContainsKey(e.Plane))
                scopes.Add(e.Plane, $"{e.Member.constellationName}   /   Plane {e.Member.planeIndex+1:00}");
        }
        chosen.RemoveWhere(b => !live.Contains(b));
        foreach (var ticket in uplinks.Pending)
            if (ticket.Body && cache.TryGetValue(ticket.Body, out var owner)) owner.Upload ??= ticket;
    }

    private bool MatchesFilter(Entry e) => Filter switch
    {
        Status.InContact => e.Link.Site != 0,
        Status.OutOfContact => e.Link.Site == 0,
        Status.FiniteFuel => !e.Body.UnlimitedPropellant,
        Status.Scheduled => e.Node != null,
        Status.Pending => e.Upload != null,
        Status.Missed => uplinks.LastReport(e.Body.ScenarioId)?.Missed == true,
        _ => true
    };

    private bool InScope(Entry e) => GroupKey == null || e.Group == GroupKey || (e.Member && e.Plane == GroupKey);

    // Return true if removal or reassignment invalidated the selected group.
    internal bool Refresh(string query, bool overview)
    {
        this.overview = overview;
        RefreshMembers();
        bool lostGroup = GroupKey != null && !scopes.ContainsKey(GroupKey);
        if (lostGroup) GroupKey = null;

        matches.Clear();
        Total = Online = Empty = Firing = 0;
        string term = query.Trim();
        foreach (var e in all)
        {
            var b = e.Body;
            e.Link = uplinks.Contact(b);
            e.Node = b.NextCommand;
            if (!InScope(e)) continue;
            Total++;
            if (b.isThrusting) Firing++;
            if (e.Link.Site > 0) Online++;
            if (!b.UnlimitedPropellant && b.FuelMassKilograms <= 0) Empty++;
            if (!MatchesFilter(e)) continue;
            if (term.Length > 0 && e.Name.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0 &&
                e.Slot.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0) continue;
            matches.Add(e);
        }
        matches.Sort(Flat ? Compare : CompareSlots);
        Current = matches.Find(e => e.Body.ScenarioId == SelectedId) ?? matches.FirstOrDefault();
        if (Current != null) SelectedId = Current.Body.ScenarioId;
        BuildRows(term.Length > 0);
        return lostGroup;
    }

    private void BuildRows(bool expandAll)
    {
        items.Clear();
        if (Current != null && reveal)
        {
            expanded.Add(Current.Group);
            if (Current.Member) expanded.Add(Current.Plane);
        }
        Item group = null, plane = null;
        foreach (var e in matches)
        {
            if (!Flat)
            {
                if (group?.Key != e.Group)
                {
                    group = new Item { Key = e.Group, Name = scopes[e.Group],
                        Expanded = expandAll || expanded.Contains(e.Group) };
                    items.Add(group);
                    plane = null;
                }
                Count(group, e);
                if (!group.Expanded) continue;
                if (e.Member)
                {
                    if (plane?.Key != e.Plane)
                    {
                        plane = new Item { Key = e.Plane, Name = $"Plane {e.Member.planeIndex+1:00}",
                            Depth = 1, Expanded = expandAll || expanded.Contains(e.Plane) };
                        items.Add(plane);
                    }
                    Count(plane, e);
                    if (!plane.Expanded) continue;
                }
            }
            if (reveal && e == Current) Page = items.Count / PageSize;
            e.Row.Depth = Flat ? 0 : e.Member ? 2 : 1;
            e.Row.Total = 1;
            e.Row.Checked = chosen.Contains(e.Body) ? 1 : 0;
            items.Add(e.Row);
        }
        reveal = false;
        Page = Math.Clamp(Page, 0, LastPage);
    }

    private void Count(Item item, Entry e)
    {
        item.Total++;
        if (chosen.Contains(e.Body)) item.Checked++;
        if (e.Node != null) item.Scheduled++;
        if (e.Link.Site > 0) item.Online++;
        if (e.Body.UnlimitedPropellant) return;
        item.Finite++;
        item.Fuel += e.Body.FuelMassKilograms;
        item.Reference += e.Body.FuelReferenceKg;
    }

    private int LastPage => Math.Max(0, (items.Count - 1) / PageSize);
    internal void FirstPage() => Page = 0;

    internal void TurnPage(int offset)
    {
        Page = Math.Clamp(Page + offset, 0, LastPage);
        var first = items.Skip(Page * PageSize).Take(PageSize).FirstOrDefault(i => i.Craft != null);
        if (first != null) SelectedId = first.Craft.Body.ScenarioId;
    }

    internal void PickRow(int index)
    {
        int i = Page * PageSize + index;
        if (i >= items.Count) return;
        var item = items[i];
        if (item.Craft != null) SelectedId = item.Craft.Body.ScenarioId;
        else if (!expanded.Add(item.Key)) expanded.Remove(item.Key);
    }

    internal void Step(int offset)
    {
        if (matches.Count < 2) return;
        int index = (matches.IndexOf(Current) + offset + matches.Count) % matches.Count;
        SelectedId = matches[index].Body.ScenarioId;
        reveal = true;
    }

    internal IEnumerable<NBody> VisibleBodies()
    {
        if (Current != null) yield return Current.Body;
        for (int i = Page * PageSize; i < Math.Min(items.Count, (Page + 1) * PageSize); i++)
            if (items[i].Craft != null && items[i].Craft != Current) yield return items[i].Craft.Body;
    }

    internal void ShowTracked(NBody tracked)
    {
        var member = tracked.GetComponent<ConstellationMember>();
        GroupKey = member && !string.IsNullOrEmpty(member.constellationId) ? "g:" + member.constellationId : "solo";
        SelectedId = tracked.ScenarioId;
        SetFilter(Status.All);
        chosen.Clear();
        reveal = true;
    }

    internal void Reveal(Entry e)
    {
        if (!InScope(e)) GroupKey = e.Group;
        Filter = Status.All;
        SelectedId = e.Body.ScenarioId;
        reveal = true;
    }

    internal void Select(IEnumerable<Entry> targets)
    {
        chosen.Clear();
        Entry first = null;
        foreach (var e in targets)
        {
            if (!e.Body) continue;
            first ??= e;
            chosen.Add(e.Body);
            if (!InScope(e)) GroupKey = null;
        }
        if (first != null) Reveal(first);
    }

    internal void SelectMatches()
    {
        foreach (var e in matches) chosen.Add(e.Body);
    }

    internal void ClearSelection() => chosen.Clear();
    internal void Forget(NBody body) => chosen.Remove(body);

    internal NBody[] Selected(bool matchesOnly = false) =>
        (matchesOnly ? matches : all).Where(e => chosen.Contains(e.Body)).Select(e => e.Body).ToArray();

    private IEnumerable<Entry> Members(Item item) => matches.Where(e => e.Group == item.Key ||
        e.Member && e.Plane == item.Key);

    internal void ToggleRow(int index)
    {
        int i = Page * PageSize + index;
        if (i >= items.Count) return;
        var item = items[i];
        if (item.Craft != null)
        {
            var b = item.Craft.Body;
            if (!chosen.Remove(b)) chosen.Add(b);
            return;
        }
        bool remove = Members(item).All(e => chosen.Contains(e.Body));
        foreach (var e in Members(item))
            if (remove) chosen.Remove(e.Body); else chosen.Add(e.Body);
    }
}
