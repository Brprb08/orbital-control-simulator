using System;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;
using static FlightControls;

internal sealed partial class GroundTrackMap
{
    private static void RemoveLabel(TMP_Text label)
    {
        if (Application.isPlaying) Object.Destroy(label.gameObject);
        else Object.DestroyImmediate(label.gameObject);
    }

    private void RefreshStations()
    {
        beam.SetValueWithoutNotify(Mask.Width);
        minimum.SetValueWithoutNotify(Mask.Elevation);
        plot.Sites.Clear();
        counts.Clear();
        for (int i = 0; i < stations.Count; i++)
        {
            plot.Sites.Add(stations.Direction(i));
            counts.Add(0);
            if (i < stationLabels.Count) continue;
            var label = Text(plot.transform, "", 0, 0, 104, 17);
            label.fontStyle = FontStyles.Bold;
            stationLabels.Add(label);
        }
        while (stationLabels.Count > stations.Count)
        {
            int last = stationLabels.Count - 1;
            RemoveLabel(stationLabels[last]);
            stationLabels.RemoveAt(last);
        }
        plot.ActiveSite = Math.Min(plot.ActiveSite, stations.Count - 1);
        nextRefresh = nextCommsRefresh = 0;
        InvalidateAnalysis();
    }

    private NetworkWorkspace network;
    private void OpenNetwork()
    {
        if (!stations.Editable || network!=null || ctx.TimeController.IsPlanningHeld) return;
        CloseSurvey();
        analysis.Close();
        ClosePicker();
        panel.gameObject.SetActive(false);
        FilterBodies();
        if (bodies.Count==0) return;
        ctx.TimeController.BeginPlanningHold();
        network = new NetworkWorkspace(ctx.Uplinks, ctx.ConstellationRegistry, selection, frame,
            earth.texture, plot.ActiveSite, FinishNetwork);
        // The planner owns the top row while the clock is held. Keep the flight
        // controls behind the opaque map, even if the flight HUD refreshes.
        RestoreTimePanel();
    }

    private void FinishNetwork(int? activeSite)
    {
        if (activeSite.HasValue)
        {
            plot.ActiveSite = activeSite.Value;
            ctx.Changes.Modified();
        }
        CloseNetwork();
    }

    private void TickNetwork() => network?.Tick();
    private void CloseNetwork()
    {
        if (network==null) return;
        network.Dispose();
        network=null;
        if (IsOpen && timePanel) timePanel.SetParent(root, true);
        if (ctx.TimeController) ctx.TimeController.EndPlanningHold();
        nextRefresh=0;
    }
}
