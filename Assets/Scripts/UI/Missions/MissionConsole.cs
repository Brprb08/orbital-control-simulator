using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Objective = MissionDefinition.Objective;
using Difficulty = MissionDefinition.Difficulty;

/// <summary>Mission browser, flight strip and pause/report dialog on the scene Canvas.</summary>
public sealed class MissionConsole : MonoBehaviour
{
    [Header("HUD")]
    public Button missions, fold, hint, menu;
    public GameObject tracker, expanded;
    public TMP_Text headline, live, notice;
    public Image progress;
    [Header("Mission sheet")]
    public GameObject modal, levels;
    public MissionDiagram diagram;
    public TMP_Text flightBand;
    public Button[] difficulty;
    public Button primary, secondary, tertiary;
    public TMP_Text section, title, summary, stats, detailTitle, detail, history, footer;
    private SimContext ctx;
    private SatelliteSpawner spawner;
    private MissionDefinition definition = new(Difficulty.Easy);
    private MissionFlight flight;
    private ProceduralLineRenderer ring, innerRing;
    private Vector3 ringNormal;
    private readonly Vector3[] circle = new Vector3[257];
    private float refreshAt, hideNotice;
    private int hintStep;
    private bool transitioning, cameraEnabled, freeEnabled;
    private bool bestDeltaV;
    private Button previous, group;
    private int groupIndex;
    private static readonly string[] Groups = { "All missions", "Orbital Basics", "Multi-burn Maneuvers", "Orbital Navigation", "Rendezvous Basics" };

    private void Navigate(int direction)
    {
        int index = (int)definition.Task;
        do
        {
            index = (index + direction + MissionDefinition.Count) % MissionDefinition.Count;
        } while (groupIndex != 0 && GroupOf((Objective)index) != groupIndex);
        Brief(definition.Level, (Objective)index);
    }

    private static int GroupOf(Objective task) => task switch
    {
        Objective.Descend or Objective.Reshape or Objective.Widen or Objective.Climb or Objective.Transfer => 2,
        Objective.TimedOrbit or Objective.Realign or Objective.Switchback => 3,
        Objective.Phase or Objective.Pursuit or Objective.DropIn or Objective.Crossing => 4,
        _ => 1
    };

    private const string Good = "#77E6AE", Warning = "#FF916E";
    private string RecordKey => $"Missions.{definition.Task}.{definition.Level}.";

    internal void Initialize(SimContext context, SatelliteSpawner satelliteSpawner)
    {
        ctx = context;
        spawner = satelliteSpawner;
        if (ctx.IsMission) MissionSession.Bind(this);
        headline.textWrappingMode = TextWrappingModes.NoWrap;
        headline.fontSizeMin = 12;
        headline.fontSizeMax = headline.fontSize;
        headline.enableAutoSizing = true;

        previous = Instantiate(tertiary, tertiary.transform.parent);
        previous.name = "Previous mission";
        previous.GetComponentInChildren<TMP_Text>(true).text = "Previous";
        previous.GetComponentInChildren<TMP_Text>(true).fontSize = 17;
        previous.onClick.AddListener(() => Navigate(-1));
        group = Instantiate(tertiary, tertiary.transform.parent);
        group.name = "Mission group";
        var rect = (RectTransform)group.transform;
        rect.anchoredPosition = new Vector2(257, 262);
        rect.sizeDelta = new Vector2(280, 36);
        var label = group.GetComponentInChildren<TMP_Text>(true);
        label.rectTransform.sizeDelta = rect.sizeDelta - new Vector2(20, 0);
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.fontSizeMin = 12;
        label.fontSizeMax = 15;
        label.enableAutoSizing = true;
        group.onClick.AddListener(() =>
        {
            groupIndex = (groupIndex + 1) % Groups.Length;
            if (groupIndex == 0 || GroupOf(definition.Task) == groupIndex) Brief(definition.Level);
            else Navigate(1);
        });
        previous.gameObject.SetActive(false);
        group.gameObject.SetActive(false);
        missions.onClick.AddListener(Browse);
        fold.onClick.AddListener(() =>
        {
            expanded.SetActive(!expanded.activeSelf);
            fold.GetComponentInChildren<TMP_Text>().text = expanded.activeSelf ? "−" : "+";
        });
        menu.onClick.AddListener(() => { if (ctx.IsMissionReview) Report(); else FlightMenu(false); });
        hint.onClick.AddListener(() => { if (ctx.IsMissionReview) Leave(false); else FlightMenu(true); });
        for (int i = 0; i < difficulty.Length; i++)
        {
            var level = (Difficulty)i;
            difficulty[i].onClick.AddListener(() => Brief(level));
        }
        missions.gameObject.SetActive(!ctx.IsMission);
    }

