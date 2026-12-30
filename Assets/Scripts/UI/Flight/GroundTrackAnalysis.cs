using System;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UI;

internal sealed partial class GroundTrackMap
{
    private RectTransform analysis;
    private TMP_Text analysisScope, liveArea, liveSites, prediction, stationStats, timelineLabel, forecastAge, method;
    private Button nextStation;
    private readonly Image[] periods = new Image[3];
    private readonly int[] durations = { 1, 6, 24 };
    private int hours = 6;
    private CoverageAnalysis.Grid areaGrid;
    private CancellationTokenSource cancelForecast;
    private Task<CoverageAnalysis.Report> job;
    private CoverageAnalysis.Report forecast;
    private float startAfter, nextAreaUpdate;
    private double epoch;
    private int displayedAge;
    private int lastCount, lastSites, lastFocus;
    private bool pendingAnalysis;
    private bool Analyzing => analysis && analysis.gameObject.activeSelf;

    private void BuildAnalysis()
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
        Button("Move", 103, 330, 100, () => { analysis.anchoredPosition *= -1; PlaceBanner(); }, analysis);
        Button("Done", 213, 330, 100, CloseAnalysis, analysis);
        analysisScope = Row(278, 20, 36);
        analysisScope.richText = false;
        liveArea = Row(215, 20, 84);
        liveSites = Text(analysis, "", -78, 152, 370, 18, TextAlignmentOptions.MidlineLeft);
        nextStation = Button("Next station", 192, 151, 142, () =>
        {
            if (plot.Sites.Count == 0) return;
            SelectStation((plot.ActiveSite + 1) % plot.Sites.Count, false);
            if (Editing) UpdateMapPreview();
            InvalidateAnalysis();
        }, analysis).GetComponentInParent<Button>();
        for (int i = 0; i < durations.Length; i++)
        {
            int h = durations[i];
            periods[i] = Button(h + " h", -214 + i * 107, 87, 98, () =>
            {
                hours = h;
                InvalidateAnalysis();
            }, analysis).GetComponentInParent<Button>().image;
        }
        Button("Refresh forecast", 161, 87, 204, InvalidateAnalysis, analysis);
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

    private void ToggleAnalysis()
    {
        CloseSurvey();
        if (Analyzing) { CloseAnalysis(); return; }
        if (!analysis) BuildAnalysis();
        panel.gameObject.SetActive(false);
        analysis.gameObject.SetActive(true);
        PlaceAnalysis();
    }

    private void PlaceAnalysis()
    {
        if (!Analyzing) return;
        analysis.SetParent(Editing ? previewFrame : frame, false);
        analysis.SetAsLastSibling();
        var p = Editing ? previewPlot : plot;
        float x = p.Selected >= 0 && p.Selected < p.Positions.Count ? GroundTrackPlot.Project(p.Positions[p.Selected]).x : 0;
        analysis.anchoredPosition = new Vector2(x < 0 ? 470 : -470, 0);
        InvalidateAnalysis();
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
        cancelForecast?.Cancel();
        cancelForecast?.Dispose();
        cancelForecast = null;
        job = null;
        forecast = null;
    }

    private void CloseAnalysis()
    {
        if (!analysis) return;
        StopForecast();
        analysis.gameObject.SetActive(false);
        analysis.SetParent(frame, false);
    }

    internal void InvalidateAnalysis()
    {
        if (!Analyzing) return;
        StopForecast();
        pendingAnalysis = true;
        startAfter = Time.unscaledTime + (Editing ? .3f : 0);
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

    private void Snapshot(GroundTrackPlot p)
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
        string title = Editing ? (changed ? "Proposed" : edit.Group != null ? "Saved design" : "Current") :
            scope == Scope.Constellation ? group.Name : scope == Scope.Single ? selected.name : "All satellites";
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

    private void LaunchForecast(GroundTrackPlot p, double now)
    {
        pendingAnalysis = false;
        epoch = now;
        displayedAge = -1;
        var earthBody = ctx.BodyService.CentralBody;
        var local = Quaternion.Inverse(earthBody.transform.rotation);
        var paths = new CoastPath[p.Positions.Count];
        var assigned = Editing ? edit.AssignSlots(out _) : null;
        pathNames = new string[paths.Length];
        for (int i = 0; i < paths.Length; i++)
        {
            pathNames[i] = Editing ? (edit.Group == null ? edit.Target.name : edit.Draft[i].Spawn.Name) : bodies[i].name;
            var velocity = Editing ? edit.Draft[i].Spawn.Velocity :
                (bodies[i].state.velocity - earthBody.state.velocity).ToVector3();
            var craft = Editing ? assigned[i] : bodies[i];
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
        cancelForecast = new CancellationTokenSource();
        var token = cancelForecast.Token;
        var rules=StationRules();
        job = Task.Run(() => CoverageAnalysis.Forecast(paths, sites, focus, mask, radius, mu, window, token,rules), token);
        forecastAge.text = $"Calculating {hours} h forecast...";
    }

    private void TickAnalysis()
    {
        if (!Analyzing) return;
        if (Editing && !ready)
        {
            liveArea.text = liveSites.text = analysisScope.text = method.text = "";
            forecastAge.text = "Fix the orbit fields to preview coverage.";
            return;
        }
        var p = Editing ? previewPlot : plot;
        if (!pendingAnalysis && (lastCount != p.Positions.Count || lastSites != p.Sites.Count || lastFocus != p.ActiveSite))
            InvalidateAnalysis();
        double now = ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        if (Time.unscaledTime >= nextAreaUpdate)
        {
            Snapshot(p);
            nextAreaUpdate = Editing ? float.PositiveInfinity : Time.unscaledTime + .6f;
        }
        if (pendingAnalysis && Time.unscaledTime >= startAfter)
        {
            lastCount = p.Positions.Count;
            lastSites = p.Sites.Count;
            lastFocus = p.ActiveSite;
            method.text = $"{ForecastModel}. No burns. Earth sampled every {CoverageAnalysis.AreaStep(hours) / 60} min.\n" +
                "Stations sampled every 30 s. Short gaps or passes may be missed.\nContinuous means covered at every sample.";
            LaunchForecast(p, now);
        }
        if (job != null && job.IsCompleted)
        {
            forecast = job.IsFaulted ? new CoverageAnalysis.Report { Error = job.Exception.GetBaseException().Message } : job.Result;
            job = null;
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
