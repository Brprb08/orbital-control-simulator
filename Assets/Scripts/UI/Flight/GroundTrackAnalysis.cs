using System;
using TMPro;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UI;
using static FlightControls;
using Scope = GroundTrackSelection.Scope;

internal sealed partial class GroundTrackAnalysis
{
    private readonly SimContext ctx;
    private readonly GroundTrackSelection selection;
    private readonly RawImage earth;
    private readonly UnityEngine.Events.UnityAction nextSite;
    private readonly Action<bool> showMapLabels;
    private GroundStations stations => ctx.Uplinks.Stations;
    private GroundTrackPlot plot;
    private bool preview;
    private RectTransform analysis;

    internal GroundTrackAnalysis(SimContext context, GroundTrackSelection selection, RawImage earth,
        UnityEngine.Events.UnityAction nextSite, Action<bool> showMapLabels)
    {
        ctx = context;
        this.selection = selection;
        this.earth = earth;
        this.nextSite = nextSite;
        this.showMapLabels = showMapLabels;
    }

    internal static string ModelLabel(SimContext context) =>
        (context.EnableJ2 ? "J2 gravity" : "Point gravity") + (context.DisableDrag ? "" : " + drag");

    private TMP_Text analysisScope, liveArea, liveSites, prediction, stationStats, timelineLabel, forecastAge, method;
    private Button nextStation;
    private readonly Image[] periods = new Image[3];
    private readonly int[] durations = { 1, 6, 24 };
    private int hours = 6;
    private CoverageAnalysis.Grid areaGrid;
    private readonly ForecastJob<CoverageAnalysis.Report> job = new();
    private CoverageAnalysis.Report forecast;
    private float startAfter, nextAreaUpdate;
    private double epoch;
    private int displayedAge;
    private int lastCount, lastSites, lastFocus;
    private bool pendingAnalysis;
    internal bool Visible => analysis && analysis.gameObject.activeSelf;

    private void BuildAnalysis(RectTransform frame)
    {
        analysis = Box(frame, "Coverage analysis", 470, 0, 574, 748);
        analysis.gameObject.AddComponent<Image>().color = new Color32(4, 20, 35, 253);
        TMP_Text Row(float y, float size, float height, string value = "")
        {
            var row = Text(analysis, value, 0, y, 526, size, TextAlignmentOptions.MidlineLeft);
            row.rectTransform.sizeDelta = new Vector2(526, height);
            return row;
        }
        Text(analysis, Cyan + "COVERAGE ANALYSIS</color>", -120, 331, 290, 25, TextAlignmentOptions.MidlineLeft);
        MakeButton("Move", 103, 330, 100, () => { analysis.anchoredPosition *= -1; PlaceBanner(); }, analysis);
        MakeButton("Done", 213, 330, 100, Close, analysis);
        analysisScope = Row(278, 20, 36);
        analysisScope.richText = false;
        liveArea = Row(215, 20, 84);
        liveSites = Text(analysis, "", -78, 152, 370, 18, TextAlignmentOptions.MidlineLeft);
        nextStation = MakeButton("Next station", 192, 151, 142, nextSite, analysis).GetComponentInParent<Button>();
        for (int i = 0; i < durations.Length; i++)
        {
            int h = durations[i];
            periods[i] = MakeButton(h + " h", -214 + i * 107, 87, 98, () =>
            {
                hours = h;
                Invalidate();
            }, analysis).GetComponentInParent<Button>().image;
        }
        MakeButton("Refresh forecast", 161, 87, 204, Invalidate, analysis);
        forecastAge = Row(34, 19, 30);
        prediction = Row(-24, 19, 92);
        stationStats = Row(-133, 20, 108);
        timelineLabel = Row(-209, 18, 30);
        method = Row(-326, 16, 70);
        foreach (int y in new[] { 257, -73 })
        {
            var rule = Box(analysis, "Section divider", 0, y, 526, 1).gameObject.AddComponent<Image>();
            rule.color = new Color32(86, 155, 179, 105);
            rule.raycastTarget = false;
        }
        BuildInspector();
        areaGrid = new CoverageAnalysis.Grid(256);
        analysis.gameObject.SetActive(false);
    }

    internal void Show(RectTransform parent, GroundTrackPlot source, bool preview)
    {
        if (!analysis) BuildAnalysis(parent);
        this.preview = preview;
        plot = source;
        analysis.gameObject.SetActive(true);
        analysis.SetParent(parent, false);
        analysis.SetAsLastSibling();
        var p = source;
        float x = p.Selected >= 0 && p.Selected < p.Positions.Count ? GroundTrackPlot.Project(p.Positions[p.Selected]).x : 0;
        analysis.anchoredPosition = new Vector2(x < 0 ? 470 : -470, 0);
        Invalidate();
    }