    private void Browse()
    {
        if (ctx.PendingVelocityPlacementController.IsManualVelocityPlacementActive)
            Notify("Finish placement with Set Velocity.");
        else if (ctx.BodyRuntimeCoordinator.IsTrackedSpacecraftThrusting)
            Notify("Wait for thrust to stop first.");
        else if (ctx.TimeController.IsPlanningHeld)
            Notify("Finish or cancel planning first.");
        else if (ctx.UIRoot.FlightUI.Rendezvous.IsModeActive)
            Notify("Close Rendezvous at the bottom left first.");
        else
        {
            Open();
            Brief(definition.Level);
        }
    }

    private void Brief(Difficulty level, Objective? task = null)
    {
        definition = new MissionDefinition(level, task ?? definition.Task);
        diagram.Show(definition);
        flightBand.text = "";
        levels.SetActive(true);
        for (int i = 0; i < difficulty.Length; i++)
        {
            difficulty[i].interactable = i != (int)level;
            difficulty[i].GetComponentInChildren<TMP_Text>().text = ((Difficulty)i).ToString() +
                (PlayerPrefs.HasKey($"Missions.{definition.Task}.{(Difficulty)i}.dv") ? "  •" : "");
        }
        section.text = $"MISSION {definition.Number:00}     /     {Groups[GroupOf(definition.Task)].ToUpperInvariant()}";
        group.GetComponentInChildren<TMP_Text>(true).text = "Filter: " + Groups[groupIndex];
        title.text = definition.Title;
        summary.text = definition.ObjectiveText();
        string fuel = definition.Finite ? $"{definition.Fuel} kg   /   {definition.Budget:F0} m/s" : "Unlimited";
        string constraint = definition.IsRendezvous
            ? $"GAP   {Math.Abs(definition.PhaseDegrees):0.##}° {(definition.PhaseDegrees > 0 ? "ahead" : "behind")}"
            : definition.HasPlaneGoal ? $"TILT   {definition.InitialTilt}° → {definition.TargetTilt}°"
            : $"TARGET   ±{definition.Tolerance} {definition.Unit}";
        stats.text = $"INITIAL ORBIT (EQ. REF.)   <color=#FFFFFF>{definition.Perigee} × {definition.Apogee} km</color>     FUEL   <color=#FFFFFF>{fuel}</color>     <color=#FFFFFF>{constraint}</color>";
        detailTitle.text = "FLIGHT BRIEF";
        detail.text = definition.Briefing();
        history.text = Records();
        footer.text = "Sandbox paused   /   Your spacecraft and plans will be here when you return.";
        Actions("Start mission", Launch, flight == null ? "Back to sandbox" : "Back to report",
            () => { if (flight == null) Close(); else Report(); },
            "Next", () => Navigate(1));
    }

    private void Launch()
    {
        if (transitioning) return;
        if (gameObject.scene.buildIndex < 0) { footer.text = "Add the simulation scene to Build Settings to start missions."; return; }
        transitioning = true;
        if (flight == null) MissionSession.Start(this, definition);
        else MissionSession.Leave(definition);
    }

