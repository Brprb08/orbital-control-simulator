using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

internal sealed partial class GroundTrackMap
{
    private PassGraphic strip, graphs;
    private RectTransform banner, passCard, nowLine, chartLine, timeLine, passMap;
    private TMP_Text nowTag, passName, passBounds, elevationInfo, altitudeInfo, instant, passHint, previewBanner;
    private Button unpin;
    private StationPass inspected;
    private GroundTrackPlot predicted;
    private string[] pathNames;
    private bool pinned;
    private int hoverIndex = -1;

    private static RectTransform CursorLine(Transform parent, float height, Color color)
    {
        var line = Box(parent, "Time cursor", 0, 0, 3, height);
        var image = line.gameObject.AddComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
        return line;
    }

    private void BuildInspector()
    {
        strip = Box(analysis, "Contact timeline", 0, -242, 524, 30).gameObject.AddComponent<PassGraphic>();
        strip.Inspect = InspectStrip;
        strip.Leave = () => { if (!pinned) ClearPass(); };
        nowLine = CursorLine(strip.transform, 43, Color.white);
        nowTag = Text(nowLine, "NOW", 0, -32, 66, 17);
        nowTag.fontStyle = FontStyles.Bold;
        timeLine = CursorLine(strip.transform, 35, new Color32(255, 208, 71, 255));
        passCard = Box(analysis, "Pass details", 0, 50, 566, 482);
        passCard.gameObject.AddComponent<Image>().color = new Color32(4, 20, 35, 255);
        TMP_Text Label(float y, float size) =>
            Text(passCard, "", 0, y, 524, size, TextAlignmentOptions.MidlineLeft);
        passName = Text(passCard, "", -80, 208, 364, 22, TextAlignmentOptions.MidlineLeft);
        passName.richText = false;
        unpin = Button("Back to stats", 183, 207, 158, ClearPass, passCard).GetComponentInParent<Button>();
        passBounds = Label(143, 20);
        passBounds.rectTransform.sizeDelta = new Vector2(524, 74);
        graphs = Box(passCard, "Pass charts", 0, -30, 524, 200).gameObject.AddComponent<PassGraphic>();
        graphs.Inspect = (fraction, clicked) =>
        {
            if (pinned && clicked && inspected != null)
                ShowInstant(inspected.Start + fraction * (inspected.End - inspected.Start));
        };
        chartLine = CursorLine(graphs.transform, 187, new Color(1, 1, 1, .65f));
        elevationInfo = Label(82, 19);
        altitudeInfo = Label(-26, 19);
        instant = Label(-157, 20);
        passHint = Label(-210, 17);
        passHint.rectTransform.sizeDelta = new Vector2(524, 50);
        strip.gameObject.SetActive(false);
        passCard.gameObject.SetActive(false);
        timeLine.gameObject.SetActive(false);
    }

    private void ClearPass()
    {
        pinned = false;
        hoverIndex = -1;
        inspected = null;
        graphs.Pass = null;
        passCard.gameObject.SetActive(false);
        timeLine.gameObject.SetActive(false);
        if (passMap) passMap.gameObject.SetActive(false);
        if (telemetry) telemetry.enabled = true;
        if (station) station.enabled = true;
        if (legend) legend.enabled = true;
        if (previewStatus) previewStatus.enabled = true;
    }

    private void PositionNow(double age)
    {
        if (!strip.gameObject.activeSelf) return;
        nowLine.gameObject.SetActive(age <= hours * 3600);
        float x = 524 * Mathf.Clamp01((float)(age / (hours * 3600))) - 262;
        nowLine.anchoredPosition = new Vector2(x, 0);
        nowTag.rectTransform.anchoredPosition = new Vector2(Mathf.Clamp(x, -230, 230) - x, -32);
    }

    private static string Stamp(double seconds) => UIHelpers.FormatCountdown(Math.Round(seconds));

