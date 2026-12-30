using System;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

// The designer and the flight report use the same ground track, hour picker and
// contact inspector. Only the designer ever runs a forecast.
internal sealed class CoveragePlanner
{
    private readonly GameObject sheet;
    private readonly RectTransform root;
    private readonly TMP_FontAsset font;
    private readonly double mu;
    private readonly float radius;
    private readonly GroundTrackPlot plot;
    private readonly RectTransform map, orbits;
    private readonly ConstellationPreview preview;
    private readonly Button changeView;
    private readonly TMP_Text phaseNote;
    private System.Collections.Generic.List<int> phases;
    private readonly TMP_Text heading, subtitle, status, readout, hourLabel, advice, count, caption, legend;
    private readonly TMP_Text[] values = new TMP_Text[5];
    private readonly Button[] down = new Button[5], up = new Button[5], hours = new Button[CoverageSurvey.Hours];
    private readonly Button run, back, worst, missing, previous, next;
    private readonly int[] inputs = new int[5];
    private CancellationTokenSource cancellation;
    private Task<CoverageSurvey> forecast;
    private CoverageSurvey score;
    private MissionDefinition mission;
    private Action returnTo, redesign;
    private float due;
    private int hour, selected;
    private bool reviewing, inspectingContact;
    private const string Good = "#77E6AE", Warning = "#FF997D";
    internal bool Visible => root.gameObject.activeSelf;
    internal MissionRules Rules { get; private set; }

    internal CoveragePlanner(GameObject sheet, TMP_FontAsset font, NBody earth,
        Action<MissionRules> launch, Action browse)
    {
        this.sheet = sheet;
        this.font = font;
        mu = PhysicsConstants.GDouble * earth.TotalMassKilograms;
        radius = earth.radius;
        root = Box(sheet.transform.parent, "Coverage planner", 0, 0, 1260, 760);
        root.gameObject.SetActive(false);
        root.gameObject.AddComponent<Image>().color = FlightTheme.Surface;
        Box(root, "Design", -424, 0, 412, 760).gameObject.AddComponent<Image>().color = FlightTheme.Field;
        FlightTheme.Rule(root, FlightTheme.Accent, height: 4);
        heading = Label("", -425, 322, 346, 40, 30, FlightTheme.Ink, true);
        subtitle = Label("", -425, 281, 346, 30, 19, FlightTheme.Accent);
        count = Label("", -425, 225, 346, 32, 22, FlightTheme.Ink, true);
        string[] captions = { "Planes", "Per plane", "Altitude", "Inclination", "Phase" };
        for (int i = 0; i < captions.Length; i++)
        {
            int row = i, y = 171 - i * 53;
            Label(captions[i], -525, y, 146, 36, 21, FlightTheme.Muted);
            values[i] = Label("", -350, y, 112, 38, 21, FlightTheme.Ink, true);
            values[i].alignment = TextAlignmentOptions.Center;
            down[i] = Control("Less " + captions[i], "−", -428, y, 40, 40, () => Adjust(row, -1));
            up[i] = Control("More " + captions[i], "+", -272, y, 40, 40, () => Adjust(row, 1));
        }
        phaseNote = Label("", -425, -81, 346, 24, 16, FlightTheme.Amber);
        status = Label("", -425, -139, 346, 74, 20, FlightTheme.Ink, true);
        advice = Label("", -425, -234, 346, 100, 19, FlightTheme.Muted);
        advice.textWrappingMode = TextWrappingModes.Normal;
        caption = Label("", 81, 333, 552, 36, 24, FlightTheme.Ink, true);
        changeView = Control("Change view", "Coverage map", 502, 333, 198, 40, () =>
        {
            if (orbits.gameObject.activeSelf) SelectHour(hour);
            else ShowOrbits();
        });
        hourLabel = Label("", 80, 282, 550, 38, 21, FlightTheme.Accent);
        worst = Control("Worst hour", "Worst hour", 516, 282, 170, 39, () => SelectHour(score.WorstHour));

        orbits = Box(root, "Fleet at launch", 204, 46, 800, 400);
        orbits.gameObject.AddComponent<Image>().color = FlightTheme.Canvas;
        preview = ConstellationPreview.Create(orbits, earth);
        preview.Picked = SelectMember;
        map = Box(root, "North Atlantic survey", 204, 46, 800, 400);
        var texture = map.gameObject.AddComponent<RawImage>();
        if (earth.TryGetComponent<MeshRenderer>(out var renderer)) texture.texture = renderer.sharedMaterial.mainTexture;
        texture.color = new Color(.72f, .84f, .94f);
        map.gameObject.AddComponent<RectMask2D>();
        var frame = Box(map, "Ground track", 0, 0, 1536, 768);
        frame.localScale = Vector3.one * (800f / 1536);
        plot = frame.gameObject.AddComponent<GroundTrackPlot>();
        plot.Picked = (index, _) => { if (index >= 0 && score != null) SelectMember(index); };
        plot.Coverage = 1;
        legend = Label("", 204, -179, 800, 30, 18, FlightTheme.Muted);
        for (int i = 0; i < hours.Length; i++)
        {
            int h = i;
            hours[i] = Control("Hour " + i, $"{i:00}", -179 + 33.3f * i, -222, 31, 39, () => SelectHour(h));
        }
        previous = Control("Previous member", "‹", -175, -276, 42, 40, () => SelectMember(selected - 1));
        next = Control("Next member", "›", -126, -276, 42, 40, () => SelectMember(selected + 1));
        readout = Label("", 165, -276, 506, 38, 19, FlightTheme.Ink);
        missing = Control("Find missed", "Find missed", 516, -276, 170, 40, InspectPasses);
        back = Control("Back", "Back", -425, -333, 346, 50, Back);
        Label($"{FillTheGaps.Beam}° beam    /    {FillTheGaps.Elevation}° minimum elevation",
            12, -333, 416, 36, 18, FlightTheme.Muted);
        run = Control("Run survey", "Run 24 hours", 483, -333, 240, 50,
            () => { if (reviewing) redesign(); else launch(Rules); });
        run.image.color = FlightTheme.Primary;
        browseMissions = browse;
    }