    internal void Begin(MissionDefinition mission)
    {
        definition = mission;
        levels.SetActive(false);
        diagram.Show(mission);
        ctx.TutorialController.SkipTutorial();
        flight = new MissionFlight(ctx, spawner, mission);
        ctx.BodyRuntimeCoordinator.SimulationAdvanced += SampleFlight;
        ctx.UIRoot.RefreshAllUi();
        tracker.SetActive(true);
        if (mission.AltitudeGoal) ring = CreateRing(mission.Target, mission.Elliptical ? MissionGuidance.OuterColor : MissionGuidance.SingleColor);
        if (mission.Elliptical) innerRing = CreateRing(mission.LowTarget, MissionGuidance.InnerColor);
        Notify("Sandbox suspended   /   Mission started");
        RefreshFlight();
    }

    private ProceduralLineRenderer CreateRing(int altitude, string color)
    {
        var line = new GameObject($"Target • {altitude} km").AddComponent<ProceduralLineRenderer>();
        line.detailCamera = ctx.CameraMovement.MainCamera;
        line.defaultAlpha = .95f;
        line.SetLineColor(color);
        line.SetScreenSpaceLineWidth(1.5f);
        line.EnableDashedRing();
        // Draw the dashes over the path. Its solid color remains visible through the gaps.
        line.GetComponent<MeshRenderer>().sortingOrder = 1;
        return line;
    }

    private void OnDestroy()
    {
        flight?.Disconnect();
        if (flight != null && ctx.BodyRuntimeCoordinator)
            ctx.BodyRuntimeCoordinator.SimulationAdvanced -= SampleFlight;
    }

    private void SampleFlight()
    {
        flight.Sample();
        if (!flight.Ended) return;

        // Freeze the score on this physics tick, before warp can advance another queued burn.
        ctx.BodyRuntimeCoordinator.SimulationAdvanced -= SampleFlight;
        flight.Disconnect();
        ctx.IsMissionReview = true;
        ctx.ThrustController.StopManualThrustAndEffects();
        ctx.ManeuverNodeManager.ClearNode();
        ctx.TimeController.SetTimeScale(1);
        ctx.UIRoot.RefreshAllUi();
        if (flight.Complete)
        {
            bestDeltaV = SaveBest("dv", flight.DeltaV);
            SaveBest("time", flight.Time);
            SaveBest("error", flight.Error);
            PlayerPrefs.Save();
        }

        expanded.SetActive(true);
        fold.GetComponentInChildren<TMP_Text>().text = "−";
        hint.GetComponentInChildren<TMP_Text>().text = "Exit mission";
        menu.GetComponentInChildren<TMP_Text>().text = "Flight report";
        string result = flight.Complete ? $"<color={Good}>Mission complete</color>" : $"<color={Warning}>{flight.Failure}</color>";
        headline.text = flight.Hold != null ? $"{result}    /    {flight.Hold.RangeKm:F2} km • {flight.Hold.Speed:F1} m/s"
            : definition.AltitudeGoal ? $"{result}    /    {flight.Perigee:F1} × {flight.Apogee:F1} km"
            : $"{result}    /    {MetricText(flight.Metric)}";
        live.text = $"Orbit review    /    Thrust locked    /    {flight.DeltaV:F1} m/s used";
        progress.fillAmount = Progress();
        progress.color = flight.Complete ? new Color(.5f, 1, .7f) : new Color(1, .56f, .42f);
        Notify("Orbit review: use the camera or change time warp.");
    }

    private void LateUpdate()
    {
        if (ctx == null || transitioning) return;
        if (notice.gameObject.activeSelf && Time.unscaledTime >= hideNotice) notice.gameObject.SetActive(false);
        if (flight == null || modal.activeSelf) return;
        if (flight.Ended)
        {
            if (!flight.Ship) Report();
            return;
        }
        if (Time.unscaledTime < refreshAt) return;
        refreshAt = Time.unscaledTime + .1f;
        RefreshFlight();
    }