    private void StopForecast()
    {
        if (strip)
        {
            ClearPass();
            strip.Serving = null;
            strip.gameObject.SetActive(false);
            pathNames = null;
        }
        job.Cancel();
        forecast = null;
    }

    internal void Close()
    {
        StopForecast();
        if (analysis) analysis.gameObject.SetActive(false);
        plot = null;
    }

    internal void Invalidate()
    {
        if (!Visible) return;
        StopForecast();
        pendingAnalysis = true;
        startAfter = Time.unscaledTime + (preview ? .3f : 0);
        nextAreaUpdate = 0;
        for (int i = 0; i < periods.Length; i++)
            periods[i].color = hours == durations[i] ? FlightTheme.Primary : FlightTheme.Control;
        prediction.text = stationStats.text = timelineLabel.text = "";
        forecastAge.text = "Preparing forecast...";
        nextStation.gameObject.SetActive(false);
    }

    private static string Percent(double fraction)
    {
        if (fraction > 0 && fraction < .0005) return "<0.1%";
        if (fraction > .9995 && fraction < 1) return ">99.9%";
        return $"{fraction * 100:F1}%";
    }

    private void Snapshot(GroundTrackPlot p, OrbitEdit edit, bool changed)
    {
        areaGrid.Clear();
        int active = 0, focusLinks = 0;
        double mean = 0;
        for (int i = 0; i < p.Positions.Count; i++)
        {
            var pos = p.Caps[i];
            areaGrid.Add(pos.ToDouble3(), p.Limits[i]);
            mean += Math.Max(0, 1 - p.Limits[i] / (double)pos.magnitude) * .5;
        }
        for (int i = 0; i < p.Sites.Count; i++)
            if (p.LinkCount(i) > 0) active++;
        if (p.ActiveSite >= 0) focusLinks = p.LinkCount(p.ActiveSite);
        var area = areaGrid.Measure();
        double covered = p.Positions.Count == 1 ? mean : area.One;
        string title = preview ? (changed ? "Proposed" : edit.Group != null ? "Saved design" : "Current") :
            selection.View == Scope.Single ? selection.Selected.name : selection.Title;
        analysisScope.text = $"{title}    /    {p.Positions.Count} in scope";
        liveArea.text = $"{Cyan}EARTH NOW</color><pos=52%>Mean links<pos=80%>{mean:F2}\n" +
            $"Covered<pos=28%>{Percent(covered)}<pos=52%>Uncovered<pos=80%>{Percent(1 - covered)}\n" +
            $"2+ satellites<pos=28%>{Percent(area.Two)}<pos=52%>4+ satellites<pos=80%>{Percent(area.Four)}";
        nextStation.gameObject.SetActive(p.Sites.Count > 1);
        liveSites.rectTransform.sizeDelta = new Vector2(p.Sites.Count > 1 ? 370 : 526, 46);
        liveSites.rectTransform.anchoredPosition = new Vector2(p.Sites.Count > 1 ? -78 : 0, 152);
        liveSites.text = p.ActiveSite >= 0
            ? $"{active}/{p.Sites.Count} online<pos=48%>GS{stations.Id(p.ActiveSite):00}   {focusLinks} links"
            : stations.Editable ? "Place a station on the map for contact and outage times."
            : p.Sites.Count > 0 ? "Select a station for contact and outage times." : "No stations in this mission.";
    }

    private void LaunchForecast(GroundTrackPlot p, double now, OrbitEdit edit)
    {
        var bodies = selection.Visible;
        pendingAnalysis = false;
        epoch = now;
        displayedAge = -1;
        var earthBody = ctx.BodyService.CentralBody;
        var local = Quaternion.Inverse(earthBody.transform.rotation);
        var paths = new CoastPath[p.Positions.Count];
        var assigned = preview ? edit.AssignSlots(out _) : null;
        pathNames = new string[paths.Length];
        for (int i = 0; i < paths.Length; i++)
        {
            pathNames[i] = preview ? (edit.Group == null ? edit.Target.name : edit.Draft[i].Spawn.Name) : bodies[i].name;
            var velocity = preview ? edit.Draft[i].Spawn.Velocity :
                (bodies[i].state.velocity - earthBody.state.velocity).ToVector3();
            var craft = preview ? assigned[i] : bodies[i];
            var r = p.Positions[i].ToDouble3();
            var v = (local * velocity).ToDouble3();
            paths[i] = craft ? new CoastPath(r, v, craft) :
                ctx.ObjectPlacementManager.OrbitSpawner.PreviewCoast(r, v, edit.Draft[i].Spawn);
        }
        var sites = new double3[p.Sites.Count];
        for (int i = 0; i < sites.Length; i++) sites[i] = p.Sites[i].ToDouble3();
        int focus = p.ActiveSite, window = hours;
        var mask = p.Mask;
        float radius = p.Radius;
        double mu = PhysicsConstants.GDouble * earthBody.TotalMassKilograms;
        var rules = new StationRule[stations.Count];
        for (int i = 0; i < rules.Length; i++) rules[i] = ctx.Uplinks.Rule(i);
        job.Start(token => CoverageAnalysis.Forecast(paths, sites, focus, mask, radius, mu, window, token, rules));
        forecastAge.text = $"Calculating {hours} h forecast...";
    }

