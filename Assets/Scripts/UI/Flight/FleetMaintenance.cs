using System;
using System.Collections;
using System.Linq;
using UnityEngine;

internal sealed partial class GroundTrackMap
{
    private sealed partial class FleetOperations
    {
        private FormationCorrections corrections;
        private IEnumerator correctionWork;
        private FormationCorrections.Comparison comparison;
        private FormationCorrections.Result[] spacingRows;

        private void ChooseMaintenance()
        {
            if (!CurrentGroup(out var group))
            {
                OpenMenu("Station keeping", "Inspect a constellation member to check spacing.");
                return;
            }
            var body = current.Body;
            var member = current.Member;
            bool excluded = member.MaintenanceExcluded;
            options.Add(("Preview corrections", () => StartCorrections(group)));
            options.Add((excluded ? "Return satellite to maintenance" : "Exclude satellite on assignment", () =>
            {
                if (!body || !member || !Ctx.ConstellationRegistry.TryGetPlaneForBody(body, out var live, out _) ||
                    group != live) return;
                member.SetMaintenanceExcluded(!excluded);
                Ctx.ConstellationRegistry.Monitor.Sample(group);
                Changed();
                ChooseMaintenance();
            }));
            OpenMenu("Station keeping", $"Preview the entire {group.Name} constellation. No burns will be sent.\n" +
                $"{body.name}   /   {(excluded ? "On assignment" : "Included")}");
        }

        private void StartCorrections(ConstellationRecord group)
        {
            if (Ctx.TimeController.IsPlanningHeld)
            {
                OpenMenu("Station keeping", "Finish the open plan before checking spacing.");
                return;
            }
            corrections = new FormationCorrections(Ctx, group);
            Ctx.TimeController.BeginPlanningHold();
            correctionWork = corrections.Run();
            OpenMenu("Spacing preview", "Checking spacing. The clock is held.");
            TickCorrections();
        }

        private void EndCorrections()
        {
            if (corrections == null) return;
            (correctionWork as IDisposable)?.Dispose();
            correctionWork = null;
            comparison = null;
            corrections = null;
            if (Ctx.TimeController) Ctx.TimeController.EndPlanningHold();
        }

        private void TickCorrections()
        {
            try
            {
                double deadline = Time.realtimeSinceStartupAsDouble + .006;
                while (correctionWork.MoveNext())
                {
                    if (Time.realtimeSinceStartupAsDouble < deadline) continue;
                    menuNote.text = corrections.Progress + ". The clock is held.";
                    return;
                }
                correctionWork = null;
                ShowSpacingPreview();
            }
            catch
            {
                CloseMenu();
                throw;
            }
        }

        private static string CorrectionName(FormationCorrections.Result row) =>
            row.Body ? row.Body.name : $"Plane {row.Plane + 1}";

        private void ShowCorrections()
        {
            comparison = null;
            var rows = corrections.Results;
            int ready = rows.Count(r => r.Ready);
            double fuel = rows.Where(r => r.Ready).Sum(r => r.Review.Fuel);
            int disputed = rows.Count(r => r.Disputed);
            int blocked = rows.Count - ready - disputed;
            var counts = new System.Collections.Generic.List<string>();
            if (disputed > 0) counts.Add(disputed == 1 ? "1 plane needs review" : $"{disputed} planes need review");
            if (blocked > 0) counts.Add($"{blocked} blocked");
            if (corrections.Observing > 0) counts.Add($"{corrections.Observing} under observation");
            if (corrections.Busy > 0) counts.Add($"{corrections.Busy} busy");
            if (corrections.Excluded > 0) counts.Add($"{corrections.Excluded} excluded");
            string summary = ready == 0 ? rows.Count == 0 ? "No confirmed drift" : "No individual corrections" :
                ready == 1 ? "1 individual correction ready" : $"{ready} individual corrections ready";
            if (fuel > 0) summary += $"    /    {fuel:N3} kg";
            string detail = counts.Count == 0 ? "Clock held. No burns scheduled." : string.Join("    /    ", counts);
            if (disputed > 1 || disputed > 0 && ready > 0)
                options.Add(("Review all planes", () => StartComparison(null)));
            if (ready > 0) OfferReview(ready);
            foreach (var row in rows)
            {
                string status = row.Ready ? $"{row.Review.Cost:N2} m/s    /    {FuelLabel(row)}" :
                    row.Disputed ? "Review plane" : "Blocked";
                options.Add(($"{CorrectionName(row)}     /     {status}", () => ShowCorrection(row)));
            }
            OpenMenu("Spacing preview", summary + "\n" + detail);
        }

        private static string FuelLabel(FormationCorrections.Result row) =>
            row.Body.UnlimitedPropellant ? "Unlimited fuel" : $"{row.Review.Fuel:N3} kg";

        private void CompareErrors(double coasting, double corrected)
        {
            options.Add(($"One orbit after cutoff    /    Coast  {Math.Abs(coasting):N3}°    /    With burns  {Math.Abs(corrected):N3}°", null));
        }

        private void StartComparison(FormationCorrections.Result plane)
        {
            comparison = new FormationCorrections.Comparison();
            correctionWork = plane == null ? corrections.CompareAll(comparison) : corrections.ComparePlane(plane, comparison);
            OpenMenu(plane == null ? "Review all planes" : "Plane comparison", "Comparing layouts. The clock is held.");
            TickCorrections();
        }

