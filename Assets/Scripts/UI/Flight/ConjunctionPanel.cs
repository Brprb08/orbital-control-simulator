using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Alert = ConjunctionMonitor.Alert;
using Pass = ConjunctionSweep.Pass;

internal sealed class ConjunctionPanel
{
    private readonly SimContext ctx;
    private readonly ConjunctionMonitor monitor;
    private readonly TMP_FontAsset font;
    private readonly Action open, close;
    private readonly RectTransform bar, panel;
    private readonly TMP_Text warning, title, subtitle, original, revised, plan, status, radio, conflict;
    private readonly PassPlot before, after;
    private readonly Button inspect, dismiss, send, swap, defer, response;
    private readonly Button directionButton, amountButton, ignitionButton;
    private readonly int[] delays = { 15, 30, 60, 120, 300, 600, 1200 };
    private readonly double[] amounts = { .1, .25, .5, 1, 2, 4, 8, 16, 32, 64 };
    private int direction, amount, delay, target;
    private double remaining;
    private bool flipped, yielding;
    private Alert alert;
    private FleetCommand command;
    private FleetCommand.Review review;
    private GroundUplinks.Ticket otherOrder;
    private float refresh;
    private double Now => ctx.BodyRuntimeCoordinator.SimulationTimeSeconds;
    private NBody Ship => flipped ? alert.B : alert.A;
    private NBody Other => flipped ? alert.A : alert.B;
    internal bool Visible => panel.gameObject.activeSelf;

    internal ConjunctionPanel(SimContext context, ConjunctionMonitor watch, Transform parent, Transform modal,
        TMP_FontAsset font, Action open, Action close)
    {
        ctx = context;
        monitor = watch;
        this.font = font;
        this.open = open;
        this.close = close;
        bar = Box(parent, "Close approach", 0, ctx.IsMission ? -266 : -115, 710, 64, FlightTheme.Surface);
        bar.anchorMin = bar.anchorMax = new Vector2(.5f, 1);
        FlightTheme.Rule(bar, FlightTheme.Amber, height: 3);
        warning = Label(bar, -99, 0, 480, 54, 19, FlightTheme.Ink);
        inspect = Button(bar, "Inspect", 179, 0, 124, Inspect);
        inspect.image.color = FlightTheme.Primary;
        dismiss = Button(bar, "Dismiss", 297, 0, 98, () => { monitor.Dismiss(); refresh = 0; });
        bar.gameObject.SetActive(false);

        panel = Box(modal, "Inspect approach", 0, 0, 920, 636, FlightTheme.Surface);
        panel.gameObject.SetActive(false);
        FlightTheme.Rule(panel, FlightTheme.Amber, height: 4);
        title = Label(panel, -100, 269, 644, 44, 30, FlightTheme.Ink);
        subtitle = Label(panel, 0, 224, 844, 34, 19, FlightTheme.Muted);
        response = Button(panel, "Alert response", 313, 267, 218, () => {
            monitor.PauseOnWarning = !monitor.PauseOnWarning;
            Response();
        });
        PassPlot Card(int x, string heading, out TMP_Text value)
        {
            var rect = Box(panel, heading, x, 111, 414, 162, FlightTheme.Field);
            Label(rect, -101, 55, 174, 34, 16, FlightTheme.Muted).text = heading;
            value = Label(rect, 87, 55, 196, 34, 23, FlightTheme.Ink);
            value.alignment = TextAlignmentOptions.MidlineRight;
            var graph = Box(rect, "Paths", 0, -19, 380, 115).gameObject.AddComponent<PassPlot>();
            graph.raycastTarget = false;
            return graph;
        }
        before = Card(-215, "COAST", out original);
        after = Card(215, "AFTER BURN", out revised);
        plan = Label(panel, -92, 0, 658, 35, 19, FlightTheme.Accent);
        swap = Button(panel, "Swap craft", 342, -6, 160, () => { flipped = !flipped; Change(); });
        Button Selector(int x, string name, Action<int> change)
        {
            Label(panel, x, -44, 264, 27, 16, FlightTheme.Muted).text = name.ToUpperInvariant();
            Caption(Button(panel, "Previous " + name, x - 109, -84, 46, () => change(-1)), "−");
            Caption(Button(panel, "Next " + name, x + 109, -84, 46, () => change(1)), "+");
            return Button(panel, name, x, -84, 166, () => change(1));
        }
        directionButton = Selector(-290, "Direction", n => { direction = (direction + n + 6) % 6; Change(); });
        amountButton = Selector(0, "Delta-v", n => { amount = (amount + n + amounts.Length) % amounts.Length; Change(); });
        ignitionButton = Selector(290, "Ignition", n => { delay = (delay + n + delays.Length) % delays.Length; Change(); });
        radio = Label(panel, 0, -140, 844, 36, 19, FlightTheme.Ink);
        conflict = Label(panel, -110, -188, 624, 44, 18, FlightTheme.Amber);
        defer = Button(panel, "Defer order", 316, -186, 212, () => { yielding = !yielding; Preview(); });
        status = Label(panel, -23, -265, 462, 52, 18, FlightTheme.Muted);
        Button(panel, "Back", -349, -265, 146, Back);
        send = Button(panel, "Send burn", 320, -265, 204, Submit);
        send.image.color = FlightTheme.Primary;
    }

