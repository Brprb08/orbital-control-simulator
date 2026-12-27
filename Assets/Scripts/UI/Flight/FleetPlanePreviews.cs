using System.Collections.Generic;
using UnityEngine;

internal sealed partial class GroundTrackMap
{
    private sealed partial class FleetOperations
    {
        private sealed class PreviewOrbit
        {
            internal ProceduralLineRenderer Line;
            internal Vector3[] Points;
        }

        private readonly List<PreviewOrbit> previewOrbits = new();
        private readonly List<FleetCommand.Review> comparisonRows = new();
        private bool compareOrbits, focusBound;
        private int nextComparison, visibleComparisons;

        private static (string, int) PlaneKey(NBody body) =>
            body && body.TryGetComponent<ConstellationMember>(out var member)
                ? (member.constellationId, member.planeIndex) : default;

        private void BuildOrbitList()
        {
            comparisonRows.Clear();
            // A shared time says nothing about where each spacecraft is in its orbit.
            // Keep every recipient, including ones that could become eligible after an edit.
            if (nodeDraft.UsesTimedIgnition)
                comparisonRows.AddRange(reviews);
            else
            {
                var seen = new HashSet<(string, int)>();
                foreach (var row in reviews)
                {
                    if (!row.CanInspect) continue;
                    var key = PlaneKey(row.Body);
                    if (key.Item1 != null && seen.Add(key)) comparisonRows.Add(row);
                }
            }
            if (comparisonRows.Count < 2) compareOrbits = false;
        }

        private void ToggleOrbitPreviews()
        {
            compareOrbits = !compareOrbits;
            RefreshComparisons();
        }

        private void HidePreviewOrbits(int start = 0)
        {
            nextComparison = comparisonRows.Count;
            for (int i = start; i < previewOrbits.Count; i++)
                if (previewOrbits[i].Line) previewOrbits[i].Line.gameObject.SetActive(false);
        }

        private void DrawEditedOrbit(ManeuverNode burn)
        {
            focusBound = DrawOrbit(0, burn);
            if (!focusBound) nodeNote.text += "   /   No closed orbit";
            RefreshComparisons();
        }

        private void RefreshComparisons()
        {
            bool individual = nodeDraft.UsesTimedIgnition;
            bool available = comparisonRows.Count > 1 && (individual || PlaneKey(focusedResult.Body).Item1 != null);
            orbitToggle.gameObject.SetActive(available);
            orbitToggle.image.color = compareOrbits ? Active : Idle;
            Caption(orbitToggle).text = individual ? "Show all orbits" : "Show all planes";
            if (!available || !compareOrbits || !focusedResult.CanInspect)
            {
                HidePreviewOrbits(1);
                return;
            }

            // Disabling a line object releases its GPU buffers. Keep those buffers
            // during slider drags, but never draw a stale prediction.
            for (int i = 1; i < previewOrbits.Count; i++)
                if (previewOrbits[i].Line) previewOrbits[i].Line.SetVisibility(false);
            visibleComparisons = 0;
            nextComparison = 0;
        }

        // Reuse the review until an edit. Spread new forecasts over frames and
        // leave the focused orbit and ignition marker responsive while dragging.
        private void TickOrbitPreviews()
        {
            if (nextComparison >= comparisonRows.Count) return;
            var (body, burn) = proposedNodes[focusNode];
            bool individual = nodeDraft.UsesTimedIgnition;
            var focus = individual ? default : PlaneKey(body);
            bool second = focusedResult.Second != null && burn == focusedResult.Second;
            double deadline = Time.realtimeSinceStartupAsDouble + .002;
            do
            {
                var original = comparisonRows[nextComparison++];
                if (individual ? original.Body == body : PlaneKey(original.Body) == focus) continue;
                var row = nodeChanged ? nodeDraft.Preview(Ctx, original.Body, allowMinimumPreview: true) : original;
                var candidate = second ? row.Second : row.Node;
                if (row.CanInspect && candidate != null && DrawOrbit(visibleComparisons + 1, candidate))
                    visibleComparisons++;
            }
            while (nextComparison < comparisonRows.Count && Time.realtimeSinceStartupAsDouble < deadline);

            if (nextComparison < comparisonRows.Count)
            {
                Caption(orbitToggle).text = "Updating orbits...";
                return;
            }
            int shown = visibleComparisons + (focusBound ? 1 : 0);
            if (shown == comparisonRows.Count)
                Caption(orbitToggle).text = individual ? "All orbits" : "One per plane";
            else
            {
                HidePreviewOrbits(visibleComparisons + 1);
                Caption(orbitToggle).text = $"{shown} of {comparisonRows.Count} {(individual ? "orbits" : "planes")}";
            }
        }

        private bool DrawOrbit(int index, ManeuverNode burn)
        {
            if (index == previewOrbits.Count) previewOrbits.Add(new PreviewOrbit());
            var orbit = previewOrbits[index];
            if (!orbit.Line)
            {
                var go = new GameObject(index == 0 ? "Proposed post-burn orbit" : "Comparison orbit");
                go.transform.SetParent(Ctx.TrajectoryRenderer ? Ctx.TrajectoryRenderer.transform : nodeLayer, false);
                orbit.Line = go.AddComponent<ProceduralLineRenderer>();
                orbit.Line.SetScreenSpaceLineWidth(index == 0 ? 2.5f : 1.5f);
                orbit.Line.SetLineColor(index == 0 ? "#FFB740" : "#CF9053");
            }
            var earth = Ctx.BodyService.CentralBody;
            bool bound = TrajectoryConicSampler.TrySampleBoundOrbit(burn.predictedPostBurnPosition,
                burn.predictedPostBurnVelocity, earth.state.position, earth.TotalMassKilograms, 256,
                out var points, earth.radius, orbit.Points);
            orbit.Line.gameObject.SetActive(bound);
            if (bound)
            {
                orbit.Points = points;
                orbit.Line.UpdateLine(points, smoothClosedLoop: true);
                orbit.Line.SetVisibility(true);
            }
            return bound;
        }
    }
}
