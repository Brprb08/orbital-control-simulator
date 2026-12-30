using System.Collections.Generic;
using System.Linq;
using Unity.Mathematics;
using UnityEngine.UI;

internal sealed partial class GroundTrackMap
{
    private sealed partial class FleetOperations
    {
        private Button slotAction;

        private static string VacancyId(int plane, int slot) => $"vacant/{plane}/{slot}";

        private void CollectSlots(List<Cell> cells)
        {
            var layout = spacingGroup.Definition;
            var occupied = new bool[layout.TotalSatellites];
            foreach (var entry in all)
            {
                var member = entry.Member;
                if (!member || member.constellationId != spacingGroup.Id) continue;
                cells.Add(new Cell { Live = entry });
                occupied[member.planeIndex * layout.SatellitesPerPlane + member.slotIndex] = true;
            }
            for (int i = 0; i < occupied.Length; i++)
            {
                if (occupied[i]) continue;
                cells.Add(new Cell { Vacancy = (spacingGroup.Name, i / layout.SatellitesPerPlane, i % layout.SatellitesPerPlane) });
            }
        }

        private void DrawVacancy()
        {
            cellName.text = "Open slot";
            cellLocation.text = $"{spacingGroup.Name}   /   P{focus.Plane + 1:00}-{focus.Slot + 1:00}";
            cellState.color = Accent;
            cellState.text = "No spacecraft assigned";
            if (Ctx.IsMission) return;
            int spares = all.Count(e => !e.Member);
            cellNote.text = spares == 0 ? "Deploy an independent satellite in this plane to fill the slot." :
                "Choose an independent satellite. Its orbit, fuel and observations stay with it.";
            cellNumbers.text = spares == 1 ? "1 independent satellite" : $"{spares} independent satellites";
            cellExtra.text = "Use Preview corrections to plan the flight into position once drift is confirmed.";
            slotAction.interactable = spares > 0;
            activityHint.text = "Open slots keep their original position in the plane.";
        }

        private void ChooseSlotAction()
        {
            if (focus == null || spacingGroup == null || Ctx.IsMission) return;
            int plane = focus.Plane, slot = focus.Slot;
            var group = spacingGroup;
            if (focus.Vacancy.HasValue)
            {
                ChooseSpare(group, plane, slot);
                return;
            }
            var entry = focus.Live;
            if (entry == null || !entry.Body) return;
            var body = entry.Body;
            if (Ctx.Survey != null && Ctx.Survey.For(body) == null)
                options.Add(("Join active survey", () =>
                {
                    if (Ctx.Survey?.Enlist(body) == true) Changed();
                    else OpenMenu("Survey", "The satellite or survey is no longer available.");
                }));
            var registry = Ctx.ConstellationRegistry;
            string error = registry.CheckSlotChange(body, group, plane, slot, true);
            if (error == null)
                options.Add(("Release slot", () =>
                {
                    options.Add(("Keep satellite in independent flight", () =>
                    {
                        string issue = registry.ReleaseSlot(body, group, plane, slot);
                        if (issue != null) { OpenMenu("Slot unchanged", issue); return; }
                        focusId = VacancyId(plane, slot);
                        Changed();
                    }));
                    OpenMenu("Release slot?", "The spacecraft keeps its orbit, fuel and survey data. You can assign it again.");
                }));
            OpenMenu(entry.Name, error ?? "Releasing the slot keeps this spacecraft in flight.");
        }

        private void ChooseSpare(ConstellationRecord group, int plane, int slot)
        {
            var target = SlotPosition(group, plane, slot);
            double Range(Entry e) => target.HasValue ?
                math.distance(target.Value, e.Body.state.position) * SimulationUnits.KilometersPerUnit : 0;
            foreach (var e in all.Where(e => !e.Member).OrderBy(Range).ThenBy(e => e.Name))
            {
                string range = target.HasValue ? $"   /   {Range(e):N0} km" : "";
                string fuel = e.Body.HasUsableThrust ? e.Reserve : "No thrust";
                options.Add(($"{e.Name}{range}   /   {fuel}", () => ConfirmSpare(e, group, plane, slot)));
            }
            string note = target.HasValue ? "Distance to slot when opened    /    Available delta-v" :
                "No reference satellite in this plane. Choose an independent spacecraft.";
            OpenMenu($"Assign to P{plane + 1:00}-{slot + 1:00}", note, options.Count > menuRows.Length);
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
                focusId = body.ScenarioId;
                Changed();
            }
            options.Add(("Assign to slot", () => Assign(false)));
            if (Ctx.Survey != null && Ctx.Survey.For(body) == null)
                options.Add(("Assign and join survey", () => Assign(true)));
            string note = body.HasUsableThrust ? "Check spacing before planning a correction. No burn will be sent." :
                "No usable engine. This spacecraft will coast and cannot correct its spacing.";
            OpenMenu(entry.Name, $"P{plane + 1:00}-{slot + 1:00}    /    Keep current orbit and fuel\n{note}");
        }
    }
}
