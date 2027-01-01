using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using static FlightControls;

// Analysis forecasts a coast. Survey follows the assigned spacecraft through
// burns, link interruptions and orbit edits, including while the map is closed.
internal sealed partial class GroundTrackMap
{
    private readonly TMP_Text surveyButton;
    private RectTransform surveyPanel;
    private TMP_Text surveyTitle, regionName, surveySummary, surveyRadio, surveyDetail;
    private TMP_Text surveyAction, surveyOption, surveyMode;
    private Image surveyActionFill, surveyOptionFill;
    private SurveyRegion region = SurveyRegion.Atlantic;
    private bool confirmEnd, showSurveyOnOpen, viewingObservers;
    private NBody confirmRelease;
    private bool SurveyOpen => surveyPanel && surveyPanel.gameObject.activeSelf;

    private void BuildSurvey()
    {
        surveyPanel = Box(frame, "Surface survey", 504, 0, 504, 636);
        surveyPanel.gameObject.AddComponent<Image>().color = new Color32(4, 20, 35, 253);
        TMP_Text Row(string name, int y, int height, int size)
        {
            var row = Text(surveyPanel, "", 0, y, 456, size, TextAlignmentOptions.MidlineLeft);
            row.name = name;
            row.lineSpacing = 8;
            row.rectTransform.sizeDelta = new Vector2(456, height);
            return row;
        }
        surveyTitle = Text(surveyPanel, "", -161, 270, 134, 23, TextAlignmentOptions.MidlineLeft);
        surveyTitle.color = FlightTheme.Accent;
        surveyMode = Button("Fleet", -39, 270, 98, ToggleObservers, surveyPanel);
        Button("Move", 70, 270, 98, () => surveyPanel.anchoredPosition *= -1, surveyPanel);
        Button("Done", 179, 270, 98, CloseSurvey, surveyPanel);
        regionName = Row("Region", 208, 40, 20);
        regionName.color = FlightTheme.Muted;
        surveySummary = Row("Coverage", 108, 142, 22);
        surveyRadio = Row("Downlink", -32, 94, 20);
        surveyDetail = Row("Observation", -165, 128, 20);
        foreach (int y in new[] { 177, 21, -92 })
        {
            var line = Box(surveyPanel, "Divider", 0, y, 456, 1).gameObject.AddComponent<Image>();
            line.color = FlightTheme.Line;
            line.raycastTarget = false;
        }
        surveyOption = Button("Time window", -117, -268, 222, SurveyOption, surveyPanel);
        surveyAction = Button("Survey action", 117, -268, 222, SurveyAction, surveyPanel);
        surveyOptionFill = surveyOption.GetComponentInParent<Button>().image;
        surveyActionFill = surveyAction.GetComponentInParent<Button>().image;
    }

    private void ToggleSurvey()
    {
        if (SurveyOpen) { CloseSurvey(); return; }
        analysis.Close();
        panel.gameObject.SetActive(false);
        if (!surveyPanel) BuildSurvey();
        surveyPanel.gameObject.SetActive(true);
        if (ctx.Survey != null) region = ctx.Survey.Region;
        surveyPanel.anchoredPosition = new Vector2(region.Longitude > 0 ? -504 : 504, 0);
        plot.SurveyClicked = SelectSurveyPoint;
        nextRefresh = 0;
    }

    private void CloseSurvey()
    {
        if (!SurveyOpen) return;
        showSurveyOnOpen = false;
        confirmEnd = viewingObservers = false;
        confirmRelease = null;
        surveyPanel.gameObject.SetActive(false);
        plot.Region = null;
        plot.LiveSurvey = null;
        plot.SurveyClicked = null;
        plot.SurveyCell = -1;
        nextRefresh = 0;
    }

    private void SelectSurveyPoint(double latitude, double longitude)
    {
        if (ctx.Survey == null) region = new SurveyRegion(latitude, longitude);
        else plot.SurveyCell = region.CellAt(latitude, longitude);
        confirmEnd = false;
        nextRefresh = 0;
    }

