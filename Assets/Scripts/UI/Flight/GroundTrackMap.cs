using System;
using System.Collections.Generic;
using TMPro;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using static FlightControls;
using Scope = GroundTrackSelection.Scope;

// The map inspects satellites independently of camera focus and maneuver ownership.
internal sealed partial class GroundTrackMap
{
    private readonly SimContext ctx;
    private readonly GroundTrackAnalysis analysis;
    private OrbitEditor editor;
    internal bool Editing => editor?.Editing == true;
    internal bool HideCurrentOrbit => editor?.HideCurrentOrbit == true;
    private readonly RectTransform root, frame;
    private readonly Transform timePanel, timeParent;
    private readonly int timeIndex;
    internal IReadOnlyList<Vector3> Stations => plot.Sites;
    internal int FocusStation => plot.ActiveSite;
    private readonly RawImage earth, heatLayer;
    private readonly GroundTrackPlot plot;
    private readonly TMP_Text bodyName, telemetry, station, clock, footprint, legend;
    private readonly Button analysisAction, surveyActionButton;
    private Button communicationsAction;
    private readonly GroundTrackSelection selection = new();
    private IReadOnlyList<NBody> bodies => selection.Visible;
    private IReadOnlyList<NBody> fleet => selection.Fleet;
    private readonly List<ConstellationRecord> groups = new();
    private readonly TMP_Text filter;
    private readonly Light sun;
    internal NBody Selected => selection.Selected;
    private readonly TMP_Text linkButton;
    internal StationRule StationRuleAt(int index) => ctx.Uplinks.Rule(index);
    private readonly List<TMP_Text> stationLabels = new();
    private int linkMode;
    private GroundStations stations => ctx.Uplinks.Stations;
    private readonly List<int> counts = new();
    private Vector3? site => plot.ActiveSite >= 0 ? plot.Sites[plot.ActiveSite] : null;
    private int coverage = 1;
    private float nextRefresh, nextLive;
    private readonly GroundTrackPlot liveLayer;
    private bool returnToFleet;
    private readonly TMP_Text mapExit;
    public bool IsOpen => root && root.gameObject.activeSelf;

    private FleetOperations operations;
    private ScenarioData.FleetView savedFleet;
    internal bool ViewingFleetNodes => operations?.ViewingNodes == true;
    internal bool FleetOpen => operations?.Visible == true;
    internal void OpenFleet()
    {
        if (!ctx.CanCommandFleet) return;
        CloseFlightCommunications();
        operations ??= new FleetOperations(ctx, root.parent, savedFleet, LocateFromFleet);
        operations.Show();
    }
    internal void TickFleet() => TickFleet(Input.GetKeyDown(KeyCode.F));
    internal void TickFleet(bool fleetKey) => operations.Tick(fleetKey);

    private void LocateFromFleet(NBody target)
    {
        selection.Select(target);
        selection.SetScope(Scope.Single);
        returnToFleet = true;
        Toggle();
    }

    private TransferPanel transferPanel;

    internal void TickTransfer(bool visible)
    {
        if (transferPanel==null)
        {
            if (ctx.Journal.Records.Count==0) return;
            transferPanel = new TransferPanel(ctx, root.parent, OpenTransfer);
        }
        transferPanel.Tick(visible && !IsOpen && !FleetOpen && !Editing && !FlightCommunications && !FlightPickerOpen);
    }

    private void OpenTransfer(FleetOperation operation, string firstIssue)
    {
        if (!ctx.CanCommandFleet) return;
        OpenFleet();
        operations.OpenTransfer(operation, firstIssue);
    }