    private string MetricText(double value) => definition.Measure switch
    {
        MissionDefinition.Measurement.Inclination => $"Inclination {value:F2}°",
        MissionDefinition.Measurement.Eccentricity => $"Eccentricity {value:F4}",
        _ => $"Period {value:F1} s"
    };

    private string FlightHeadline()
    {
        string prefix = $"<color=#63E1E7>{definition.Number:00}</color>";
        if (flight.Hold is { } hold)
        {
            string range = hold.RangeKm <= definition.Tolerance ? Good : "#FFFFFF";
            string speed = hold.Speed <= definition.SpeedLimit ? Good : "#FFFFFF";
            return $"{prefix}   Relay   <color={range}>{hold.RangeKm:F2} / {definition.Tolerance} km</color>" +
                $"    <color={speed}>{hold.Speed:F1} / {definition.SpeedLimit} m/s</color>";
        }
        if (!flight.Bound) return $"{prefix}   {definition.Title}    Unbound";
        if (!definition.AltitudeGoal)
            return $"{prefix}   {MetricText(flight.Metric)}  /  {definition.MetricTarget} ± {definition.Tolerance} {definition.Unit}";
        if (definition.Elliptical)
            return $"{prefix}   <color={MissionGuidance.InnerColor}>Pe {flight.Perigee:F1} / {definition.LowTarget}</color>" +
                $"    <color={MissionGuidance.OuterColor}>Ap {flight.Apogee:F1} / {definition.Target}</color>    ± {definition.Tolerance} km";
        string orbit = definition.CheckPerigee ? $"{flight.Perigee:F1} × {flight.Apogee:F1}" : $"{flight.Apogee:F1} km";
        return $"{prefix}   {definition.Title}    {orbit}  /  {definition.Target:N0} ± {definition.Tolerance}";
    }

    private float Progress()
    {
        if (!flight.Bound) return 0;
        if (flight.OnTarget) return 1;
        if (flight.Hold is { } hold)
            return .75f * Mathf.Clamp01(1 - (float)(hold.RangeKm / flight.InitialError)) +
                   .25f * Mathf.Clamp01((float)(hold.Seconds / MissionDefinition.HoldSeconds));
        if (definition.Task == Objective.TimedOrbit)
        {
            double startE = (definition.Apogee - definition.Perigee) /
                (2 * ctx.BodyService.CentralBody.radius * SimulationUnits.KilometersPerUnit + definition.Apogee + definition.Perigee);
            return .5f * (Mathf.Clamp01(1 - (float)(flight.Error / flight.InitialError)) +
                          Mathf.Clamp01(1 - (float)(flight.Eccentricity / startE)));
        }
        if (!definition.AltitudeGoal) return Mathf.Clamp01(1 - (float)(flight.Error / flight.InitialError));
        if (!definition.CheckPerigee) return Mathf.Clamp01((float)(flight.Apogee / definition.Target));
        int target = definition.Target;
        double remaining = Math.Abs(flight.Apogee - target) + Math.Abs(flight.Perigee - definition.LowTarget);
        int initial = Math.Abs(definition.Apogee - target) + Math.Abs(definition.Perigee - definition.LowTarget);
        float altitude = Mathf.Clamp01(1 - (float)(remaining / initial));
        if (!definition.HasPlaneGoal) return altitude;
        double tiltError = Math.Abs(flight.Inclination - definition.TargetTilt);
        float plane = Mathf.Clamp01(1 - (float)(tiltError / Math.Abs(definition.InitialTilt - definition.TargetTilt)));
        return (2 * altitude + plane) / 3;
    }

    private void DrawRing(ProceduralLineRenderer line, int altitude, Quaternion rotation)
    {
        float radius = ctx.BodyService.CentralBody.radius + altitude / SimulationUnits.KilometersPerUnit;
        for (int i = 0; i < circle.Length - 1; i++)
        {
            float angle = 2 * Mathf.PI * i / (circle.Length - 1);
            circle[i] = rotation * new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * radius;
        }
        circle[^1] = circle[0];
        line.UpdateLine(circle, true);
        line.SetVisibility(true);
    }