    private void SurveyOption()
    {
        var run = ctx.Survey;
        if (viewingObservers && run != null) { ChooseDownlink(run); return; }
        if (run == null) region = SurveyRegion.Atlantic;
        else if (!confirmEnd)
        {
            run.SetWindow(run.Window == 3600 ? 21600 : run.Window == 21600 ? 900 : 3600);
            ctx.Changes.Modified();
        }
        confirmEnd = false;
        nextRefresh = 0;
    }

    private void SurveyAction()
    {
        if (viewingObservers && ctx.Survey != null) { ChangeAssignment(ctx.Survey); return; }
        if (ctx.Survey != null && !confirmEnd)
        {
            confirmEnd = true;
            nextRefresh = 0;
            return;
        }
        if (ctx.Survey == null)
        {
            FilterBodies();
            if (bodies.Count == 0) return;
            ctx.SetSurvey(new SurfaceSurvey(ctx, region, bodies));
        }
        else ctx.SetSurvey(null);
        confirmEnd = false;
        plot.SurveyCell = -1;
        ctx.Changes.Modified();
        nextRefresh = 0;
    }

    private static string SurveyCoordinate(double lat, double lon) =>
        $"{Math.Abs(lat):0.#}°{(lat < 0 ? "S" : "N")}    {Math.Abs(lon):0.#}°{(lon < 0 ? "W" : "E")}";

    private void RefreshSurvey()
    {
        if (!surveyButton) return;
        var run = ctx.Survey;
        surveyButton.text = run == null || SurveyOpen ? "Survey" : $"Survey  {100d * run.Received / SurveyRegion.Cells:0}%";
        if (!SurveyOpen) return;
        plot.Region = region;
        plot.LiveSurvey = run;
        string place = region.Latitude == SurveyRegion.Atlantic.Latitude && region.Longitude == SurveyRegion.Atlantic.Longitude
            ? "North Atlantic" : SurveyCoordinate(region.Latitude, region.Longitude);
        regionName.text = $"{place}     /     75° × 35°     /     {SurveyRegion.Cells} cells";
        surveyOptionFill.color = FlightTheme.Control;
        surveyActionFill.color = run == null ? FlightTheme.Primary : confirmEnd ? FlightTheme.Danger : FlightTheme.Control;
        UIHelpers.SetActive(surveyMode.transform.parent.gameObject, run != null);
        surveyMode.text = viewingObservers ? "Grid" : "Fleet";
        if (run != null && viewingObservers) { RefreshObservers(run); return; }
        station.text = run == null ? "Click the map to centre the survey" : "Click a cell to inspect its observations";
        if (run == null)
        {
            surveyTitle.text = "SURVEY";
            surveySummary.text = $"{Cyan}Observation fleet</color>\n<noparse>{filter.text}</noparse>    /    {bodies.Count} assigned\n" +
                "Change the map filter to pick who flies.";
            surveyRadio.text = "Each satellite checks the grid every 5 s.\nA station needs 5 s to receive an update.\nFlight commands get the channel first.";
            surveyDetail.text = stations.Count == 0
                ? "<color=#FFC166>No ground stations</color>\nImages stay aboard until you add a site.\nOpen Network setup to place one."
                : $"{Cyan}{stations.Count} ground stations</color>\nThe survey runs with the map closed.\nUse Fleet to change assignments.";
            surveyOption.text = "North Atlantic";
            surveyAction.text = "Start survey";
            legend.text = "SURVEY AREA     /     Click anywhere on the map to move the grid. Use Move to switch sides.";
            return;
        }

        string window = run.Window == 900 ? "15 min" : run.Window == 3600 ? "1 h" : "6 h";
        surveyTitle.text = "SURVEY";
        int ships = run.Recorders.Count, pending = 0, sending = 0;
        for (int i = 0; i < ships; i++)
        {
            var r = run.Recorders[i];
            if (r.Station != 0) sending++;
            else if (r.Pending) pending++;
        }
        string Stat(string color, string label, int count) =>
            $"<color=#{color}>{label}</color><pos=62%>{count,3}<pos=80%>{100d * count / SurveyRegion.Cells:F1}%";
        surveySummary.text = $"Last {window}     /     {ships} assigned\n" +
            Stat("6DE9BD", "Received", run.Received) + "\n" +
            Stat("FFC166", "In orbit only", run.InOrbit) + "\n" +
            Stat("A9BDD5", "No fresh pass", SurveyRegion.Cells - run.Received - run.InOrbit);
        surveyRadio.text = $"{Cyan}Downlinks</color>    {sending} active    /    {pending} waiting\n" +
            (stations.Count == 0 ? "<color=#FFC166>No stations. Open Network setup.</color>" :
            run.Deliveries == 0 ? "Waiting for the first complete packet." :
            $"GS{run.LastStation:00}   /   {SurveyName(run.LastSender)}   /   {Age(ctx.BodyRuntimeCoordinator.SimulationTimeSeconds - run.LastReceipt)} ago") +
            $"\n{run.Deliveries:N0} packets    /    {run.Interruptions:N0} interrupted";
        surveyOption.text = confirmEnd ? "Keep surveying" : "Window    /    " + window;
        surveyAction.text = confirmEnd ? "Clear data" : "End survey";
        surveyDetail.text = confirmEnd
            ? "<color=#FFC166>End survey and clear this grid?</color>\nThis removes the recorded observations.\nYour fleet and stations stay in place."
            : plot.SurveyCell >= 0 ? SurveyCellDetail(run, plot.SurveyCell) :
            SurveyOutlook(run);
        legend.text = $"LAST {window.ToUpperInvariant()}      /      <color=#6DE9BD>Received</color>        <color=#FFC166>In orbit only</color>        <color=#A9BDD5>No fresh pass</color>      /      Age starts at observation";
    }

