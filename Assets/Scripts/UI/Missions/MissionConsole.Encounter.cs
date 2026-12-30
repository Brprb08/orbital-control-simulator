using UnityEngine;
using Objective = MissionDefinition.Objective;

public sealed partial class MissionConsole
{
    private ConjunctionMonitor watch;
    private ConjunctionPanel approach;
    internal bool ApproachPending => !ctx.IsMissionReview && watch?.Current is { Dismissed: false };

    private void UpdateApproaches()
    {
        if (ctx.Scenarios?.Open == true || ctx.TutorialController?.IsOpen == true ||
            ctx.PendingVelocityPlacementController.IsManualVelocityPlacementActive || ctx.TimeController.IsPlanningHeld)
        {
            approach?.Hide();
            return;
        }
        watch.Tick();
        // Full-screen tools show the alert in their own status line. Raising this
        // canvas here would also raise the mission controls over their filters.
        if (watch.Current == null || ctx.UIRoot.FlightPickerOpen || ctx.UIRoot.GroundTrackOpen)
        {
            approach?.Hide();
            return;
        }
        var sheet = section.transform.parent.gameObject;
        approach ??= new ConjunctionPanel(ctx, watch, transform, modal.transform, title.font,
            () => { Open(); sheet.SetActive(false); },
            () => { sheet.SetActive(true); Close(); }, SurveyConsequence);
        approach.Tick(flight?.Mission.Target ?? 0, flight == null ? double.PositiveInfinity :
            System.Math.Max(0, flight.Mission.AvoidanceBudget - flight.DeltaV));
    }

    private string SurveyConsequence(ManeuverNode proposal)
    {
        if (flight?.Encounter?.Survey == null) return null;
        if (flight.Encounter.ProjectSurvey(proposal) is not int cells)
            return "Grid forecast unavailable with other maneuvers.";
        int required = Mathf.CeilToInt(CoverageSurvey.Cells * definition.CoverageTarget / 100f);
        return $"Hour forecast    <color={(cells >= required ? Good : Warning)}>{cells} / {CoverageSurvey.Cells} cells</color>    /    {required} required";
    }

    private string EncounterRecord => Completed(definition.Task, definition.Level)
        ? $"{definition.Level}    /    Best avoidance burn    {PlayerPrefs.GetFloat(RecordKey + "dv"):F2} m/s"
        : $"{definition.Level}    /    No successful passes yet";

    private void EncounterBrief()
    {
        stats.text = $"COAST   {EncounterFlight.CoastMeters} m at 15m 15s     /     MINIMUM   {definition.Target:N0} m     /     BUDGET   {definition.AvoidanceBudget} m/s";
        detailTitle.text = "THE JOB";
        detail.text = definition.Task switch
        {
            Objective.LastWindow => "One channel opens at +30 s for about eight seconds. An Atlas correction is waiting.\nYour upload takes six seconds. Decide which order goes first before contact.",
            Objective.KnockOnEffect => "Move the threatened satellite and keep all twelve flying. Compare clearance and grid coverage in Inspect.\nPress M to see which cells still need a pass before the hour ends.",
            _ => "Relay crosses your orbit in fifteen minutes. You control Survey 01.\nInspect the warning, try a burn and compare the new pass with your minimum."
        };
        history.text = EncounterRecord;
        footer.text = "The warning pauses the clock. All burns on the threatened satellite count toward the budget.";
        Actions("Start mission", Launch, "Back to list", ShowList);
    }

    private string EncounterStatus()
    {
        var e = flight.Encounter;
        if (e.Survey != null) return $"Grid {e.Survey.Percent(0):F1}% / {definition.CoverageTarget}%";
        if (definition.Rules.GroundControl)
        {
            if (e.Received) return "Burn acknowledged";
            if (ctx.Uplinks.First(e.Ship) is { } order) return order.State;
            if (e.Avoidance?.Result is { } result) return "Order " + result.state.ToString().ToLowerInvariant();
            return flight.Time < 39 ? "Awaiting order" : "Window closed";
        }
        return $"Used {flight.DeltaV:F2} / {definition.AvoidanceBudget} m/s";
    }

    private void RefreshEncounter()
    {
        var e = flight.Encounter;
        headline.text = $"<color=#67D5F0>{definition.Number:00}</color>   {definition.Title}    /    ≥ {definition.Target:N0} m    /    ≤ {definition.AvoidanceBudget} m/s";
        string reading = flight.Time > EncounterFlight.PassTime ? "Closest " + ConjunctionPanel.Range(e.Minimum)
            : "T+" + Clock(flight.Time);
        live.text = $"{reading}    /    {EncounterStatus()}";
        progress.fillAmount = (float)(flight.Time / e.Duration);
        progress.color = e.Minimum < definition.Target ? FlightTheme.Coral : FlightTheme.Accent;
    }