        private void ShowCorrection(FormationCorrections.Result row)
        {
            string note = row.Blocked;
            if (row.Disputed)
            {
                note += ". Compare ways to restore the spacing of the whole plane.";
                options.Add(("Compare whole plane", () => StartComparison(row)));
            }
            if (row.Ready)
            {
                var review = row.Review;
                string time = FleetClock(review.Second.predictedBurnEndTime - corrections.Epoch);
                string type = review.Estimated ? "Estimated finish" : "Finish";
                note = $"Reference    {row.Command.Reference.name}\n{type} in {time}    /    {review.Cost:N3} m/s    /    {FuelLabel(row)}";
                options.Add(($"Slot error now     {Math.Abs(row.ErrorNow):N3}° {(row.ErrorNow > 0 ? "ahead" : "behind")}", null));
                CompareErrors(row.CoastError, row.CorrectedError);
                if (corrections.Results.Count(r => r.Ready) == 1) OfferReview(1);
            }
            options.Add(("Back to preview", ShowCorrections));
            OpenMenu(CorrectionName(row), note);
        }

        private void ShowSpacingPreview()
        {
            if (comparison == null) { ShowCorrections(); return; }
            if (comparison.Skipped != null)
            {
                if (comparison.Skipped.Count == 0 && comparison.Transfers != null)
                {
                    ClearMenu();
                    OpenCorrectionList();
                    return;
                }
                string summary = comparison.Issue ?? "You can review the remaining corrections together.";
                if (comparison.Transfers != null) OfferReview(comparison.Transfers.Length);
                options.Add(("Back to preview", ShowCorrections));
                foreach (var item in comparison.Skipped.OrderBy(pair => pair.Key))
                    options.Add(($"Plane {item.Key + 1}     /     {item.Value}", null));
                OpenMenu("Planes left out", summary);
                return;
            }

            var rows = comparison.Transfers;
            string note = comparison.Issue;
            if (rows != null)
            {
                OfferReview(rows.Length);
                string fuel = rows.Any(r => r.Body.UnlimitedPropellant) ? "" : $"    /    {rows.Sum(r => r.Review.Fuel):N3} kg";
                note = $"Best of {comparison.Tried} layouts    /    Reference    {rows[0].Command.Reference.name}\n" +
                    $"{rows.Length} satellites    /    {rows.Sum(r => r.Review.Cost):N2} m/s total{fuel}";
                string time = FleetClock(rows.Max(r => r.Review.Second.predictedBurnEndTime) - corrections.Epoch);
                options.Add(($"Slot spread now    {comparison.Before:N2}°    /    Finish in {time}", null));
                CompareErrors(comparison.Coasting, comparison.Corrected);
            }
            options.Add(("Back to preview", ShowCorrections));
            OpenMenu("Plane comparison", note);
        }

        private void OfferReview(int count)
        {
            options.Add((count == 1 ? "Review 1 correction" : $"Review {count} corrections", OpenCorrectionList));
        }

        private void OpenCorrectionList()
        {
            spacingRows = corrections.Recipients(comparison);
            recipients = spacingRows.Select(r => r.Body).ToArray();
            BeginCommands(spacingRows[0].Command);
        }

        private void BackToSpacing()
        {
            EndCommands(keepPreview: true);
            if (comparison?.Skipped?.Count == 0) ShowCorrections();
            else ShowSpacingPreview();
        }

        private void LoadSpacingReview()
        {
            reviews.Clear();
            reviews.AddRange(spacingRows.Select(r => r.Review));
            ready = reviews.Count;
            reviewPage = 0;
            reviewed = true;
            pendingReview = computing = false;
            viewNodes.interactable = submit.interactable = true;
            int planes = spacingRows.Select(r => r.Plane).Distinct().Count();
            string scope = planes > 1 ? $"{planes} planes" : $"Plane {spacingRows[0].Plane + 1}";
            commandTitle.text = $"Station keeping     /     {scope}     /     Clock held";
            commandInfo.text = Ctx.GroundControl
                ? "Each satellite plans after upload and retries unsafe paths." +
                  (recipients.Any(b => !b.UnlimitedPropellant) ? " Finite fuel limit per satellite is 105% of the estimate." : "")
                : "Only the listed spacecraft will burn. Each reference stays on its current orbit.";
            double finish = reviews.Max(r => r.Second.predictedBurnEndTime) - corrections.Epoch;
            int finite = recipients.Count(b => !b.UnlimitedPropellant);
            string fuel = finite == 0 ? "Unlimited fuel" : $"{reviews.Sum(r => r.Fuel):N3} kg" +
                (finite < ready ? " from finite tanks" : " total");
            commandSummary.text = $"{ready} {(ready == 1 ? "satellite" : "satellites")}     /     {ready * 2} burns     /     {reviews.Sum(r => r.Cost):N2} m/s total" +
                $"     /     {fuel}     /     {(Ctx.GroundControl ? "Estimated finish" : "Finish")} in {FleetClock(finish)}";
            Caption(submit).text = Ctx.GroundControl ? $"Queue {ready} for upload" :
                ready == 1 ? "Confirm 1 correction" : $"Confirm {ready} corrections";
            DrawReview();
        }
    }
}