    private string SurveyOutlook(SurfaceSurvey run)
    {
        if (run.Recorders.Count == 0) return "No satellites assigned.\nChoose Fleet to add an observer.\nReceived data stays on the ground.";
        if (run.Received == 0)
            return "Click a cell to check its age.\nAmber cells have a fresh observation\nwaiting for a ground station.";
        double remaining = run.FirstExpiry - ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        return $"{Cyan}Oldest received cell</color>\nExpires in {Age(remaining)} unless refreshed.\n" +
            (run.InOrbit == 0 ? "Click a cell to check its age." : "Pick an amber cell, then Fleet to send it.");
    }

    private static string SurveyName(string name)
    {
        if (string.IsNullOrEmpty(name)) return "Satellite";
        int limit = Math.Min(18, name.Length);
        if (char.IsHighSurrogate(name[limit - 1])) limit--;
        return "<noparse>" + (limit < name.Length ? name.Substring(0, limit) + "…" : name) + "</noparse>";
    }

    private static string Age(double seconds) => double.IsInfinity(seconds) ? "No data" :
        seconds >= 86400 ? $"{seconds / 86400:F1} d" : UIHelpers.FormatCountdown(Math.Max(0, seconds));

    private static string SurveyCellDetail(SurfaceSurvey run, int cell)
    {
        const int width = SurveyRegion.Columns;
        string point = SurveyCoordinate(run.Region.RowLatitude(cell / width + .5), run.Region.ColumnLongitude(cell % width + .5));
        var carrier = run.Carrier(cell);
        string source = carrier ? SurveyName(carrier.name) : "Latest observation";
        return $"{Cyan}{point}</color>\nGround age<pos=65%>{Age(run.GroundAge(cell))}\n" +
            $"{source}<pos=65%>{Age(run.BestAge(cell))}" +
            (carrier ? "\nFleet opens this satellite’s recorder." : "");
    }
}
