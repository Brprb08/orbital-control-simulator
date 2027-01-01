using System;
using System.Linq;
using TMPro;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UI;
using Status = FormationSpacing.Status;
using Entry = FleetRoster.Entry;
using static FlightControls;

internal sealed partial class FleetOperations
{
    private TMP_Text spacingStatus;
    private Button reviewSpacing, slotAction;
    private ConstellationRecord spacingGroup;

    private static string SpacingSummary(ConstellationRecord group, out bool review)
    {
        int drifting = 0, planes = 0, observed = 0, available = 0;
        foreach (var plane in group.Planes)
        {
            drifting += plane.Spacing.Drifting;
            if (plane.Spacing.NeedsReview) planes++;
            if (plane.Spacing.Eligible >= 2) available++;
            observed += plane.Spacing.Observing;
        }
        int open = group.Definition.TotalSatellites - group.Planes.Sum(p => p.Members.Count);
        review = drifting + planes + observed + open > 0;
        if (open > 0)
        {
            string vacancies = open == 1 ? "1 open slot" : $"{open} open slots";
            if (planes > 0) return $"{vacancies}   /   {planes} to check";
            if (drifting > 0) return $"{vacancies}   /   {drifting} drifting";
            if (observed > 0) return $"{vacancies}   /   {observed} to watch";
            return vacancies;
        }
        if (planes > 0 && drifting > 0) return $"{drifting} drifting   /   {planes} {(planes == 1 ? "plane" : "planes")} to check";
        if (planes > 0) return planes == 1 ? "1 plane needs review" : $"{planes} planes need review";
        if (drifting > 0) return drifting == 1 ? "1 satellite drifting" : $"{drifting} satellites drifting";
        if (observed > 0) return $"{observed} under observation";
        return available < group.Planes.Count ? "Spacing incomplete" : "Spacing nominal";
    }

    private bool CurrentGroup(out ConstellationRecord group)
    {
        group = null;
        return Ctx.CanCommandFleet && roster.Current?.Member && Ctx.ConstellationRegistry &&
            Ctx.ConstellationRegistry.TryGetPlaneForBody(roster.Current.Body, out group, out _);
    }

    private void DrawSpacingStatus()
    {
        if (tab != View.Overview || confirmRules || !CurrentGroup(out var group))
        {
            spacingStatus.gameObject.SetActive(false);
            reviewSpacing.gameObject.SetActive(false);
            return;
        }
        details.lineSpacing = 62;
        spacingStatus.text = SpacingSummary(group, out bool show);
        spacingStatus.color = show ? Amber : Muted;
        spacingStatus.gameObject.SetActive(true);
        reviewSpacing.gameObject.SetActive(show || !Ctx.IsMission);
        Caption(reviewSpacing).text = show ? "Review" : "Slots";
    }

    private void ReviewSpacing()
    {
        if (!CurrentGroup(out var group)) return;
        OpenActivity(null);
        spacingGroup = group;
        grid.FocusId = roster.All.FirstOrDefault(e => e.Member && e.Member.constellationId == group.Id &&
            e.Member.Spacing.State is Status.Drifting or Status.Ambiguous or Status.Observing)?.Body.ScenarioId;
        Refresh();
    }

    private static string SpacingLabel(FormationSpacing.Reading reading, out Color32 ink)
    {
        ink = reading.State switch {
            Status.Drifting => Coral,
            Status.Ambiguous or Status.Observing => Amber,
            _ => Muted
        };
        return reading.State switch {
            Status.Nominal => "OK",
            Status.Drifting or Status.Observing => $"{reading.ErrorDegrees:+0.00;-0.00;0}°",
            Status.Ambiguous => "Check",
            Status.Excluded => "Away",
            Status.Busy => "Busy",
            _ => "-"
        };
    }

    private void ShowSpacingState(FormationSpacing.Reading reading)
    {
        SpacingLabel(reading, out var color);
        cellState.color = reading.State == Status.Nominal ? Green : color;
        cellState.text = reading.State switch {
            Status.Nominal => "Spacing nominal",
            Status.Drifting => "Drift confirmed",
            Status.Observing => "Under observation",
            Status.Ambiguous => "Review plane",
            Status.Excluded => "On assignment",
            Status.Busy => "Maneuver in progress",
            _ => "Spacing unavailable"
        };
    }

    private static string SpacingOffset(FormationSpacing.Reading reading)
    {
        if (!double.IsFinite(reading.ErrorDegrees)) return "";
        double angle = reading.ErrorDegrees;
        if (Math.Abs(angle) < .0005) return "Within 0.001° of slot";
        return $"{Math.Abs(angle):0.000}° {(angle > 0 ? "ahead of" : "behind")} slot";
    }