    private void RefreshFlight()
    {
        var ship = flight.Ship;
        if (!ship) return;
        var normal = Vector3.Cross(ship.state.position.ToVector3(), ship.state.velocity.ToVector3()).normalized;
        if (normal != Vector3.zero && (ringNormal == Vector3.zero || Vector3.Angle(normal, ringNormal) > .05f))
        {
            ringNormal = normal;
            var rotation = Quaternion.FromToRotation(Vector3.up, normal);
            if (ring) DrawRing(ring, definition.Target, rotation);
            if (innerRing) DrawRing(innerRing, definition.LowTarget, rotation);
        }
        headline.text = FlightHeadline();
        progress.fillAmount = Progress();
        progress.color = flight.OnTarget ? new Color(.5f, 1, .7f) : new Color(.3f, .83f, .9f);
        if (!expanded.activeSelf) return;
        string fuel = definition.Finite ? $"{ship.AvailableDeltaVMetersPerSecond:F1} m/s left" : "Unlimited fuel";
        string status = flight.OnTarget ? "On target • stop thrust" : !flight.Bound ? "Return to a bound orbit" :
            flight.Perigee < MissionDefinition.Floor ? "Raise perigee to 250 km" :
            flight.Hold is { } hold ? hold.Holding ? $"Hold {(int)hold.Seconds} / {MissionDefinition.HoldSeconds} s" : $"Period {flight.Period:F1} s" :
            definition.HasPlaneGoal ? $"Tilt {flight.Inclination:F2}° / {definition.TargetTilt}° ±{definition.TiltTolerance}°" :
            definition.Task == Objective.TimedOrbit ? $"e {flight.Eccentricity:F4} / {definition.MaxEccentricity}" :
            definition.CheckPerigee ? $"Max error {flight.Error:F1} km" : $"Perigee {flight.Perigee:F0} km";
        var nodes = ctx.ManeuverNodeManager;
        if (nodes.HasNode && nodes.PreviewOrbitParams.isValid)
        {
            var orbit = nodes.PreviewOrbitParams;
            double earth = ctx.BodyService.CentralBody.radius;
            if (definition.MeetsGoal(OrbitalCalculations.RadialAltitudeKm(orbit.apogeeRadius, earth),
                OrbitalCalculations.RadialAltitudeKm(orbit.perigeeRadius, earth), orbit))
                status = "Preview on target";
            else if (flight.Hold != null && orbit.orbitalPeriod > 0 && !flight.Hold.Holding)
                status = $"Plan {orbit.orbitalPeriod:F1} s";
            else if (definition.HasPlaneGoal)
                status = $"Tilt {flight.Inclination:F2}° → {orbit.inclination:F2}° / {definition.TargetTilt}°";
            else if (definition.Task == Objective.TimedOrbit && orbit.orbitalPeriod > 0)
                status = $"Plan {orbit.orbitalPeriod:F1} s • e {orbit.eccentricity:F4}";
            else if (flight.Hold == null && !definition.AltitudeGoal && orbit.orbitalPeriod > 0)
                status = "Preview " + MetricText(definition.Metric(orbit));
        }
        live.text = $"{status}    /    {fuel}    /    {Clock(flight.Time)}";
    }

    private void FlightMenu(bool guidance)
    {
        Open();
        section.text = $"MISSION {definition.Number:00}     /     {definition.Level.ToString().ToUpperInvariant()}     /     PAUSED";
        title.text = definition.Title;
        summary.text = definition.ObjectiveText();
        ShowTelemetry();
        history.text = Records();
        footer.text = "Retry resets the spacecraft and clock. Exiting restores your sandbox.";
        if (guidance) ShowHint();
        else
        {
            detailTitle.text = "OBJECTIVES";
            detail.text = FlightReadings() + "\nOnly actual flight counts. End with thrust off.";
            Actions("Resume", Close, "Retry", () => Leave(true), "Exit mission", () => Leave(false));
        }
    }

