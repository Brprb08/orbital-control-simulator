using System;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using StopEvent = CoastStop.Event;

[Serializable]
internal sealed class WarpMenu
{
    [Serializable]
    private sealed class Choice
    {
        public StopEvent kind;
        public Button button;
        [NonSerialized] public CoastStop stop;
    }

    [SerializeField] private Button trigger, dismiss;
    [SerializeField] private TMP_Text title, countdown;
    [SerializeField] private Choice[] choices;
    private SimContext ctx;
    private TMP_Text caption;
    private Choice contact;
    private NBody tracked;
    private double epoch;
    private int stationRevision;
    private CancellationTokenSource cancellation;
    private Task<double> acquisition;
    private CoastStop shown;
    private CoastStop approach;
    private const double ArrivalDisplaySeconds = 2.5;
    private NBody arrivalBody;
    private double arrivalUntil;
    private string phase;
    private double shownSeconds;
    private bool open;

    internal void Bind(SimContext context, ButtonBindings buttons)
    {
        if (!trigger) return;
        ctx = context;
        caption = trigger.GetComponentInChildren<TMP_Text>(true);
        buttons.Bind(trigger, Open);
        buttons.Bind(dismiss, () => Dismiss());
        foreach (var choice in choices)
        {
            if (choice.kind == StopEvent.Contact) contact = choice;
            buttons.Bind(choice.button, () => Select(choice.stop));
        }
        ctx.TimeController.Arrived += OnArrival;
    }