    private static RectTransform Box(Transform parent, string name, float x, float y, float w, float h, Color32? fill = null)
    {
        var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
        rect.SetParent(parent, false);
        FlightPanelStyle.Place(rect, x, y, w, h);
        if (fill.HasValue) rect.gameObject.AddComponent<Image>().color = fill.Value;
        return rect;
    }

    private TMP_Text Label(Transform parent, float x, float y, float w, float h, int size, Color32 color)
    {
        var text = Box(parent, "Label", x, y, w, h).gameObject.AddComponent<TextMeshProUGUI>();
        text.font = font;
        text.fontSize = text.fontSizeMax = size;
        text.fontSizeMin = 14;
        text.enableAutoSizing = true;
        text.alignment = TextAlignmentOptions.MidlineLeft;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.raycastTarget = false;
        text.color = color;
        return text;
    }

    private Button Button(Transform parent, string name, float x, float y, float w, Action clicked)
    {
        var rect = Box(parent, name, x, y, w, 43, FlightTheme.Control);
        var button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = rect.GetComponent<Image>();
        FlightTheme.Feedback(button);
        button.onClick.AddListener(clicked.Invoke);
        var caption = Label(rect, 0, 0, w - 8, 41, 19, FlightTheme.Ink);
        caption.text = name;
        caption.alignment = TextAlignmentOptions.Center;
        return button;
    }

    private static void Caption(Button button, string text) => button.GetComponentInChildren<TMP_Text>(true).text = text;
    private static string Clock(double t) => UIHelpers.FormatCountdown(Math.Max(0, t));
    internal static string Range(double m) => m >= 10000 ? $"{m/1000:N1} km" : $"{m:N0} m";

    internal void Hide() => bar.gameObject.SetActive(false);

    internal void Tick(int requiredMeters, double remainingDeltaV)
    {
        target = requiredMeters;
        remaining = remainingDeltaV;
        if (monitor.Current == null) { Hide(); return; }
        if (alert == monitor.Current && bar.gameObject.activeSelf && Time.unscaledTime < refresh) return;
        refresh = Time.unscaledTime + .15f;
        alert = monitor.Current;
        var node = ctx.ManeuverNodeManager.EditingNode;
        bool editing = node != null && !node.isFinalized && (node.targetBody == alert.A || node.targetBody == alert.B);
        bool small = alert.Dismissed && !editing;
        bar.gameObject.SetActive(true);
        bar.sizeDelta = new Vector2(small ? 168 : 710, 64);
        warning.gameObject.SetActive(!small);
        dismiss.gameObject.SetActive(!small);
        Caption(inspect, small ? "Approach" : "Inspect");
        inspect.GetComponent<RectTransform>().anchoredPosition = new Vector2(small ? 0 : 179, 0);
        inspect.interactable = !ctx.TimeController.IsPlanningHeld && !editing;
        if (small) return;
        string result = alert.Impact ? "Predicted collision" : "Close approach";
        if (monitor.AutoPaused) result += "   •   Paused";
        if (editing)
        {
            var other = node.targetBody == alert.A ? alert.B : alert.A;
            var next = Estimate(node, other);
            result = next.HasValue ? "Draft  " + Range(next.Value.Meters) : "Draft unavailable";
        }
        warning.text = $"<color=#FFC166>{result}</color>     /     {Range(alert.Pass.Meters)} in {Clock(alert.When - Now)}\n{alert.A.name}    /    {alert.B.name}";
    }

    private void Inspect()
    {
        if (alert != monitor.Current || !alert.A || !alert.B || ctx.TimeController.IsPlanningHeld) return;
        open();
        Hide();
        panel.gameObject.SetActive(true);
        flipped = !alert.A.HasUsableThrust || (alert.B.HasUsableThrust && ctx.CameraTracker.CurrentBody == alert.B);
        direction = 0;
        delay = 2;
        amount = 3;
        Response();
        Change();
    }

    private void Response() => Caption(response, monitor.PauseOnWarning ? "On alert    /    Pause" : "On alert    /    1×");

    private void Change()
    {
        yielding = false;
        Preview();
    }

    private Pass? Estimate(ManeuverNode node, NBody other) =>
        node != null && node.predictedBurnEndTime < alert.When
            ? ConjunctionSweep.After(node, other, ctx.BodyService.CentralBody, Now, alert.Until - Now) : null;