    private readonly Action browseMissions;
    internal void Back() => returnTo();

    private void Show(MissionDefinition definition, MissionRules rules, bool report)
    {
        CancelForecast();
        sheet.SetActive(false);
        root.gameObject.SetActive(true);
        root.SetAsLastSibling();
        mission = definition;
        reviewing = report;
        Rules = rules;
        var layout = rules.Constellation.Value;
        inputs[0] = layout.Planes;
        inputs[1] = layout.SatellitesPerPlane;
        inputs[2] = FillTheGaps.Altitude(layout);
        inputs[3] = (int)layout.InclinationDeg;
        inputs[4] = layout.WalkerPhase;
        phases = FillTheGaps.SafePhases(inputs[0], inputs[1], inputs[2], inputs[3]);
        selected = 0;
        changeView.gameObject.SetActive(!report);
        orbits.gameObject.SetActive(!report);
        map.gameObject.SetActive(report);
        subtitle.text = $"{mission.Level}    /    Target {mission.Target}% every hour";
        run.GetComponentInChildren<TMP_Text>().text = report ? "Redesign" : "Run 24 h at 2,500×";
        back.GetComponentInChildren<TMP_Text>().text = report ? "Missions" : "Back";
        for (int i = 0; i < inputs.Length; i++)
        {
            down[i].gameObject.SetActive(!report);
            up[i].gameObject.SetActive(!report);
        }
        ShowValues();
        UIHelpers.ClearSelection();
    }

    internal void Design(MissionDefinition definition, MissionRules rules, Action goBack)
    {
        Show(definition, rules, false);
        returnTo = goBack;
        heading.text = mission.Title;
        QueueForecast();
    }

    internal void Report(MissionFlight flight, Action retry)
    {
        Show(flight.Mission, flight.Mission.Rules, true);
        returnTo = browseMissions;
        redesign = retry;
        heading.text = flight.Complete ? $"<color={Good}>Mission complete</color>" : $"<color={Warning}>{flight.Failure}</color>";
        caption.text = "NORTH ATLANTIC     /     Flight report";
        Present(flight.Coverage);
        if (flight.Coverage.FinishedHours < CoverageSurvey.Hours)
            advice.text = "The fleet lost a spacecraft. Try a different phase to separate crossings. Only flown hours are shown.";
    }