    private void InspectStrip(float fraction, bool click)
    {
        var serving = forecast?.Serving;
        if (serving == null || (pinned && !click)) return;
        int i = Math.Min(serving.Length - 1, (int)(fraction * serving.Length));
        if (serving[i] == 0)
        {
            if (!pinned || click) ClearPass();
            return;
        }
        if (i == hoverIndex && !click) return;
        hoverIndex = i;
        double t = i * CoverageAnalysis.StationStep;
        if (inspected == null || inspected.Member != serving[i] - 1 || t < inspected.Start || t > inspected.End)
        {
            inspected = new StationPass(forecast, i);
            graphs.Pass = inspected;
            graphs.SetVerticesDirty();
            passName.text = $"GS{stationIds[lastFocus]:00}    /    {pathNames[inspected.Member]}";
            string rise = inspected.AlreadyUp ? "Already online at start" : $"Acquired  +{Stamp(inspected.Start)}";
            string loss = inspected.StillUp ? "Online at end" : $"Lost  +{Stamp(inspected.End)}";
            string length = inspected.AlreadyUp || inspected.StillUp ? "Time in window" : "Pass duration";
            passBounds.text = $"{rise}      {loss}\n{length}   {Stamp(inspected.End - inspected.Start)}   /   Forecast offsets";
            elevationInfo.text = $"{Cyan}ELEVATION</color>    0-90\u00b0       Peak   {inspected.Peak:F1}\u00b0";
            altitudeInfo.text = $"<color=#FFCA5D>ALTITUDE</color>     {inspected.Low:N1} - {inspected.High:N1} km";
        }
        pinned = click;
        passCard.gameObject.SetActive(true);
        unpin.gameObject.SetActive(pinned);
        timeLine.gameObject.SetActive(true);
        passHint.text = pinned ? "Click or drag on either plot to move through this pass.\nThe preview leaves simulation time unchanged." :
            "Click to preview this pass on the map.\nWhen passes overlap, the highest satellite in the sky is shown.";
        ShowInstant(Math.Min(inspected.End, fraction * hours * 3600.0));
    }

    private void ShowInstant(double t)
    {
        var point = inspected.At(t);
        float phase = (float)((t - inspected.Start) / Math.Max(.001, inspected.End - inspected.Start));
        chartLine.anchoredPosition = new Vector2(524 * (phase - .5f), 0);
        timeLine.anchoredPosition = new Vector2(524 * ((float)(t / (hours * 3600)) - .5f), 0);
        instant.text = $"+{Stamp(t)}      {Cyan}{point.Elevation:F1}\u00b0 elevation</color>      <color=#FFCA5D>{point.Altitude:N1} km</color>";
        if (!pinned) return;
        if (!passMap)
        {
            passMap = Box(analysis.parent, "Forecast map", 0, 0, 1536, 768);
            var mapImage = passMap.gameObject.AddComponent<RawImage>();
            mapImage.texture = earth.texture;
            mapImage.color = earth.color;
            passMap.gameObject.AddComponent<RectMask2D>();
            predicted = Box(passMap, "Predicted contact", 0, 0, 1536, 768).gameObject.AddComponent<GroundTrackPlot>();
            predicted.raycastTarget = false;
            predicted.Coverage = 1;
            predicted.ActiveSite = 0;
            banner = Box(passMap, "Preview label", 0, -348, 838, 48);
            banner.gameObject.AddComponent<Image>().color = new Color32(4, 20, 35, 250);
            previewBanner = Text(banner, "", 0, 0, 810, 22);
        }
        telemetry.enabled = station.enabled = legend.enabled = false;
        if (previewStatus) previewStatus.enabled = false;
        passMap.SetParent(analysis.parent, false);
        passMap.gameObject.SetActive(true);
        analysis.SetAsLastSibling();
        predicted.Positions.Clear();
        predicted.Positions.Add(point.Position.ToVector3());
        predicted.Limits.Clear();
        predicted.Limits.Add(point.Limit);
        predicted.Radius = forecast.Radius;
        predicted.Sites.Clear();
        predicted.Sites.Add(forecast.Station.ToVector3());
        predicted.Track.Clear();
        foreach (var sample in inspected.Samples)
            predicted.Track.Add(GroundTrackPlot.Project(sample.Position.ToVector3()));
        predicted.SetVerticesDirty();
        PlaceBanner();
        previewBanner.text = $"{Cyan}PASS PREVIEW</color>   /   +{Stamp(t)}   /   <color=#FFCA5D>Gold ring</color>   Usable coverage";
    }

    private void PlaceBanner()
    {
        if (banner) banner.anchoredPosition = new Vector2(-Math.Sign(analysis.anchoredPosition.x) * 288, -348);
    }
}
