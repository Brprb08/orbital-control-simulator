using System;
using UnityEngine;

public sealed partial class MissionConsole
{
    private const double PassWindow = 4 * 3600;
    private int relayRevision = -1;
    private ConjunctionSweep.Pass? predictedPass;
    private bool predictedHold;
    private double passEpoch;

    private void SetRelayReadout(bool visible)
    {
        if (!relayReadout) return;
        var row = (RectTransform)relayReadout.transform.parent;
        if (row.gameObject.activeSelf == visible) return;
        row.gameObject.SetActive(visible);
        notice.rectTransform.anchoredPosition += Vector2.down * (visible ? row.rect.height : -row.rect.height);
    }

    private string RelayReadout()
    {
        var ship = flight.Ship;
        var relay = flight.Partner;
        var earth = ctx.BodyService.CentralBody;
        if (!relay || !ship || !earth) return string.Empty;

        var nodes = ctx.ManeuverNodeManager;
        if (nodes.EditingNode is { isFinalized: false } draft)
        {
            var preview = nodes.previewController;
            if (!preview || preview.SettledPreview != draft) return "Updating pass…";
            if (draft.insufficientPropellant) return "Reduce duration to stay within fuel limits.";
            if (draft.predictedBurnEndTime <= flight.Time) return "Update the draft time.";
            // The cutoff already includes earlier queued burns. Project Relay to
            // that same instant before comparing their two subsequent coasts.
            if (relayRevision != preview.PredictionRevision)
            {
                relayRevision = preview.PredictionRevision;
                passEpoch = flight.Time;
                double horizon = draft.predictedBurnEndTime - passEpoch + PassWindow;
                predictedPass = flight.Hold.PreviewHold(draft, relay, earth, passEpoch);
                predictedHold = predictedPass.HasValue;
                predictedPass ??= ConjunctionSweep.After(draft, relay, earth, passEpoch, horizon);
            }
            if (!predictedPass.HasValue) return "No pass prediction available";
            var pass = predictedPass.Value;
            string time = Clock(UIHelpers.BurnCountdown(passEpoch + pass.Seconds - flight.Time));
            if (pass.Meters <= (ship.radius + relay.radius) * SimulationUnits.MetersPerUnit)
                return $"<color={Warning}>Collision risk with Relay   /   Pass in {time}</color>";
            string range = pass.Meters / 1000 <= definition.Tolerance ? Good : "#FFFFFF";
            string speed = pass.Speed <= definition.SpeedLimit ? Good : "#FFFFFF";
            string label = predictedHold ? "Hold ends in" : pass.ClosingAtEnd ? "Still closing at" : "Pass in";
            return $"<color=#FFC570>{label}</color>   {time}    /    <color={range}>{pass.Meters/1000:N2} km</color>" +
                $"    /    <color={speed}>{pass.Speed:N2} m/s</color>";
        }

        double angle = OrbitalCalculations.PhaseDegrees(ship.state.position - earth.state.position,
            ship.state.velocity - earth.state.velocity, relay.state.position - earth.state.position);
        if (!double.IsFinite(angle) || !RendezvousPanelUIController.TryMeasure(ship.state.position,
            ship.state.velocity, relay.state.position, relay.state.velocity, out _, out double rate))
            return "Relative motion unavailable";
        string phase = Math.Abs(angle) < .005 ? "Aligned" : $"{Math.Abs(angle):F2}° {(angle > 0 ? "ahead" : "behind")}";
        string motion = Math.Abs(rate) < .005 ? "Steady range" :
            $"{(rate < 0 ? "Closing" : "Separating")}  {Math.Abs(rate):N2} m/s";
        return $"<color=#FFC570>Relay</color>   {phase}    /    {motion}";
    }
}