    private void Preview()
    {
        command = new FleetCommand { Epoch = Now, Delay = delays[delay], Direction = (BurnType)direction, Amount = amounts[amount] };
        review = command.Preview(ctx, Ship);
        var next = Estimate(review.Node, Other);
        title.text = $"<color=#67D5F0>{Ship.name}</color>    /    <color=#FFC166>{Other.name}</color>";
        subtitle.text = $"Closest in {Clock(alert.When - Now)}     /     {alert.Pass.Speed:N1} m/s relative     /     Forecast ends in {Clock(alert.Until - Now)}";
        original.text = Range(alert.Pass.Meters);
        revised.text = next.HasValue ? Range(next.Value.Meters) : "Unavailable";
        bool clear = next.HasValue && (target > 0 ? next.Value.Meters >= target :
            next.Value.Meters > ConjunctionSweep.WarningMeters);
        revised.color = clear ? FlightTheme.Accent : FlightTheme.Coral;
        before.Show(alert.Pass, flipped);
        after.Show(next, false);
        string requirement = target > 0 ? $"Minimum {target:N0} m    /    {remaining:0.##} m/s left" : $"Warning within {ConjunctionSweep.WarningMeters:N0} m";
        plan.text = $"Burn on {Ship.name}    /    {requirement}";
        swap.gameObject.SetActive(Other.HasUsableThrust);
        Caption(directionButton, command.Direction.ToDisplayName());
        Caption(amountButton, $"{command.Amount:0.##} m/s");
        Caption(ignitionButton, $"+{command.Delay} s");
        bool ready = next.HasValue && review.Error == null;
        radio.text = next.HasValue
            ? $"New closest pass in {Clock(next.Value.Seconds)}     /     {next.Value.Speed:N1} m/s relative     /     {review.Fuel:F2} kg propellant"
            : "";
        conflict.text = "Markers show both positions at closest approach. Each view is scaled to fit.";
        otherOrder = null;
        if (ctx.GroundControl && review.Error == null)
        {
            var route = new GroundUplinks.Coordination(ctx.Uplinks, new[] { Ship }, command.Delay, Ship);
            while (route.Step()) { }
            otherOrder = ctx.Uplinks.CanDefer(route.Competing) ? route.Competing : null;
            string window = route.ContactStart < 0 ? "No contact" : $"Contact +{route.ContactStart:0.#} s" +
                (route.ContactEnd < 0 ? "" : $" to +{route.ContactEnd:0.#} s");
            if (otherOrder != null && yielding)
            {
                route = new GroundUplinks.Coordination(ctx.Uplinks, new[] { Ship }, command.Delay, Ship, otherOrder, command.Delay);
                while (route.Step()) { }
            }
            bool received = route.Receipts.TryGetValue(Ship, out double eta);
            string receipt = received ? $"ACK +{eta:0.#} s" : "<color=#FF978D>No ACK</color>";
            radio.text = $"{window}     /     6 s upload     /     {receipt}     /     Ignition +{command.Delay} s";
            ready &= received;
            conflict.text = otherOrder == null ? "A full upload and acknowledgement must arrive before ignition." :
                $"{otherOrder.Body.name}    /    {otherOrder.Data.burns[0].deltaVMps:0.##} m/s {otherOrder.Name}    /    " +
                (yielding ? $"Held until +{Math.Min(command.Delay, otherOrder.Data.deadline - Now):0.#} s" :
                $"Due +{otherOrder.Data.deadline - Now:0.#} s");
            if (yielding && otherOrder != null && otherOrder.Data.deadline <= Now + command.Delay)
                conflict.text += "   •   Will expire";
        }
        defer.gameObject.SetActive(otherOrder != null);
        Caption(defer, yielding ? "Keep original order" : "Defer order");
        bool overBudget = command.Amount > remaining + .0001;
        send.interactable = ready && !overBudget;
        Caption(send, monitor.AutoPaused ? "Send & resume" : ctx.GroundControl ? "Queue upload" : "Schedule burn");
        status.text = review.Error ?? (!next.HasValue ? "Burn must finish before the pass."
            : overBudget ? "Over budget. Reduce delta-v or change direction."
            : !ready ? "No delivery before ignition." : clear ? "Preview only. Confirm to send."
            : target > 0 ? "The new pass is below your minimum." : "The new pass is still within warning range.");
    }

    internal void Back()
    {
        close();
        panel.gameObject.SetActive(false);
    }

    private void Submit()
    {
        if (!send.interactable || (yielding && !ctx.Uplinks.CanDefer(otherOrder)) || !command.Apply(ctx, review))
        {
            status.text = "Plan changed. Check the burn again.";
            return;
        }
        if (yielding) ctx.Uplinks.Defer(otherOrder, Now + command.Delay);
        monitor.Dismiss();
        Back();
        if (monitor.AutoPaused && ctx.TimeController.Paused && monitor.Current?.Dismissed != false)
            ctx.TimeController.TogglePause();
    }
}