    private static string Name(StopEvent kind) => kind switch
    {
        StopEvent.Ignition => $"Ignition −{CoastStop.BurnLead:0} s",
        StopEvent.Perigee => "Perigee",
        StopEvent.Apogee => "Apogee",
        StopEvent.Ascending => "Ascending node",
        StopEvent.Descending => "Descending node",
        StopEvent.Contact => "Ground contact",
        StopEvent.Upload => "Upload result",
        StopEvent.Period => "One period",
        StopEvent.Pass => $"Pass −{CoastStop.ApproachLead:0} s",
        StopEvent.Arrival => $"Arrival −{CoastStop.ApproachLead:0} s",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private void Open()
    {
        var clock = ctx.TimeController;
        if (clock.Destination != null) { clock.SetTimeScale(1); return; }
        if (open || !clock.CanTogglePause || ctx.IsMissionReview) return;
        var meeting = ctx.UIRoot.FlightUI.Rendezvous;
        if (meeting.ReviewingTransfer)
        {
            ctx.Notify("Start or cancel the proposed transfer before warping.");
            return;
        }
        if (ctx.ManeuverNodeManager.EditingNode?.isFinalized == false)
        {
            ctx.Notify("Schedule or discard the draft before warping to an event.");
            return;
        }
        var body = ctx.CameraTracker.CurrentBody;
        var earth = ctx.BodyService.CentralBody;
        if (!body || !earth || body == earth) return;
        tracked = body;
        open = true;
        clock.BeginPlanningHold();
        epoch = ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        stationRevision = ctx.Uplinks.StationRevision;
        // The draggable guide and flight panels can raise their own layers.
        // Keep the choices and outside-click target together above them.
        trigger.transform.parent.SetAsLastSibling();
        dismiss.gameObject.SetActive(true);
        trigger.image.color = FlightTheme.Active;
        title.text = $"<b><color=#67D5F0>WARP TO</color></b>     /     <noparse>{body.name}</noparse>";
        foreach (var choice in choices)
        {
            if (choice.kind == StopEvent.Contact) continue;
            if (choice.kind == StopEvent.Ignition && body.NextCommand == null && ctx.GroundControl &&
                ctx.Uplinks.First(body) is { } upload)
            {
                double limit = Math.Min(epoch + NetworkForecast.HorizonSeconds, upload.Data.deadline);
                Display(choice, limit, limit > epoch ? null : "Due now", StopEvent.Upload);
                continue;
            }
            var reason = CoastStop.Find(choice.kind, body, earth, epoch, out double at);
            Display(choice, at, reason);
        }

        // The final row follows the active tool. The rendezvous display
        // already owns a matched prediction for the selected pair.
        if (meeting.IsModeActive && meeting.TargetBody)
        {
            var other = meeting.TargetBody;
            bool scheduled = ctx.ManeuverNodeManager.HasRendezvousPlan;
            double pass = scheduled ? ctx.ManeuverNodeManager.RendezvousArrivalTime : meeting.CoastPassTime ?? double.NaN;
            double stop = pass - CoastStop.ApproachLead;
            string reason = body.NextCommand != null || other.NextCommand != null ? "Burn first" :
                !double.IsFinite(stop) || other.isThrusting ? "No pass" : null;
            Display(contact, stop, reason, scheduled ? StopEvent.Arrival : StopEvent.Pass, other);
            return;
        }
        var sites = ctx.Uplinks.Stations;
        Display(contact, 0, sites.Count == 0 ? "No stations" : "Searching…");
        if (sites.Count == 0) return;
        cancellation = new CancellationTokenSource();
        acquisition = CoastStop.ContactAsync(body, earth, sites, epoch, cancellation.Token);
    }

    private void Display(Choice choice, double at, string reason, StopEvent? action = null, NBody other = null)
    {
        var kind = action ?? choice.kind;
        if (reason == null && CoastStop.Reached(at, epoch)) reason = "Imminent";
        if (reason == null && kind != StopEvent.Arrival && ctx.ManeuverNodeManager.HasRendezvousPlan &&
            at > ctx.ManeuverNodeManager.RendezvousArrivalTime - CoastStop.ApproachLead)
            reason = "Arrival first";
        choice.stop = reason == null ? new CoastStop(kind, at, tracked, stationRevision, other) : null;
        choice.button.interactable = choice.stop != null;
        var label = choice.button.GetComponentInChildren<TMP_Text>(true);
        label.color = choice.stop == null ? FlightTheme.Muted : FlightTheme.Ink;
        string value = reason ?? UIHelpers.FormatCountdown(UIHelpers.BurnCountdown(at - epoch));
        if (reason == null && kind == StopEvent.Upload) value = "≤" + value;
        label.text = $"{Name(kind)}<pos=202>{value}";
    }

    private void Select(CoastStop stop)
    {
        if (!open || stop == null) return;
        Dismiss();
        if (!ctx.TimeController.WarpTo(stop)) ctx.Notify("The flight plan changed. Choose a new event.");
    }

    internal void Refresh(bool visible)
    {
        if (!trigger || ctx == null) return;
        var clock = ctx.TimeController;
        var body = ctx.CameraTracker.CurrentBody;
        visible &= body && !body.isCentralBody && !ctx.IsMissionReview;
        if (open && (!visible || tracked != body || stationRevision != ctx.Uplinks.StationRevision))
            Dismiss();
        UIHelpers.SetActive(trigger.gameObject, visible);
        trigger.interactable = clock.CanTogglePause || open;
        if (acquisition != null && acquisition.IsCompleted)
        {
            if (acquisition.IsFaulted) Debug.LogException(acquisition.Exception);
            double at = acquisition.Status == TaskStatus.RanToCompletion ? acquisition.Result : double.NaN;
            string reason = double.IsNaN(at) ? "Unavailable" : double.IsFinite(at) ? null :
                CoastStop.Limit(body, epoch) < epoch + NetworkForecast.HorizonSeconds ? "Burn first" : "None in 24 h";
            Display(contact, at, reason);
            StopSearch();
        }

        var stop = clock.Destination;
        if (stop?.Other && ctx.UIRoot.FlightUI.Rendezvous.TargetBody != stop.Other)
        {
            clock.SetTimeScale(1);
            stop = null;
        }
        if (stop != shown)
        {
            shown = stop;
            shownSeconds = -1;
            caption.text = stop == null ? "Warp to" : "Stop warp";
            trigger.image.color = stop == null ? FlightTheme.Shelf : FlightTheme.Active;
        }
        double now = ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
        if (approach != null && (stop != null || !approach.StillValid(ctx) ||
            ctx.UIRoot.FlightUI.Rendezvous.TargetBody != approach.Other ||
            now >= approach.At + CoastStop.ApproachLead)) approach = null;

        var panel = countdown.transform.parent.gameObject;
        bool covered = !visible || open || ctx.Approaches?.Current is { Dismissed: false };
        if (covered || arrivalBody != body || clock.ActiveTimeScale != 1f || Time.unscaledTimeAsDouble >= arrivalUntil)
            arrivalBody = null;
        if (covered)
            UIHelpers.SetActive(panel, false);
        else if (stop != null)
            CountDown(null, stop.At - now);
        else if (body.NextCommand is { } burn && burn.burnTime - now <= CoastStop.BurnLead && now < burn.CompletionTime)
        {
            bool firing = now >= burn.burnTime;
            CountDown(firing ? "Cutoff" : "Ignition", (firing ? burn.CompletionTime : burn.burnTime) - now);
        }
        else if (approach != null)
            CountDown(approach.Kind == StopEvent.Pass ? "Pass" : "Arrival", approach.At + CoastStop.ApproachLead - now);
        else
            UIHelpers.SetActive(panel, arrivalBody != null);
    }

    private void CountDown(string heading, double seconds)
    {
        arrivalBody = null;
        UIHelpers.SetActive(countdown.transform.parent.gameObject, true);
        double left = UIHelpers.BurnCountdown(seconds);
        if (shownSeconds == left && phase == heading) return;
        phase = heading;
        shownSeconds = left;
        string prefix = heading != null ? "T−" : shown.Kind == StopEvent.Upload ? "≤" : "";
        countdown.text = $"{heading ?? Name(shown.Kind)}     <color=#67D5F0>{prefix}{UIHelpers.FormatCountdown(left)}</color>";
    }

    private void OnArrival(CoastStop stop)
    {
        arrivalBody = null;
        if (stop.Receipt is { } packet)
        {
            string result = packet.Result.state == FleetState.Onboard ? "Acknowledged" : $"Upload {packet.Result.state.ToString().ToLowerInvariant()}";
            ctx.Notify($"{result}   /   {packet.Body.name}   /   {packet.Name}");
        }
        else if (stop.Kind == StopEvent.Upload)
            ctx.Notify($"24 h elapsed. {stop.Body.name} is still waiting for the upload.");
        else if (stop.Kind == StopEvent.Contact && ctx.Uplinks.Contact(stop.Body).Site == 0)
            ctx.Notify("Predicted pass reached. No live contact.");
        else if (stop.Kind is StopEvent.Pass or StopEvent.Arrival)
            approach = stop;
        else if (stop.Kind != StopEvent.Ignition)
        {
            // Keep the speed with the countdown. A second jump or alert can
            // supersede it before an ordinary flight notification expires.
            arrivalBody = stop.Body;
            arrivalUntil = Time.unscaledTimeAsDouble + ArrivalDisplaySeconds;
            shownSeconds = -1;
            countdown.text = $"{Name(stop.Kind)}     <color=#67D5F0>1×</color>";
        }
    }

    internal bool Dismiss()
    {
        if (!open) return false;
        open = false;
        StopSearch();
        tracked = null;
        foreach (var choice in choices) choice.stop = null;
        dismiss.gameObject.SetActive(false);
        trigger.image.color = FlightTheme.Shelf;
        ctx.TimeController.EndPlanningHold();
        return true;
    }

    private void StopSearch()
    {
        cancellation?.Cancel();
        cancellation?.Dispose();
        cancellation = null;
        acquisition = null;
    }

    internal void Dispose()
    {
        StopSearch();
        arrivalBody = null;
        if (ctx?.TimeController) ctx.TimeController.Arrived -= OnArrival;
    }
}