    private string EncounterBand()
    {
        var e = flight.Encounter;
        if (e.Routine != null)
        {
            string Status(GroundUplinks.Ticket ticket)
            {
                if (ticket == null) return "No burn ordered";
                if (ticket.Result == null) return ticket.State;
                bool delivered = ticket.Result.state == FleetState.Onboard;
                string label = delivered ? "ACK" : ticket.Result.state.ToString();
                return $"<color={(delivered ? Good : Warning)}>{label}  T+{ticket.Result.ended:0.#} s</color>";
            }
            string routine = e.Routine.Body ? e.Routine.Body.name : "Correction";
            return $"{flight.ShipName}    {Status(e.Avoidance)}       /       {routine}    {Status(e.Routine)}";
        }
        if (e.Survey != null)
        {
            int seen = e.Survey.Visited(0);
            int required = Mathf.CeilToInt(CoverageSurvey.Cells * definition.CoverageTarget / 100f);
            return $"Atlantic grid    {seen} of {CoverageSurvey.Cells} cells visited      /      {required} required";
        }
        const double coast = EncounterFlight.CoastMeters;
        return flight.Ended ? $"Unpowered pass    {coast} m      /      Change in clearance    {e.Minimum - coast:+#,0;-#,0;0} m" : "";
    }

    private void EncounterMenu(bool guidance)
    {
        flightBand.text = EncounterBand();
        stats.text = $"{EncounterStatus()}     /     T+{Clock(flight.Time)}     /     Finish at {Clock(flight.Encounter.Duration)}";
        detailTitle.text = guidance ? "FLIGHT GUIDANCE" : "CLOSEST SO FAR";
        detail.text = !guidance ? $"{ConjunctionPanel.Range(flight.Encounter.Minimum)} from Relay.\nUse Inspect on the warning to compare a burn with the current path."
            : definition.Task == Objective.LastWindow
                ? "Try deferring Atlas so your upload gets the channel. Check for an ACK before ignition.\nIf Prograde costs too much, preview an early Radial In burn."
            : definition.Task == Objective.KnockOnEffect && definition.Level == MissionDefinition.Difficulty.Hard
                ? "Avoiding Relay is only half the job. An inward burn can cost you the final grid cell.\nCompare the clearance from an early Radial Out burn."
            : definition.Level == MissionDefinition.Difficulty.Hard
                ? "You only have 2 m/s. Compare directions at the same speed and ignition time.\nA radial burn can change the crossing more than a prograde burn."
                : "An early burn gives the paths more time to separate. Try a small prograde burn.\nCompare the new distance with the minimum, then adjust the speed change.";
        history.text = EncounterRecord;
        footer.text = "Retry resets the flight and all pending commands.";
        Actions(ResumeCaption, Close, "Retry", () => Leave(true), "Exit mission", () => Leave(false));
    }

    private void EncounterReport()
    {
        var e = flight.Encounter;
        summary.text = $"Closest pass    {ConjunctionPanel.Range(e.Minimum)} at T+{Clock(e.ClosestTime)}\nRequired    {definition.Target:N0} m    /    {EncounterStatus()}";
        flightBand.text = EncounterBand();
        stats.text = $"ELAPSED   {Clock(flight.Time)}     /     {flight.ShipName}   {flight.DeltaV:F2} / {definition.AvoidanceBudget} m/s";
        detailTitle.text = "FLIGHT ANALYSIS";
        detail.text = flight.Complete ? definition.Task switch
            {
                Objective.KnockOnEffect => "You cleared Relay and kept the survey on target for the hour.",
                Objective.LastWindow => "The avoidance order made it aboard before signal loss. The spacecraft fired on its own.",
                _ => "The burn changed where you were when Relay crossed. Try a smaller burn to save propellant."
            }
            : flight.Failure == "Burn budget exceeded" ? "Try a different direction at the same ignition time. An early radial burn can clear the crossing with less propellant."
            : definition.Rules.GroundControl && !e.Received ? "The burn never made it aboard. Check the channel and look for an ACK before ignition."
            : flight.Failure == "Coverage below target" ? "You cleared Relay but missed part of the grid. Try a small Radial Out burn to keep the last pass in reach."
            : "Try an earlier burn or a different direction. Check the new closest pass before committing.";
        history.text = EncounterRecord;
        footer.text = "Retry restores the original orbits and clock.";
        Actions("Retry", () => Leave(true), "Missions", ShowList);
    }
}