    internal void Tick(OrbitEdit edit = null, bool changed = false)
    {
        if (!Visible) return;
        if (preview && edit == null)
        {
            liveArea.text = liveSites.text = analysisScope.text = method.text = "";
            forecastAge.text = "Fix the orbit fields to preview coverage.";
            return;
        }
        var p = plot;
        if (!pendingAnalysis && (lastCount != p.Positions.Count || lastSites != p.Sites.Count || lastFocus != p.ActiveSite))
            Invalidate();
        double now = ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        if (Time.unscaledTime >= nextAreaUpdate)
        {
            Snapshot(p, edit, changed);
            nextAreaUpdate = preview ? float.PositiveInfinity : Time.unscaledTime + .6f;
        }
        if (pendingAnalysis && Time.unscaledTime >= startAfter)
        {
            lastCount = p.Positions.Count;
            lastSites = p.Sites.Count;
            lastFocus = p.ActiveSite;
            method.text = $"{ModelLabel(ctx)}. No burns. Earth sampled every {CoverageAnalysis.AreaStep(hours) / 60} min.\n" +
                "Stations sampled every 30 s. Short gaps or passes may be missed.\nContinuous means covered at every sample.";
            LaunchForecast(p, now, edit);
        }
        if (job.TryTake(out var report, out var error))
        {
            forecast = error == null ? report : new CoverageAnalysis.Report { Error = error.Message };
            ShowForecast(p);
        }
        if (forecast == null) return;
        double age = Math.Max(0, now - epoch);
        PositionNow(age);
        int elapsed = (int)age;
        if (elapsed == displayedAge) return;
        displayedAge = elapsed;
        string start = elapsed == 0 ? "Starting now" : $"Started {UIHelpers.FormatCountdown(elapsed)} ago";
        if (age >= hours * 3600) start = "Window ended. Refresh forecast.";
        forecastAge.text = $"{Cyan}{hours} H FORECAST</color><pos=38%>{start}";
    }

    private void ShowForecast(GroundTrackPlot p)
    {
        if (forecast.Error != null) { prediction.text = forecast.Error; return; }
        int seconds = hours * 3600;
        string Duration(double t) => UIHelpers.FormatCountdown(Math.Round(t));
        prediction.text = $"Mean Earth coverage<pos=80%>{Percent(forecast.Average)}\n" +
            $"Minimum Earth coverage<pos=80%>{Percent(forecast.Minimum)}\n" +
            $"Continuously covered area<pos=80%>{Percent(forecast.Continuous)}\n" +
            $"Mean downtime per location<pos=80%>{Duration(seconds * (1 - forecast.Average))}";
        if (p.ActiveSite < 0) return;
        stationStats.text = $"{Cyan}GS{stations.Id(p.ActiveSite):00} CONTACT</color>\n" +
            $"Uptime<pos=28%>{Percent(1 - (double)forecast.OutageSeconds / seconds)}<pos=52%>Gaps<pos=80%>{forecast.Gaps}\n" +
            $"Total outage<pos=28%>{Duration(forecast.OutageSeconds)}<pos=52%>Longest gap<pos=80%>{Duration(forecast.LongestGap)}\n" +
            $"Any station linked<pos=80%>{Percent((double)forecast.NetworkSeconds / seconds)}";
        timelineLabel.text = $"<color=#53E4CB>Online</color><pos=16%><color=#FF9D79>Offline</color><pos=38%>Hover or click<pos=80%>0 – {hours} h";
        strip.Serving = forecast.Serving;
        strip.gameObject.SetActive(true);
        strip.SetVerticesDirty();
    }
}