    private void ShowHint()
    {
        hintStep = Math.Min(hintStep + 1, 3);
        detailTitle.text = $"FLIGHT GUIDANCE     /     {hintStep} OF 3";
        detail.text = definition.Hint(hintStep - 1, flight.Bound && flight.Apogee > definition.Target + definition.Tolerance);
        Actions("Resume", Close, hintStep < 3 ? "Next hint" : "Review hints", () => { if (hintStep == 3) hintStep = 0; ShowHint(); });
    }

    private string FlightReadings()
    {
        if (flight.Hold is { } hold)
            return $"Relay   {hold.RangeKm:F2} km     /     {hold.Speed:F2} m/s     /     Hold {hold.Seconds:F1} s";
        if (definition.Task == Objective.TimedOrbit)
            return $"Period   {flight.Period:F2} s     /     Eccentricity   {flight.Eccentricity:F5}";
        string orbit = $"Perigee   {flight.Perigee:F1} km     /     Apogee   {flight.Apogee:F1} km";
        return definition.HasPlaneGoal ? $"{orbit}     /     Tilt   {flight.Inclination:F2}°" : orbit;
    }

    private void Report()
    {
        if (!modal.activeSelf) Open();
        definition = flight.Mission;
        diagram.Show(definition);
        levels.SetActive(false);
        section.text = $"FLIGHT REPORT     /     {definition.Number:00}     /     {definition.Level.ToString().ToUpperInvariant()}";
        title.text = flight.Complete ? $"<color={Good}>Mission complete</color>" : $"<color={Warning}>{flight.Failure}</color>";
        string accuracy = flight.Error <= definition.Tolerance ? Good : Warning;
        summary.text = flight.Hold != null || definition.HasPlaneGoal || definition.Task == Objective.TimedOrbit
            ? FlightReadings() + "\n" + (flight.Hold != null ? $"Required   {definition.Tolerance} km • {definition.SpeedLimit} m/s • 30 s"
                : definition.HasPlaneGoal ? $"Target   {definition.LowTarget} × {definition.Target} km ± {definition.Tolerance} km     /     {definition.TargetTilt}° ± {definition.TiltTolerance}°"
                : $"Target   5,700 ± {definition.Tolerance} s     /     e ≤ {definition.MaxEccentricity}")
            : !definition.AltitudeGoal
            ? $"{MetricText(flight.Metric)}     /     Perigee {flight.Perigee:F1} km\nDeviation   <color={accuracy}>{flight.Error:0.00##} {definition.Unit}</color>   /   ±{definition.Tolerance} {definition.Unit} allowed"
            : $"Final apogee   {flight.Apogee:F1} km      /      Perigee   {flight.Perigee:F1} km\n{(definition.CheckPerigee ? "Max deviation" : "Target deviation")}   <color={accuracy}>{flight.Error:F1} km</color>   /   ±{definition.Tolerance} km allowed";
        ShowTelemetry();
        detailTitle.text = "FLIGHT ANALYSIS";
        detail.text = flight.Analysis();
        footer.text = "Retry with the same initial orbit and engine.";
        if (flight.Complete)
        {
            footer.text = "Completed" + (bestDeltaV ? "   /   Best delta-v" : "") +
                (flight.Burns == 1 ? "   /   Single burn" : "") + (definition.AltitudeGoal && flight.Error <= 5 ? "   /   Within 5 km" : "");
        }
        history.text = Records();
        Actions(flight.Ship ? "View orbit" : "Exit mission", ViewOrbit,
            "Retry", () => Leave(true), "Missions", () => Brief(flight.Mission.Level));
    }

    private void ViewOrbit()
    {
        if (!flight.Ship) { Leave(false); return; }
        Close();
        var earth = ctx.BodyService.CentralBody;
        float radius = earth.radius + Mathf.Max(definition.Target, (float)flight.Apogee) / SimulationUnits.KilometersPerUnit;
        ctx.CameraController.TrackEarth(earth, ctx.CameraMovement.OrbitViewDistance(radius));
        ctx.CameraMovement.FaceOrbitPlane(ringNormal);
    }