    internal GroundTrackMap(SimContext context, Canvas canvas, Transform controls)
    {
        ctx = context;
        timePanel = controls;
        timeParent = controls.parent;
        timeIndex = controls.GetSiblingIndex();
        sun = context.Sky?.Sun ?? SimulationSky.FindSun();
        root = OperationsScreen(canvas.transform, "Ground Track");
        frame = Box(root, "Map frame", 0, 0, 1720, 1040);
        FlightGlyph.Add(frame, FlightGlyph.Symbol.Globe, 108, 30, FlightTheme.Accent, 531);
        var heading = Text(frame, "Ground Track", -642, 531, 178, 26, TextAlignmentOptions.MidlineLeft);
        heading.fontStyle = FontStyles.Bold;
        clock = Text(frame, "", -480, 531, 124, 17, TextAlignmentOptions.MidlineLeft);
        analysisAction = MapAction("Analysis", -342, 128, ToggleAnalysis).GetComponentInParent<Button>();
        if (!ctx.IsMission)
        {
            surveyButton = MapAction("Survey", -204, 128, ToggleSurvey);
            surveyActionButton = surveyButton.GetComponentInParent<Button>();
        }
        if (ctx.CanEditOrbits) MapAction("Edit orbit", -62, 136, () => OpenEditor(Selected));
        if (stations.Editable) MapAction("Network setup", 96, 160, OpenNetwork);
        mapExit = MapAction("Close   [M]", 441, 134, Toggle);
        filter = MenuButton("Satellites on map", -619, 298, MapMenu.Scope);
        bodyName = MenuButton("Find satellite", -279, 358, MapMenu.Satellite);
        linkButton = MenuButton("Station lines", 53, 282, MapMenu.Links);
        footprint = MenuButton("Coverage layer", 357, 302, MapMenu.Layer);
        var map = Box(frame, "Earth", 0, 0, 1536, 768);
        earth = map.gameObject.AddComponent<RawImage>();
        earth.color = new Color(.73f, .84f, .94f);
        map.gameObject.AddComponent<RectMask2D>();
        heatLayer = Box(map, "Visibility density", 0, 0, 1536, 768).gameObject.AddComponent<RawImage>();
        heatLayer.raycastTarget = false;
        plot = Box(map, "Tracks", 0, 0, 1536, 768).gameObject.AddComponent<GroundTrackPlot>();
        liveLayer = Box(plot.rectTransform, "Live fleet", 0, 0, 1536, 768).gameObject.AddComponent<GroundTrackPlot>();
        plot.RuleAt=StationRuleAt;
        plot.AttachLiveLayer(liveLayer);
        plot.Picked = Pick;
        plot.StationClicked = SelectStation;
        for (int i = -2; i <= 2; i++)
        {
            Text(frame, Coordinate(i * 30, true), -811, i * 128, 76, 16);
            Text(frame, Coordinate(i * 60, false), i * 256, 401, 100, 16);
        }
        legend = Text(frame, "", 0, -415, 1536, 19);
        telemetry = Text(frame, "", -373, -477, 790, 22, TextAlignmentOptions.MidlineLeft);
        station = Text(frame, "", 400, -477, 736, 21, TextAlignmentOptions.MidlineRight);
        analysis = new GroundTrackAnalysis(ctx, selection, earth, NextAnalysisStation, ShowMapLabels);
        BuildCommunications();
        BuildPicker();
        stations.Changed += RefreshStations;
        RefreshStations();
        root.gameObject.SetActive(false);
    }

    internal void CaptureView(ScenarioData.Communications data)
    {
        data.fleet = operations?.Capture() ?? savedFleet;
        data.cones = (int)cones;
        data.links = linkMode;
        data.layer = coverage;
        data.beamOutline = plot.ShowBeam;
        data.selectedId = Selected ? Selected.ScenarioId : null;
        data.scope = (int)selection.View;
        data.focus = plot.ActiveSite < 0 ? -1 : stations.Id(plot.ActiveSite);
    }

    internal void RestoreView(ScenarioData.Communications data, Dictionary<string,NBody> byId)
    {
        CloseNetwork();
        savedFleet = data.fleet;
        CloseSurvey();
        showSurveyOnOpen = data.survey != null;
        region = ctx.Survey?.Region ?? SurveyRegion.Atlantic;
        operations?.Restore(savedFleet);
        cones = (ConeMode)data.cones;
        linkMode = data.links;
        coverage = data.layer;
        plot.ShowBeam = data.beamOutline;
        plot.ActiveSite = stations.IndexOf(data.focus);
        NBody saved = null;
        if (data.selectedId != null) byId.TryGetValue(data.selectedId, out saved);
        selection.Select(saved);
        selection.SetScope(saved ? (Scope)data.scope : Scope.All, ctx.ConstellationRegistry?.GroupOf(saved));
        nextRefresh = nextCommsRefresh = 0;
    }

    private TMP_Text Button(string caption, float x, float y, float width, UnityEngine.Events.UnityAction click, Transform parent = null)
        => MakeButton(caption, x, y, width, click, parent ?? frame);

    private TMP_Text MapAction(string caption, float x, float width, UnityEngine.Events.UnityAction click)
    {
        var label = Button(caption, x, 531, width, click);
        FlightTheme.Toolbar(label.GetComponentInParent<Button>());
        return label;
    }

