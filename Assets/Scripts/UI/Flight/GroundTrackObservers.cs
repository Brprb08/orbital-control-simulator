using UnityEngine;

// A second view of the survey panel. Picking a pending cell follows its
// recorder, even if that satellite was outside the current map filter.
internal sealed partial class GroundTrackMap
{
    private void ToggleObservers()
    {
        if (ctx.Survey == null) return;
        viewingObservers = !viewingObservers;
        if (viewingObservers && plot.SurveyCell >= 0)
        {
            var carrier = ctx.Survey.Carrier(plot.SurveyCell);
            if (carrier)
            {
                if (scope == Scope.Constellation && group != GroupOf(carrier)) scope = Scope.All;
                selected = carrier;
            }
        }
        plot.SurveyClicked = viewingObservers ? null : SelectSurveyPoint;
        confirmEnd = false;
        confirmRelease = null;
        nextRefresh = 0;
    }

    private void ChangeAssignment(SurfaceSurvey run)
    {
        if (!selected) return;
        var observer = run.For(selected);
        if (observer == null)
        {
            if (!run.Enlist(selected)) return;
        }
        else if (confirmRelease == selected) run.Release(selected);
        else
        {
            confirmRelease = selected;
            nextRefresh = 0;
            return;
        }
        confirmRelease = null;
        ctx.Scenarios?.Modified();
        nextRefresh = 0;
    }

    private void ChooseDownlink(SurfaceSurvey run)
    {
        var observer = run.For(selected);
        if (confirmRelease) confirmRelease = null;
        else if (observer == null || !observer.Pending || observer.Station != 0)
            ShowPicker(MapMenu.Satellite, -279);
        else if (run.Prioritize(run.Priority == observer ? null : selected))
            ctx.Scenarios?.Modified();
        nextRefresh = 0;
    }

    private void RefreshObservers(SurfaceSurvey run)
    {
        var observer = run.For(selected);
        if (confirmRelease != selected || observer == null) confirmRelease = null;
        var priority = run.Priority;
        int links = 0;
        for (int i = 0; i < plot.Sites.Count; i++)
            if (plot.IsLinked(i, plot.Selected)) links++;
        string name = SurveyName(selected.name);
        int count = run.Recorders.Count;
        surveyTitle.text = "FLEET";
        regionName.text = $"{count} assigned    /    Select a satellite on the map";
        string state = observer == null ? "Unassigned" : observer.Station != 0 ?
            $"Sending to GS{observer.Station:00}" : !observer.Pending ? "Watching" :
            links == 0 ? "Awaiting contact" : "Awaiting channel";
        surveySummary.text = $"{Cyan}{name}</color>\n{state}\nStations in view<pos=70%>{links}\n" +
            (observer == null ? "No recorder" : $"Newer cells aboard<pos=70%>{run.NewerCells(observer)}");
        surveyRadio.text = priority == null
            ? $"{Cyan}Downlink order</color>\nSatellites take turns when in range.\nFlight commands always go first."
            : $"{Cyan}Priority</color>    {SurveyName(priority.Body.name)}\nNext available five-second slot.\nFlight commands still go first.";
        bool ready = observer is { Pending: true, Station: 0 };
        surveyDetail.text = confirmRelease
            ? "<color=#FFC166>Remove this satellite from the survey?</color>\nUnsent images on this recorder are lost.\nReceived data stays on the ground."
            : observer == null ? "Assign this satellite to collect data\nfrom the next observation onward.\nIts orbit and commands stay the same."
            : ready ? "Send next gives this satellite one turn\nahead of the normal queue. It needs\ncontinuous contact for five seconds."
            : observer.Station != 0 ? "This packet contains the latest images\nfrom the start of the link. A lost link\nleaves those images aboard."
            : "No new images waiting. This recorder\nchecks the grid every five seconds.\nChoose Grid to inspect the coverage.";
        surveyOption.text = confirmRelease ? "Keep assigned" :
            !ready ? "Pick satellite" : priority == observer ? "Clear priority" : "Send next";
        surveyAction.text = confirmRelease ? "Remove" : observer == null ? "Assign" : "Unassign";
        surveyActionFill.color = confirmRelease ? FlightTheme.Danger : observer == null ? FlightTheme.Primary : FlightTheme.Control;
        surveyOptionFill.color = ready && observer != priority && !confirmRelease ? FlightTheme.Primary : FlightTheme.Control;
        station.text = "Click a satellite or use Find satellite";
        legend.text = "SURVEY FLEET     /     Newer cells aboard have a later observation than the ground archive.";
    }
}