    internal void Hide()
    {
        if (!Visible) return;
        CancelForecast();
        root.gameObject.SetActive(false);
        sheet.SetActive(true);
        UIHelpers.ClearSelection();
    }

    private int Minimum(int i) => i switch { 0 or 1 => 1, 2 => FillTheGaps.MinAltitude, _ => 0 };
    private int Maximum(int i) => i switch
    {
        0 => mission.Rules.SatelliteLimit, 1 => mission.Rules.SatelliteLimit / inputs[0],
        2 => FillTheGaps.MaxAltitude, 3 => 90, _ => inputs[0] - 1
    };

    private void Adjust(int i, int direction)
    {
        if (reviewing) return;
        int phase = inputs[4];
        if (i == 4)
        {
            int index = phases.IndexOf(phase) + direction;
            if (index < 0 || index >= phases.Count) return;
            inputs[4] = phases[index];
        }
        else
        {
            int step = i == 2 ? 50 : i == 3 ? 5 : 1;
            inputs[i] = Mathf.Clamp(inputs[i] + step * direction, Minimum(i), Maximum(i));
            inputs[1] = Math.Min(inputs[1], Maximum(1));
            phases = FillTheGaps.SafePhases(inputs[0], inputs[1], inputs[2], inputs[3]);
            int closest = phases.Count == 0 ? Mathf.Min(phase, Maximum(4)) : phases[0];
            foreach (int p in phases)
                if (Math.Abs(p - phase) < Math.Abs(closest - phase)) closest = p;
            inputs[4] = closest;
        }
        Rules = FillTheGaps.Rules(inputs[0], inputs[1], inputs[2], inputs[3], inputs[4],
            mission.Task == MissionDefinition.Objective.DeadAir, mission.Level);
        ShowValues();
        QueueForecast();
    }

    private void ShowValues()
    {
        phaseNote.text = reviewing || phases.Count == inputs[0] ? "" : phases.Count == 0
            ? "All phases overlap at launch." : "Skipping phases that overlap at launch.";
        count.text = $"{inputs[0] * inputs[1]} / {mission.Rules.SatelliteLimit} satellites";
        for (int i = 0; i < inputs.Length; i++)
        {
            values[i].text = inputs[i] + (i == 2 ? " km" : i == 3 ? "°" : "");
            down[i].interactable = i == 4 ? phases.Count > 0 && inputs[i] > phases[0] : inputs[i] > Minimum(i);
            up[i].interactable = i == 4 ? phases.Count > 0 && inputs[i] < phases[^1] : inputs[i] < Maximum(i);
        }
    }

    internal void CancelForecast()
    {
        cancellation?.Cancel();
        cancellation?.Dispose();
        cancellation = null;
        forecast = null;
        due = -1;
    }

    private void QueueForecast()
    {
        CancelForecast();
        due = Time.unscaledTime + .14f;
        score = null;
        plot.enabled = false;
        worst.interactable = missing.interactable = changeView.interactable = run.interactable = false;
        foreach (var b in hours) { b.interactable = false; b.image.color = FlightTheme.Control; }
        status.text = "Estimating passes…";
        advice.text = "Phase staggers neighboring planes. The number per plane adjusts to fit the satellite limit.";
        var layout = Rules.Constellation.Value;
        var members = ConstellationGenerator.Generate(layout, mu * Math.Pow(SimulationUnits.MetersPerUnit, 3),
            SimulationUnits.MetersPerUnit, mission.Rules.SatelliteLimit);
        var network = new GroundStations(null, false);
        Rules.InitializeNetwork(network);
        var sites = new Vector3[network.Count];
        for (int i = 0; i < sites.Length; i++) sites[i] = network.Direction(i);
        var rotation = Quaternion.AngleAxis((float)(180 - SimulationSky.Greenwich(Rules.StartUtc)), Vector3.up);
        preview.Show(new PlacementSpawnBuilder.ConstellationSpawnData(layout, members), rotation, sites);
        previous.interactable = next.interactable = preview.Count > 1;
        selected = Math.Min(selected, preview.Count - 1);
        ShowOrbits();
        if (phases.Count == 0)
        {
            due = -1;
            Invalid("Satellites would start on top of each other in every phase. Change inclination or the number of planes or satellites.");
        }
    }