    // Pop just the top tool. In particular, leaving a station draft uses the
    // exact same apply/discard guard as the network's Back button.
    internal bool Back()
    {
        if (Editing) editor.Close();
        else if (pickerBlock.gameObject.activeSelf) ClosePicker();
        else if (network != null) network.Back();
        else if (SurveyOpen) CloseSurvey();
        else if (analysis.Visible) analysis.Close();
        else if (FlightCommunications) CloseFlightCommunications();
        else if (panel.gameObject.activeSelf) panel.gameObject.SetActive(false);
        else if (IsOpen) Toggle();
        else return false;
        return true;
    }

    public void Toggle()
    {
        if (IsOpen)
        {
            CloseNetwork();
            bool returnToSurvey = SurveyOpen && ctx.Survey != null;
            CloseSurvey();
            showSurveyOnOpen = returnToSurvey;
            analysis.Close();
            ClosePicker();
            panel.gameObject.SetActive(false);
            RestoreTimePanel();
            root.gameObject.SetActive(false);
            bool back=returnToFleet;
            returnToFleet=false;
            if (back && ctx.CanCommandFleet && ctx.BodyService.CentralBody && ctx.BodyService.SatelliteCount>0)
                operations.Show(returning:true);
            return;
        }
        CloseFlightCommunications();
        mapExit.text=returnToFleet ? "Back to Fleet" : "Close   [M]";
        root.gameObject.SetActive(true);
        root.SetAsLastSibling();
        // Keep the original slider bindings and its exact screen position.
        timePanel.SetParent(root, true);
        if (selection.View == Scope.All) selection.Select(ctx.CameraController.CurrentBody);
        if (showSurveyOnOpen && ctx.Survey != null) ToggleSurvey();
        nextRefresh = 0;
        Tick();
    }

    private void RestoreTimePanel()
    {
        if (!timePanel || !timeParent || timePanel.parent != root) return;
        timePanel.SetParent(timeParent, true);
        timePanel.SetSiblingIndex(timeIndex);
    }

    public void Dispose()
    {
        stations.Changed -= RefreshStations;
        CloseNetwork();
        transferPanel?.Dispose();
        operations?.Dispose();
        analysis.Close();
        if (panel && frame) CloseFlightCommunications();
        if (pickerBlock) ClosePicker();
        editor?.Dispose();
        RestoreTimePanel();
        if (root) Object.Destroy(root.gameObject);
    }

    internal void OpenEditor(NBody body)
    {
        if (Editing || !body || body.isCentralBody || body.isReferenceOrbit || !ctx.CanEditOrbits ||
            ctx.TimeController.IsPlanningHeld) return;
        CloseSurvey();
        panel.gameObject.SetActive(false);
        editor ??= new OrbitEditor(ctx, root.parent, earth, ToggleAnalysis, EditorClosed);
        editor.Open(body, IsOpen ? plot : null);
        if (analysis.Visible) PlaceAnalysis();
    }

    internal void TickEditor()
    {
        if (editor.NeedsReview) analysis.Invalidate();
        editor.Tick();
        if (Editing && IsOpen) analysis.Tick(editor.ValidDraft, editor.HasChanges);
    }

    private void EditorClosed(NBody applied)
    {
        if (IsOpen && applied) selection.Select(applied);
        if (analysis.Visible) PlaceAnalysis();
        nextRefresh = 0;
    }

    private void ToggleAnalysis()
    {
        CloseSurvey();
        if (analysis.Visible) { analysis.Close(); return; }
        panel.gameObject.SetActive(false);
        PlaceAnalysis();
    }

    private void PlaceAnalysis()
    {
        if (Editing) analysis.Show(editor.PreviewFrame, editor.PreviewPlot, preview: true);
        else analysis.Show(frame, plot, preview: false);
    }

    private void NextAnalysisStation()
    {
        if (plot.Sites.Count == 0) return;
        SelectStation((plot.ActiveSite + 1) % plot.Sites.Count, false);
        if (Editing) editor.UpdateMapPreview();
        analysis.Invalidate();
    }

    private void ShowMapLabels(bool visible)
    {
        if (telemetry) telemetry.enabled = visible;
        if (station) station.enabled = visible;
        if (legend) legend.enabled = visible;
        editor?.ShowStatus(visible);
    }

    internal void InvalidateAnalysis() => analysis.Invalidate();

    private void FilterBodies()
    {
        selection.Refresh(ctx.BodyService, ctx.ConstellationRegistry);
        filter.text = selection.Title;
    }