    private static string SlotLimits => $"{FormationTransfer.SlotMeters} m and {FormationTransfer.SlotMps} m/s";
    private static string SlotErrors(double meters, double speed) => $"{meters:N1} m    /    {speed:N4} m/s";

    private void DrawMaintenanceOutcome(FleetOperation.Result row, Entry entry)
    {
        var spacing = entry?.Member ? entry.Member.Spacing : default;
        ShowSpacingState(spacing);
        cellState.text = "Now    /    " + cellState.text;
        string offset = SpacingOffset(spacing);
        string arrival = row.state == FleetState.Applied ? "No burn needed" :
            !row.arrivalRecorded ? "Arrival not recorded" :
            (row.ArrivalMissed ? "Arrival off target" : "Arrival on target") +
            "\n" + SlotErrors(row.arrivalMeters, row.arrivalMps);
        cellNote.text = (offset.Length > 0 ? offset + "\n\n" : "") + arrival;
        cellNumbers.text = row.state == FleetState.Applied ? "" :
            $"Burns verified    {row.completed} of 2\nPlanned    {row.Expected:N3} m/s\nDelivered    {row.actual:N3} m/s";
    }

    private void ShowSlotDetails()
    {
        var row = grid.Focus?.Order;
        if (row == null || operation?.maintainSpacing != true) return;
        var leader = roster.All.FirstOrDefault(e => e.Body.ScenarioId == (row.reference ?? operation.reference))?.Body;
        bool measured = TransferProgress.MeasureSlot(Ctx, leader, grid.Focus.Live?.Body, out var meters, out var speed, true);
        menu.Add("At cutoff    /    " + (row.arrivalRecorded ?
            SlotErrors(row.arrivalMeters, row.arrivalMps) : "Not recorded"), null);
        menu.Add("When opened    /    " + (measured ? SlotErrors(meters, speed) : "Reference unavailable"), null);
        OpenMenu("Slot error", $"The {SlotLimits} limits apply at cutoff. Live spacing tracks progress around the orbit.");
    }

    private void DrawSpacingActivity()
    {
        activityName.text = "Station keeping    /    " + spacingGroup.Name;
        activitySummary.text = SpacingSummary(spacingGroup, out _);
        activityHint.text = "Spacing follows time around the orbit. Positive values mean ahead. Check means review the plane.";
        Caption(groupAction).text = "Preview corrections";
        slotAction.interactable = true;
        Caption(slotAction).text = grid.Focus?.Vacancy != null ? "Assign spare" : "Slot options";
        if (grid.Focus?.Vacancy != null)
        {
            DrawVacancy();
            return;
        }
        if (grid.Focus?.Live == null) return;
        var reading = grid.Focus.Live.Member.Spacing;
        ShowSpacingState(reading);
        cellNote.text = double.IsFinite(reading.ErrorDegrees) ? SpacingOffset(reading) :
            reading.State == Status.Ambiguous ? "No majority agrees on the spacing. Compare the whole plane in the preview." :
            "This satellite is outside the current spacing calculation.";
        cellNumbers.text = $"Fuel    {grid.Focus.Live.FuelDetail}\nReserve    {grid.Focus.Live.Reserve}";
        if (reading.State == Status.Observing)
        {
            double interval = FormationMonitor.IntervalSeconds;
            double due = Math.Ceiling((reading.Since + FormationSpacing.HoldSeconds) / interval) * interval;
            cellExtra.text = $"Drift check in {TimeFormatUtils.FleetClock(Math.Max(0, due - now))}\n" +
                "A sustained offset is required before a correction can be planned.";
        }
        else if (reading.State == Status.Drifting)
            cellExtra.text = "Preview corrections to check the fuel and flight time needed to restore spacing.";
        else cellExtra.text = "Preview checks the entire constellation. Fleet selections stay unchanged.";
    }

    private void DrawVacancy()
    {
        cellName.text = "Open slot";
        cellLocation.text = $"{spacingGroup.Name}   /   P{grid.Focus.Plane + 1:00}-{grid.Focus.Slot + 1:00}";
        cellState.color = Accent;
        cellState.text = "No spacecraft assigned";
        if (Ctx.IsMission) return;
        int spares = roster.All.Count(e => !e.Member);
        cellNote.text = spares == 0 ? "Deploy an independent satellite in this plane to fill the slot." :
            "Choose an independent satellite. Its orbit, fuel and observations stay with it.";
        cellNumbers.text = spares == 1 ? "1 independent satellite" : $"{spares} independent satellites";
        cellExtra.text = "Use Preview corrections to plan the flight into position once drift is confirmed.";
        slotAction.interactable = spares > 0;
        activityHint.text = "Open slots keep their original position in the plane.";
    }