    private void ShowTelemetry()
    {
        string fuel = definition.Finite ? $"{flight.FuelLeft:F2} kg remaining" : "Unlimited fuel";
        if (definition.Finite && flight.FuelLeft == 0) fuel = $"<color={Warning}>{fuel}</color>";
        else if (definition.Finite && flight.Complete) fuel = $"<color={Good}>{fuel}</color>";
        flightBand.text = $"<color=#FFC25F>Survey 01</color>     /     {fuel}     /     10 kN     /     350 s ISP";
        string dv = $"{flight.DeltaV:F1} m/s";
        if (bestDeltaV) dv = $"<color={Good}>{dv}</color>";
        stats.text = $"TIME   {Clock(flight.Time)}       BURNS   {flight.Burns}       DELTA-V   {dv}";
    }

    private static string Clock(double seconds) => UIHelpers.FormatCountdown(seconds);

    private bool SaveBest(string key, double value)
    {
        string name = RecordKey + key;
        if ((float)value >= PlayerPrefs.GetFloat(name, float.MaxValue)) return false;
        PlayerPrefs.SetFloat(name, (float)value);
        return true;
    }

    private string Records() => PlayerPrefs.HasKey(RecordKey + "dv")
        ? $"{definition.Level}    /    Personal bests    {PlayerPrefs.GetFloat(RecordKey + "dv"):F1} m/s     {Clock(PlayerPrefs.GetFloat(RecordKey + "time"))}     {(definition.IsRendezvous ? "Gap " : "±")}{PlayerPrefs.GetFloat(RecordKey + "error"):0.0###} {definition.Unit}"
        : $"{definition.Level}    /    No completed flights yet";

    private void Open()
    {
        cameraEnabled = ctx.CameraMovement.enabled;
        freeEnabled = ctx.FreeCamera.enabled;
        ctx.CameraMovement.enabled = ctx.FreeCamera.enabled = false;
        ctx.TimeController.BeginPlanningHold();
        EventSystem.current?.SetSelectedGameObject(null);
        modal.SetActive(true);
        transform.SetAsLastSibling();
    }

    internal void Close()
    {
        transitioning = false;
        modal.SetActive(false);
        ctx.CameraMovement.enabled = cameraEnabled;
        ctx.FreeCamera.enabled = freeEnabled;
        ctx.TimeController.EndPlanningHold();
        EventSystem.current?.SetSelectedGameObject(null);
        if (flight == null) Notify("Sandbox restored");
    }

    private void Leave(bool retry)
    {
        if (transitioning) return;
        transitioning = true;
        MissionSession.Leave(retry ? flight.Mission : null);
    }

    internal void Notify(string message)
    {
        notice.text = message;
        notice.gameObject.SetActive(true);
        hideNotice = Time.unscaledTime + 2.5f;
    }

    private void SetBrowserControls(bool browsing)
    {
        previous.gameObject.SetActive(browsing);
        group.gameObject.SetActive(browsing);
        var middle = (RectTransform)tertiary.transform;
        middle.sizeDelta = new Vector2(browsing ? 116 : 244, 48);
        middle.anchoredPosition = new Vector2(browsing ? 64 : 0, -239);
        if (!browsing) return;
        var back = (RectTransform)previous.transform;
        back.sizeDelta = middle.sizeDelta;
        back.anchoredPosition = new Vector2(-64, -239);
    }

    private void Actions(string a, Action first, string b, Action second, string c = null, Action third = null)
    {
        SetBrowserControls(levels.activeSelf);
        Set(primary, a, first);
        Set(secondary, b, second);
        Set(tertiary, c, third);
        static void Set(Button button, string label, Action action)
        {
            button.gameObject.SetActive(action != null);
            button.onClick.RemoveAllListeners();
            if (action == null) return;
            button.GetComponentInChildren<TMP_Text>().text = label;
            button.onClick.AddListener(action.Invoke);
        }
    }
}
