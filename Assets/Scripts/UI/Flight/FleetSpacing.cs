using System;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Status = FormationSpacing.Status;

internal sealed partial class GroundTrackMap
{
    private sealed partial class FleetOperations
    {
        private TMP_Text spacingStatus;
        private Button reviewSpacing;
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
            return Ctx.CanCommandFleet && current?.Member && Ctx.ConstellationRegistry &&
                Ctx.ConstellationRegistry.TryGetPlaneForBody(current.Body, out group, out _);
        }

        private void DrawSpacingStatus()
        {
            if (tab != 0 || confirmRules || !CurrentGroup(out var group))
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
            focusId = all.FirstOrDefault(e => e.Member && e.Member.constellationId == group.Id &&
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
            var row = focus?.Order;
            if (row == null || operation?.maintainSpacing != true) return;
            var leader = all.FirstOrDefault(e => e.Body.ScenarioId == (row.reference ?? operation.reference))?.Body;
            bool measured = TransferProgress.MeasureSlot(Ctx, leader, focus.Live?.Body, out var meters, out var speed, true);
            options.Add(("At cutoff    /    " + (row.arrivalRecorded ?
                SlotErrors(row.arrivalMeters, row.arrivalMps) : "Not recorded"), null));
            options.Add(("When opened    /    " + (measured ? SlotErrors(meters, speed) : "Reference unavailable"), null));
            OpenMenu("Slot error", $"The {SlotLimits} limits apply at cutoff. Live spacing tracks progress around the orbit.");
        }

        private void DrawSpacingActivity()
        {
            activityName.text = "Station keeping    /    " + spacingGroup.Name;
            activitySummary.text = SpacingSummary(spacingGroup, out _);
            activityHint.text = "Spacing follows time around the orbit. Positive values mean ahead. Check means review the plane.";
            Caption(groupAction).text = "Preview corrections";
            slotAction.interactable = true;
            Caption(slotAction).text = focus?.Vacancy != null ? "Assign spare" : "Slot options";
            if (focus?.Vacancy != null)
            {
                DrawVacancy();
                return;
            }
            if (focus?.Live == null) return;
            var reading = focus.Live.Member.Spacing;
            ShowSpacingState(reading);
            cellNote.text = double.IsFinite(reading.ErrorDegrees) ? SpacingOffset(reading) :
                reading.State == Status.Ambiguous ? "No majority agrees on the spacing. Compare the whole plane in the preview." :
                "This satellite is outside the current spacing calculation.";
            cellNumbers.text = $"Fuel    {focus.Live.FuelDetail}\nReserve    {focus.Live.Reserve}";
            if (reading.State == Status.Observing)
            {
                double interval = FormationMonitor.IntervalSeconds;
                double due = Math.Ceiling((reading.Since + FormationSpacing.HoldSeconds) / interval) * interval;
                cellExtra.text = $"Drift check in {FleetClock(Math.Max(0, due - now))}\n" +
                    "A sustained offset is required before a correction can be planned.";
            }
            else if (reading.State == Status.Drifting)
                cellExtra.text = "Preview corrections to check the fuel and flight time needed to restore spacing.";
            else cellExtra.text = "Preview checks the entire constellation. Fleet selections stay unchanged.";
        }
    }
}
