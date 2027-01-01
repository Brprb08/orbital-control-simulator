using System.Collections.Generic;

// The map has its own filter and focus. Camera tracking only seeds the initial selection.
internal sealed class GroundTrackSelection
{
    // These values are stored in scenario files.
    internal enum Scope { All = 0, Single = 1, Constellation = 2 }

    private readonly List<NBody> fleet = new();
    private readonly List<NBody> visible = new();
    private int fleetVersion, layoutVersion;

    internal IReadOnlyList<NBody> Fleet => fleet;
    internal IReadOnlyList<NBody> Visible => visible;
    internal NBody Selected { get; private set; }
    internal int SelectedIndex => visible.IndexOf(Selected);
    internal Scope View { get; private set; }
    internal ConstellationRecord Group { get; private set; }
    internal string Title => View switch
    {
        Scope.Single => "Selected satellite",
        Scope.Constellation => Group.Name,
        _ => "All satellites"
    };

    internal void SetScope(Scope view, ConstellationRecord group = null)
    {
        Group = view == Scope.Constellation ? group : null;
        View = view == Scope.Constellation && group == null ? Scope.All : view;
    }

    internal void Select(NBody body)
    {
        Selected = body;
    }

    internal void Focus(NBody body, ConstellationRegistry registry)
    {
        if (View == Scope.Constellation && Group != registry?.GroupOf(body)) SetScope(Scope.All);
        Selected = body;
    }

    internal bool IsCurrent(BodyService service, ConstellationRegistry registry) =>
        fleetVersion == service.MembershipVersion && layoutVersion == (registry ? registry.LayoutVersion : 0)
        && !visible.Exists(body => !body);

    internal void Refresh(BodyService service, ConstellationRegistry registry)
    {
        fleetVersion = service.MembershipVersion;
        layoutVersion = registry ? registry.LayoutVersion : 0;
        fleet.Clear();
        visible.Clear();
        foreach (var body in service.Satellites)
            if (body && body.isActiveAndEnabled && !body.isReferenceOrbit)
                fleet.Add(body);

        if (fleet.Count == 0) { Selected = null; return; }
        if (!Selected || !fleet.Contains(Selected)) Selected = fleet[0];
        if (View == Scope.Constellation)
        {
            foreach (var body in fleet)
                if (registry && registry.GroupOf(body) == Group) visible.Add(body);
            if (visible.Count == 0) SetScope(Scope.All);
            else if (!visible.Contains(Selected)) Selected = visible[0];
        }
        if (View == Scope.Single) visible.Add(Selected);
        if (View == Scope.All) visible.AddRange(fleet);
    }
}