    internal void FocusContact(NBody body)
    {
        CloseSurvey();
        selection.Focus(body, ctx.ConstellationRegistry);
        nextRefresh = 0;
        Tick();
    }

    private void Pick(int index, Vector3 direction)
    {
        if (index >= 0 && index < bodies.Count) selection.Select(bodies[index]);
        else
        {
            if (SurveyOpen || !stations.TryPlace(direction)) return;
            plot.ActiveSite = stations.Count - 1;
            ctx.TutorialController?.Record(RequirementType.GroundStation);
            ctx.Changes.Modified();
        }
        nextRefresh = 0;
    }

    private static string Coordinate(int value, bool latitude) =>
        Math.Abs(value) + "\u00b0" + (value == 0 ? "" : latitude ? value > 0 ? "N" : "S" : value > 0 ? "E" : "W");

    private void SelectStation(int index, bool remove)
    {
        if (remove)
        {
            if (SurveyOpen || !stations.Editable) return;
            ctx.Changes.Modified();
            if (plot.ActiveSite > index) plot.ActiveSite--;
            stations.RemoveAt(index);
        }
        else plot.ActiveSite = index;
        nextRefresh = 0;
    }

    // The selected satellite is drawn over the station layer. Keep the count
    // readable when the ground track crosses a station, including near the poles.
    internal static Vector2 StationLabelPosition(Vector2 site, Vector2 satellite)
    {
        const float halfWidth = 52, halfHeight = 12, marker = 19;
        float x = Mathf.Clamp(site.x, -768 + halfWidth, 768 - halfWidth);
        float dy = site.y > 342 ? -32 : 32;
        if (Mathf.Abs(x - satellite.x) < halfWidth + marker &&
            Mathf.Abs(site.y + dy - satellite.y) < halfHeight + marker)
        {
            if (Mathf.Abs(site.y - dy) <= 384 - halfHeight) dy = -dy;
            else x = site.x > 0 ? Mathf.Min(x, satellite.x - halfWidth - marker) :
                Mathf.Max(x, satellite.x + halfWidth + marker);
        }
        return new Vector2(x, site.y + dy);
    }

    private void UpdateLinks(bool labels = true)
    {
        Vector2 selectedPoint = labels ? GroundTrackPlot.Project(plot.Caps[plot.Selected]) : default;
        int total = 0;
        for (int i = 0; i < plot.Sites.Count; i++)
        {
            Vector3 up = plot.Sites[i];
            int count = plot.LinkCount(i);
            counts[i] = count;
            total += count;
            if (!labels) continue;
            var p = GroundTrackPlot.Project(up);
            var label = stationLabels[i];
            label.rectTransform.anchoredPosition = StationLabelPosition(p, selectedPoint);
            label.color = i == plot.ActiveSite ? Color.white : new Color32(145, 255, 219, 255);
            string status = !StationRuleAt(i).Online() ? "OFF" :
                selection.View == Scope.Single ? count > 0 ? "LINK" : "—" : count.ToString();
            label.text = $"<mark=#021324EE> GS{stations.Id(i):00}  /  {status} </mark>";
        }
        // Dense networks keep the focused station's links and all station counts.
        plot.Links = linkMode == 0 && total > 256 ? 1 : linkMode;
        linkButton.text = plot.Links == 0 ? "All stations" : plot.Links == 1 ? (linkMode == 0 ? "Selected (auto)" : "Selected station") : "Hidden";
    }

    private void RefreshLive(NBody central, Quaternion local)
    {
        var mask = FootprintMask;
        plot.ResetPositions(mask, central.radius);

        foreach (var body in bodies)
        {
            var point = local * (Vector3)(float3)(body.state.position - central.state.position);
            plot.AddPosition(point);
        }
        plot.BeamLimit = mask.Beam(plot.Caps[plot.Selected].magnitude, central.radius);
        liveLayer.SetVerticesDirty();
    }