    private void ShowOrbits()
    {
        inspectingContact = false;
        if (score != null) ColorHours(false);
        orbits.gameObject.SetActive(true);
        map.gameObject.SetActive(false);
        caption.text = "FLEET AT LAUNCH";
        changeView.GetComponentInChildren<TMP_Text>().text = "Coverage map";
        hourLabel.text = "Drag to rotate    /    Click a satellite to highlight its plane";
        legend.text = "<color=#FFC166>Selected</color>    /    Hollow markers are behind Earth    /    <color=#77E6AE>+ Ground stations</color>    /    Pick an hour below";
        SelectMember(selected);
    }

    internal void Tick()
    {
        if (reviewing) return;
        if (due >= 0 && Time.unscaledTime >= due)
        {
            due = -1;
            try
            {
                var network = new GroundStations(null, false);
                Rules.InitializeNetwork(network);
                var survey = new CoverageSurvey(Rules, network, radius);
                var paths = FillTheGaps.PreviewPaths(Rules, mu * Math.Pow(SimulationUnits.MetersPerUnit, 3));
                cancellation = new CancellationTokenSource();
                var token = cancellation.Token;
                forecast = Task.Run(() => FillTheGaps.Forecast(survey, paths, mu, token), token);
            }
            catch (ArgumentException e) { Invalid(e.Message); }
        }
        if (forecast == null || !forecast.IsCompleted) return;
        if (forecast.IsFaulted) Invalid(forecast.Exception.GetBaseException().Message);
        else if (!forecast.IsCanceled) Present(forecast.Result);
        CancelForecast();
    }

    private void Invalid(string message)
    {
        status.text = $"<color={Warning}>Check the layout</color>";
        advice.text = message;
    }

    private void Present(CoverageSurvey result)
    {
        score = result;
        plot.enabled = true;
        plot.Sites.Clear();
        foreach (var station in score.Stations) plot.Sites.Add(station.Normal.ToVector3());
        if (reviewing) selected = Math.Max(0, score.FirstMiss);
        bool enough = score.Percent(score.WorstHour) >= mission.Target, reached = score.Reached == score.Total;
        status.text = $"Worst hour<pos=72%><color={(enough ? Good : Warning)}>{score.Percent(score.WorstHour):F1}%</color>\n" +
            $"{(score.ContactStart > 0 ? "After outage" : "Contact by 90 min")}<pos=72%><color={(reached ? Good : Warning)}>{score.Reached}/{score.Total}</color>";
        advice.text = !reached ? "Check the selected track. Try more inclination to reach the northern stations or change phase to shift the first pass."
            : !enough ? "Orange cells were missed. Try more planes to spread the passes or raise the orbit to widen the footprint."
            : reviewing ? "Every hour met the target and every satellite found a station. Can you do it with fewer satellites?"
            : "The estimate meets both goals. Run the day at 2,500× to check the actual flight.";
        worst.interactable = changeView.interactable = run.interactable = true;
        previous.interactable = next.interactable = score.Total > 1;
        missing.interactable = true;
        missing.GetComponentInChildren<TMP_Text>().text = reached ? "First passes" : "Find missed";
        hour = score.WorstHour;
        if (reviewing) SelectHour(hour);
        else { ColorHours(false); SelectMember(selected); }
    }

    private void InspectPasses()
    {
        if (score.FirstMiss >= 0)
        {
            int first = inspectingContact ? (selected + 1) % score.Total : score.FirstMiss;
            while (score.ContactTime(first) >= 0) first = (first + 1) % score.Total;
            selected = first;
        }
        SelectHour(score.ContactStart / CoverageSurvey.Hour, true);
    }

    internal static string Interval(int h) => $"{h:00}:00–{h + 1:00}:00";

    private void ColorHours(bool highlight)
    {
        for (int i = 0; i < hours.Length; i++)
        {
            var b = hours[i];
            b.interactable = i < score.FinishedHours || i == score.CurrentHour;
            b.image.color = highlight && i == hour ? FlightTheme.Primary : score.Percent(i) >= mission.Target
                ? new Color32(24, 76, 70, 255) : FlightTheme.Danger;
        }
    }