    private void ChooseSlotAction()
    {
        if (grid.Focus == null || spacingGroup == null || Ctx.IsMission) return;
        int plane = grid.Focus.Plane, slot = grid.Focus.Slot;
        var group = spacingGroup;
        if (grid.Focus.Vacancy.HasValue)
        {
            ChooseSpare(group, plane, slot);
            return;
        }
        var entry = grid.Focus.Live;
        if (entry == null || !entry.Body) return;
        var body = entry.Body;
        if (Ctx.Survey != null && Ctx.Survey.For(body) == null)
            menu.Add("Join active survey", () =>
            {
                if (Ctx.Survey?.Enlist(body) == true) Changed();
                else OpenMenu("Survey", "The satellite or survey is no longer available.");
            });
        var registry = Ctx.ConstellationRegistry;
        string error = registry.CheckSlotChange(body, group, plane, slot, true);
        if (error == null)
            menu.Add("Release slot", () =>
            {
                menu.Add("Keep satellite in independent flight", () =>
                {
                    string issue = registry.ReleaseSlot(body, group, plane, slot);
                    if (issue != null) { OpenMenu("Slot unchanged", issue); return; }
                    grid.FocusId = FleetActivityGrid.VacancyId(plane, slot);
                    Changed();
                });
                OpenMenu("Release slot?", "The spacecraft keeps its orbit, fuel and survey data. You can assign it again.");
            });
        OpenMenu(entry.Name, error ?? "Releasing the slot keeps this spacecraft in flight.");
    }

    private void ChooseSpare(ConstellationRecord group, int plane, int slot)
    {
        var target = SlotPosition(group, plane, slot);
        double Range(Entry e) => target.HasValue ?
            math.distance(target.Value, e.Body.state.position) * SimulationUnits.KilometersPerUnit : 0;
        foreach (var e in roster.All.Where(e => !e.Member).OrderBy(Range).ThenBy(e => e.Name))
        {
            string range = target.HasValue ? $"   /   {Range(e):N0} km" : "";
            string fuel = e.Body.HasUsableThrust ? e.Reserve : "No thrust";
            menu.Add($"{e.Name}{range}   /   {fuel}", () => ConfirmSpare(e, group, plane, slot));
        }
        string note = target.HasValue ? "Distance to slot when opened    /    Available delta-v" :
            "No reference satellite in this plane. Choose an independent spacecraft.";
        OpenMenu($"Assign to P{plane + 1:00}-{slot + 1:00}", note, menu.HasPages ? SpacecraftSearch : null);
    }

    private double3? SlotPosition(ConstellationRecord group, int plane, int slot)
    {
        var reference = group.GetPlane(plane).Members.FirstOrDefault(b => b && !Ctx.BodyRuntimeCoordinator.IsPendingRemoval(b));
        if (!reference || !reference.TryGetComponent<ConstellationMember>(out var member)) return null;
        var layout = group.Definition;
        double phase = layout.SlotTurns(slot, plane) - layout.SlotTurns(member.slotIndex, plane);
        double mu = PhysicsConstants.GDouble * Ctx.BodyService.CentralBody.TotalMassKilograms;
        return FormationSpacing.TryPhaseOffset(reference.state.position, reference.state.velocity, mu, phase,
            reference.J2Scale, reference.TotalMassKilograms, out var p, out _) ? p : null;
    }

    private void ConfirmSpare(Entry entry, ConstellationRecord group, int plane, int slot)
    {
        var registry = Ctx.ConstellationRegistry;
        var body = entry.Body;
        string error = registry.CheckSlotChange(body, group, plane, slot, false);
        if (error != null) { OpenMenu("Slot unchanged", error); return; }
        void Assign(bool survey)
        {
            string issue = registry.AssignSlot(body, group, plane, slot);
            if (issue != null) { OpenMenu("Slot unchanged", issue); return; }
            if (survey) Ctx.Survey?.Enlist(body);
            grid.FocusId = body.ScenarioId;
            Changed();
        }
        menu.Add("Assign to slot", () => Assign(false));
        if (Ctx.Survey != null && Ctx.Survey.For(body) == null)
            menu.Add("Assign and join survey", () => Assign(true));
        string note = body.HasUsableThrust ? "Check spacing before planning a correction. No burn will be sent." :
            "No usable engine. This spacecraft will coast and cannot correct its spacing.";
        OpenMenu(entry.Name, $"P{plane + 1:00}-{slot + 1:00}    /    Keep current orbit and fuel\n{note}");
    }
}