    public void Tick()
    {
        TickNetwork();
        float now = Time.unscaledTime;
        var central = ctx.BodyService.CentralBody;
        if (now + .0005f < nextRefresh)
        {
            if (now + .0005f < nextLive || !central || ctx.TimeController.ActiveTimeScale <= 0) return;
            nextLive = Mathf.Max(nextLive + 1f / 30, now + .001f);
            // Membership can change between forecast samples. Refilter before
            // touching any removed body or reusing its selection index.
            if (selection.IsCurrent(ctx.BodyService, ctx.ConstellationRegistry))
            {
                RefreshLive(central, Quaternion.Inverse(central.transform.rotation));
                UpdateLinks(false);
                return;
            }
        }
        nextRefresh = nextRefresh > 0 && nextRefresh <= now + .0005f && now - nextRefresh < .05f
            ? nextRefresh + .1f : now + .1f;
        nextLive = nextRefresh - 2f / 30;
        if (!central) { Toggle(); return; }
        // Leave the top-right corner for the unchanged time controls.
        float scale = Mathf.Min(1f, Mathf.Min(root.rect.width / 1720, root.rect.height / 1100));
        frame.localScale = Vector3.one * scale;
        frame.anchoredPosition = Vector2.down * 32 * scale;
        if (!earth.texture && central.TryGetComponent<MeshRenderer>(out var renderer))
            earth.texture = renderer.sharedMaterial.mainTexture;
        FilterBodies();
        if (bodies.Count == 0) { Toggle(); return; }
        var local = Quaternion.Inverse(central.transform.rotation);
        plot.Sun = sun ? local * -sun.transform.forward : Vector3.zero;
        if (coverage == 2 && bodies.Count > GroundTrackPlot.FleetLimit) coverage = 0;
        plot.Coverage = coverage;
        plot.Selected = selection.SelectedIndex;
        plot.Survey = ctx.UIRoot?.References?.Missions?.Survey;
        if (plot.Survey != null) plot.SurveyHour = plot.Survey.CurrentHour;
        RefreshLive(central, local);
        RefreshCommunications();
        heatLayer.enabled = coverage == 3;
        if (heatLayer.enabled) heatLayer.texture = plot.RefreshHeatmap();
        UpdateLinks();
        analysis.Tick();
        FlightHud.SetToolbarActive(analysisAction, analysis.Visible);
        FlightHud.SetToolbarActive(surveyActionButton, SurveyOpen);
        FlightHud.SetToolbarActive(communicationsAction, panel.gameObject.activeSelf);
        footprint.text = coverage == 3 ? "Link heatmap" : coverage == 1 ? "Selected footprint" : coverage == 2 ? "All footprints" : "None";
        bodyName.text = Selected.name;
        string status = ctx.TimeController.ActiveTimeScale > 0 ? "LIVE" : "PAUSED";
        clock.text = ctx.UIRoot?.ApproachPending == true
            ? "<color=#FFC570>Approach   [M]</color>"
            : $"{Cyan}{status}</color>   {bodies.Count}/{fleet.Count}";
        var position = Selected.state.position - central.state.position;
        var velocity = Selected.state.velocity - central.state.velocity;
        double mu = PhysicsConstants.GDouble * central.TotalMassKilograms;
        double inverseAxis = 2 / math.length(position) - math.lengthsq(velocity) / mu;
        double period = inverseAxis > 0 ? 2 * Math.PI / Math.Sqrt(mu * inverseAxis * inverseAxis * inverseAxis) : 0;
        var current = plot.Positions[plot.Selected];
        double altitude = Wgs84.Height(position) * SimulationUnits.KilometersPerUnit;
        telemetry.text = $"{Cyan}SUBSATELLITE POINT</color>    {GroundTrackPlot.Coordinates(plot.Caps[plot.Selected])}\nWGS84 altitude  {altitude:N1} km     /     Speed  {math.length(velocity) * SimulationUnits.KilometersPerUnit:F2} km/s";
        string contact = "";
        plot.Track.Clear();
        plot.Now = 0;
        double span = Math.Min(period, 86400);
        var path = new CoastPath(position, velocity, Selected);
        bool TryPosition(double dt, out Vector3 point)
        {
            point = default;
            if (!path.At(mu, dt, out var inertial)
                || Wgs84.Inside(inertial, central.radius)) return false;
            // The visual globe rotates by negative yaw, so undo that motion here.
            point = Quaternion.AngleAxis(SimulationSky.EarthRotationRate * (float)dt, Vector3.up)
                * (local * (Vector3)(float3)inertial);
            return true;
        }
        StationRule rule=site.HasValue ? StationRuleAt(plot.ActiveSite) : default;
        bool visible = site.HasValue && plot.IsLinked(plot.ActiveSite, plot.Selected);
        var up = site.GetValueOrDefault().ToDouble3();
        var surface = Wgs84.Surface(up, central.radius);
        if (span > 0)
        {
            for (int i = -GroundTrackPlot.Samples; i <= GroundTrackPlot.Samples * 2; i++)
            {
                double dt = span * i / GroundTrackPlot.Samples;
                if (i == 0) path = new CoastPath(position, velocity, Selected);
                if (!TryPosition(dt, out var fixedPoint))
                {
                    if (i >= 0) break;
                    plot.Track.Clear();
                    continue;
                }
                if (i == 0) plot.Now = plot.Track.Count;
                plot.Track.Add(GroundTrackPlot.ProjectSatellite(fixedPoint));
                if (site.HasValue && i > 0 && contact.Length == 0 &&
                    rule.Linked(fixedPoint.ToDouble3(),up,surface,dt) != visible)
                {
                    // Refine the crossing of the active coverage boundary.
                    double lo = dt - span / GroundTrackPlot.Samples, hi = dt;
                    while (hi - lo > .5)
                    {
                        double mid = (hi + lo) * .5;
                        if (!TryPosition(mid, out var sample)) break;
                        if (rule.Linked(sample.ToDouble3(),up,surface,mid) == visible) lo = mid;
                        else hi = mid;
                    }
                    contact = (visible ? "Loss in ~" : "Link in ~") + UIHelpers.FormatCountdown(hi);
                }
            }
        }
        double secondsPerPoint = span / GroundTrackPlot.Samples;
        legend.text = plot.Track.Count == 0 ? "Bound orbit required for track projection" :
            $"<color=#FFCD73>Selected</color>       <color=#D8A7FF>Fleet</color>       {Cyan}Solid   +{UIHelpers.FormatCountdown((plot.Track.Count - 1 - plot.Now) * secondsPerPoint)}</color>       Dashed   -{UIHelpers.FormatCountdown(plot.Now * secondsPerPoint)}       /       {GroundTrackAnalysis.ModelLabel(ctx)}, excludes burns";
        if (selection.View == Scope.Single && plot.Track.Count > 0)
        {
            double angle = Math.Acos(Math.Clamp(plot.Limits[plot.Selected] / (double)plot.Caps[plot.Selected].magnitude, 0, 1));
            double reach = angle * central.radius * SimulationUnits.KilometersPerUnit;
            legend.text = $"<color=#FFCD73>Link radius  {reach:N0} km  ({angle * Mathf.Rad2Deg:F1}\u00b0)</color>       {Cyan}Solid  /  Future</color>       Dashed  /  Past       {GroundTrackAnalysis.ModelLabel(ctx)}, excludes burns";
        }
        if (coverage == 3)
            legend.text = "LINKS AVAILABLE      <color=#A5B4D2>0</color>       <color=#718FFF>1</color>       <color=#42BEFF>2-3</color>       <color=#37E9B8>4-5</color>       <color=#FFCB58>6-8</color>       <color=#FF7967>9+</color>         /         Beam and elevation limits applied";
        if (plot.Survey is { } survey)
            legend.text = survey.Stations.Length == 0
                ? $"NORTH ATLANTIC     /     First hour     /     {survey.Percent(0):F1}%     <color=#44E3BD>Visited</color>    <color=#FF9577>Not yet seen</color>"
                : $"NORTH ATLANTIC     /     Hour {survey.CurrentHour + 1} of 24     /     {survey.Percent(survey.CurrentHour):F1}%    " +
                $"<color=#44E3BD>Visited</color>    <color=#FF9577>Not yet seen</color>         Ground contact    {survey.Reached} / {survey.Total}";
        if (site.HasValue)
        {
            var line = current - Wgs84.Site(site.Value, central.radius);
            float elevation = 90 - Vector3.Angle(line, site.Value);
            string reason = !rule.Online() ? "Unavailable" : visible ? "Linked" : Vector3.Dot(line, site.Value) <= 0
                ? "Below horizon" : !Mask.InBeam(current, line) ? "Outside beam" : "Below min elevation";
            string action = !stations.Editable ? "Fixed station" : stations.BudgetFull ? "Station limit reached" :
                plot.Sites.Count >= 64 ? "64 station limit" : "Right-click to remove";
            station.text = $"<color=#79FFD2>{stations.Name(plot.ActiveSite)}   /   {(rule.Online() ? counts[plot.ActiveSite]+" links" : "Offline")}</color>    <size=80%>{action}</size>    {GroundTrackPlot.Coordinates(site.Value)}\nSelected  {elevation:F1}\u00b0     /     {reason}    {contact}";
        }
        else station.text = "Click a satellite to inspect its track\n" +
            (stations.Editable ? "Click the map to add ground stations" : "Ground stations are fixed for this mission");
        RefreshSurvey();
        plot.SetVerticesDirty();
    }
}