    private void SelectHour(int h, bool passes = false)
    {
        if (score == null) return;
        orbits.gameObject.SetActive(false);
        map.gameObject.SetActive(true);
        if (!reviewing) caption.text = "NORTH ATLANTIC     /     Coast estimate";
        changeView.GetComponentInChildren<TMP_Text>(true).text = "Launch orbits";
        hour = h;
        inspectingContact = passes;
        plot.Survey = passes ? null : score;
        ColorHours(!passes);
        bool outage = score.ContactStart > 0;
        hourLabel.text = passes ? (outage ? "01:00–02:30" : "00:00–01:30") + "     /     Ground contact" :
            $"{Interval(hour)}     /     {score.Percent(hour):F1}% visited";
        legend.text = outage ? (passes ? "Cyan track    /    Fairbanks and Tromsø only    /    Yakutsk offline" :
            "<color=#77E6AE>Visited</color>     <color=#FF997D>Missed</color>     /     Yakutsk goes dark at 01:00") :
            passes ? "Cyan track    /    First 90 minutes     •     +  Fairbanks, Tromsø, Yakutsk" :
            "<color=#77E6AE>Visited</color>     <color=#FF997D>Missed</color>     /     +  Fairbanks, Tromsø, Yakutsk     /     Select an hour below";
        SelectMember(selected);
    }

    private void SelectMember(int index)
    {
        int total = inputs[0] * inputs[1], slots = inputs[1];
        selected = (index + total) % total;
        string name = $"Atlas P{selected / slots + 1:00}-{selected % slots + 1:00}";
        if (orbits.gameObject.activeSelf) preview.Select(selected);
        if (score == null) { readout.text = name; return; }
        int t = score.ContactTime(selected);
        int station = score.FirstStation(selected);
        string contact = t < 0 ? $"<color={Warning}>No contact in window</color>" :
            $"{score.StationNames[station]} at +{t / 60}m {t % 60:00}s";
        readout.text = $"{name}    /    {contact}";
        if (orbits.gameObject.activeSelf) return;
        plot.ResetPositions(score.Stations[0].Rule.Mask, radius);
        for (int i = 0; i < score.Total; i++) plot.AddPosition(score.Track(hour, 0, i).ToVector3());
        plot.Selected = selected;
        plot.ActiveSite = inspectingContact ? station : -1;
        plot.SurveyHour = hour;
        plot.Track.Clear();
        int points = inspectingContact ? CoverageSurvey.ContactDeadline / 60 + 1 : CoverageSurvey.TrackPoints;
        for (int i = 0; i < points; i++)
        {
            var p = score.Track(hour + i / CoverageSurvey.TrackPoints, i % CoverageSurvey.TrackPoints, selected);
            if (Unity.Mathematics.math.lengthsq(p) == 0) break;
            plot.Track.Add(GroundTrackPlot.ProjectSatellite(p.ToVector3()));
        }
        plot.SetVerticesDirty();
    }

    private static RectTransform Box(Transform parent, string name, float x, float y, float w, float h)
    {
        var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
        rect.SetParent(parent, false);
        FlightPanelStyle.Place(rect, x, y, w, h);
        return rect;
    }

    private TMP_Text Label(string text, float x, float y, float w, float h, float size, Color32 color,
        bool bold = false, Transform parent = null)
    {
        var label = Box(parent ? parent : root, "Label", x, y, w, h).gameObject.AddComponent<TextMeshProUGUI>();
        label.font = font;
        label.alignment = TextAlignmentOptions.MidlineLeft;
        label.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
        label.fontSize = size;
        label.enableAutoSizing = true;
        label.fontSizeMax = size;
        label.fontSizeMin = 14;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.raycastTarget = false;
        label.color = color;
        label.text = text;
        return label;
    }

    private Button Control(string name, string caption, float x, float y, float w, float h, Action action)
    {
        var rect = Box(root, name, x, y, w, h);
        var image = rect.gameObject.AddComponent<Image>();
        image.color = FlightTheme.Control;
        var button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        FlightTheme.Feedback(button);
        button.onClick.AddListener(action.Invoke);
        Label(caption, 0, 0, w - 6, h, w < 38 ? 16 : 20, FlightTheme.Ink, false, rect).alignment = TextAlignmentOptions.Center;
        return button;
    }
}
