using UnityEngine;
using Objective = MissionDefinition.Objective;

public sealed partial class MissionConsole
{
    private CoveragePlanner planner;
    private readonly System.Collections.Generic.Dictionary<(Objective, MissionDefinition.Difficulty), MissionRules> designs = new();
    private (Objective, MissionDefinition.Difficulty) DesignKey => (definition.Task, definition.Level);
    internal bool Passive => flight?.Coverage != null;
    internal CoverageSurvey Survey => flight?.Coverage ?? flight?.Encounter?.Survey;

    // Only immutable launch rules cross additive scene boundaries. Never share a
    // forecast, a running survey, a UI object or the mutable draft dictionary.
    internal void RestoreDesignsFrom(MissionConsole source)
    {
        foreach (var entry in source.designs)
            designs[entry.Key] = entry.Value;
    }

    private void CoverageBrief()
    {
        stats.text = $"UP TO {definition.Rules.SatelliteLimit} SATELLITES     /     3 FIXED STATIONS     /     450–1,200 KM";
        detailTitle.text = "THE JOB";
        detail.text = "Each cell counts once per hour when a satellite sees it. Your worst hour sets the score.\n" +
            (definition.Task == Objective.DeadAir
                ? "Yakutsk goes dark at 01:00. Everyone needs Fairbanks or Tromsø between 01:00 and 02:30."
                : "Each satellite needs a pass over Fairbanks, Tromsø or Yakutsk. One station is enough.");
        history.text = Completed(definition.Task, definition.Level)
            ? $"{definition.Level}    /    Personal best    {PlayerPrefs.GetFloat(RecordKey + "coverage"):F1}% in the worst hour"
            : $"{definition.Level}    /    No completed surveys yet";
        footer.text = "Preview the design before launch. The satellites coast for the whole day.";
        Actions("Design fleet", DesignFleet, "Back to list", ShowList);
    }

    private CoveragePlanner Planner => planner ??= new CoveragePlanner(section.transform.parent.gameObject,
        title.font, ctx.BodyService.CentralBody, LaunchDesign, ShowList);

    private void DesignFleet()
    {
        designs.TryGetValue(DesignKey, out var draft);
        Planner.Design(definition, draft ?? definition.Rules, () =>
        {
            designs[DesignKey] = planner.Rules;
            planner.Hide();
            if (flight?.Ended == true && flight.Coverage != null && definition == flight.Mission) Report();
            else if (flight != null && !flight.Ended) FlightMenu(false);
            else Brief(definition.Level);
        });
    }

    private void LaunchDesign(MissionRules rules)
    {
        designs[DesignKey] = rules;
        planner.Hide();
        definition = new MissionDefinition(definition.Level, definition.Task, rules);
        Launch();
    }

    private void RefreshCoverage()
    {
        var score = Survey;
        int hour = score.CurrentHour;
        headline.text = $"<color=#67D5F0>{definition.Number:00}</color>   Hour {hour + 1}/24    {score.Percent(hour):F1}% / {definition.Target}%";
        string worst = score.FinishedHours > 0 ? $"{score.Percent(score.WorstHour):F1}%" : "—";
        string links = flight.Time < score.ContactStart ? "Outage at 01:00" : $"Contact {score.Reached}/{score.Total}";
        live.text = $"Worst {worst}    /    {links}    /    {Clock(flight.Time)}";
        progress.fillAmount = (float)(flight.Time / CoverageSurvey.Day);
        progress.color = score.FinishedHours > 0 && score.Percent(score.WorstHour) < definition.Target ||
            flight.Time >= score.Deadline && score.Reached < score.Total
            ? FlightTheme.Coral : FlightTheme.Accent;
    }

    private void CoverageMenu(bool guidance)
    {
        var score = Survey;
        var d = definition.Rules.Constellation.Value;
        flightBand.text = $"{d.Planes} planes    /    {d.SatellitesPerPlane} per plane    /    {FillTheGaps.Altitude(d)} km    /    {d.InclinationDeg}°    /    Phase {d.WalkerPhase}";
        stats.text = $"ELAPSED   {Clock(flight.Time)}      HOURS   {score.FinishedHours} / 24      CONTACT   {score.Reached} / {score.Total}";
        detailTitle.text = guidance ? "DESIGN HINT" : "SURVEY STATUS";
        detail.text = guidance
            ? "More planes spread passes across longitudes. More altitude widens the footprint.\n" +
              "Try more inclination to reach northern stations or change phase to stagger passes."
            : (score.FinishedHours == 0 ? "The first hour is still in progress." :
                $"Worst hour so far    {CoveragePlanner.Interval(score.WorstHour)}    /    {score.Percent(score.WorstHour):F1}%") +
              "\nPress M to see the current hour. Orange cells still need a pass.";
        history.text = "";
        footer.text = "Redesign keeps your layout. Launching again restarts the clock.";
        Actions(ResumeCaption, Close, "Redesign", DesignFleet, "Exit mission", () => Leave(false));
    }

    private void FinishCoverage()
    {
        if (flight.Complete)
        {
            string key = RecordKey + "coverage";
            PlayerPrefs.SetFloat(key, Mathf.Max(PlayerPrefs.GetFloat(key), (float)Survey.Percent(Survey.WorstHour)));
            PlayerPrefs.Save();
        }
        tracker.SetActive(false);
    }

    private void CoverageReport()
    {
        levels.SetActive(false);
        Planner.Report(flight, DesignFleet);
    }
}
