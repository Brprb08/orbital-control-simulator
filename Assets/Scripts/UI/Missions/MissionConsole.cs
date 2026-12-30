using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Objective = MissionDefinition.Objective;
using Difficulty = MissionDefinition.Difficulty;

/// <summary>Mission browser, flight strip and pause/report dialog on the scene Canvas.</summary>
public sealed partial class MissionConsole : MonoBehaviour
{
    [Header("HUD")]
    public Button missions, fold, hint, menu;
    public GameObject tracker, expanded;
    public TMP_Text headline, live, notice;
    [SerializeField] private TMP_Text relayReadout;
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
    private bool transitioning, cameraEnabled, freeEnabled, restoreTracker;
    private bool bestDeltaV;
    private MissionPicker picker;
    private Canvas overlayCanvas;
    internal bool Browsing => modal && modal.activeSelf;
    internal GameObject TrackerBottom => !expanded.activeInHierarchy ? tracker :
        relayReadout && relayReadout.isActiveAndEnabled ? relayReadout.transform.parent.gameObject : expanded;

    private const string Good = "#77E6AE", Warning = "#FF916E";
    private static string Key(Objective task, Difficulty level) => $"Missions.{task}.{level}.";
    private string RecordKey => Key(definition.Task, definition.Level);
    private static bool Completed(Objective task, Difficulty level) =>
        PlayerPrefs.HasKey(Key(task, level) + (task is Objective.FillTheGaps or Objective.DeadAir ? "coverage" : "dv"));

    internal void Initialize(SimContext context, SatelliteSpawner satelliteSpawner)
    {
        ctx = context;
        spawner = satelliteSpawner;
        watch = ctx.Approaches;
        overlayCanvas = modal.GetComponentInParent<Canvas>(true).rootCanvas;
        if (ctx.IsMission) MissionSession.Bind(this);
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

    internal void Browse()
    {
        if (ctx.PendingVelocityPlacementController.IsManualVelocityPlacementActive)
            Notify("Choose Set Velocity to launch or Edit inputs to return to placement.");
        else if (ctx.BodyRuntimeCoordinator.IsTrackedSpacecraftThrusting)
            Notify("Wait for thrust to stop first.");
        else if (ctx.TimeController.IsPlanningHeld)
            Notify("Finish or cancel planning first.");
        else if (ctx.UIRoot.FlightUI.Rendezvous.IsModeActive)
            Notify("Close Rendezvous at the bottom left first.");
        else
        {
            Open();
            ShowList();
        }
    }

    // The additive flight has unloaded. Home is still held at its original
    // planning snapshot until the user chooses Back to sandbox.
    internal void ReturnFromFlight(MissionDefinition last, bool returnToSandbox)
    {
        transitioning = false;
        definition = last;
        if (returnToSandbox)
        {
            Close();
            return;
        }
        ctx.TimeController.BeginPlanningHold();
        modal.SetActive(true);
        transform.SetAsLastSibling();
        ShowList();
    }

    private void ShowList()
    {
        planner?.Hide();
        picker ??= new MissionPicker(section.transform.parent.gameObject, title.font,
            task => Brief(definition.Level, task), BackToSandbox, flight != null ? ReturnFromList : null, Completed);
        picker.Show(definition.Task);
    }

    private void BackToSandbox()
    {
        if (flight == null) ReturnFromList();
        else if (!transitioning)
        {
            transitioning = true;
            MissionSession.Leave(null, returnToSandbox: true);
        }
    }

    private void ReturnFromList()
    {
        picker.Hide();
        if (flight == null) Close();
        else Report();
    }

    private void Brief(Difficulty level, Objective? task = null)
    {
        if (picker.Visible) picker.Hide();
        definition = new MissionDefinition(level, task ?? definition.Task);
        diagram.Show(definition);
        flightBand.text = "";
        levels.SetActive(true);
        for (int i = 0; i < difficulty.Length; i++)
        {
            difficulty[i].interactable = i != (int)level;
            difficulty[i].GetComponentInChildren<TMP_Text>().text = ((Difficulty)i).ToString() +
                (Completed(definition.Task, (Difficulty)i) ? "   /   Cleared" : "");
        }
        section.text = $"MISSION {definition.Number:00}     /     {picker.GroupName.ToUpperInvariant()}";
        title.text = definition.Title;
        summary.text = definition.ObjectiveText();
        if (definition.IsCoverage) { CoverageBrief(); return; }
        if (definition.IsEncounter) { EncounterBrief(); return; }
        string fuel = definition.Finite ? $"{definition.Fuel} kg   /   {definition.Budget:F0} m/s" : "Unlimited";
        string constraint = definition.IsRendezvous
            ? $"GAP   {Math.Abs(definition.PhaseDegrees):0.##}° {(definition.PhaseDegrees > 0 ? "ahead" : "behind")}"
            : definition.HasPlaneGoal ? $"TILT   {definition.InitialTilt}° → {definition.TargetTilt}°"
            : $"TARGET   ±{definition.Tolerance} {definition.Unit}";
        stats.text = $"STARTING ORBIT   <color=#FFFFFF>{definition.Perigee} × {definition.Apogee} km</color>     FUEL   <color=#FFFFFF>{fuel}</color>     <color=#FFFFFF>{constraint}</color>";
        detailTitle.text = "FLIGHT BRIEF";
        detail.text = definition.Briefing();
        history.text = Records();
        footer.text = "Your sandbox stays paused until you return.";
        Actions("Start mission", Launch, "Back to list", ShowList);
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
        SetRelayReadout(mission.IsRendezvous);
        if (mission.IsEncounter)
        {
            ctx.TimeController.SetTimeScale(100);
            UpdateApproaches();
            RefreshEncounter();
            return;
        }
        if (mission.IsCoverage)
        {
            ctx.TimeController.SetTimeScale(TimeController.MaxWarp);
            RefreshCoverage();
            return;
        }
        if (mission.AltitudeGoal) ring = CreateRing(mission.Target, mission.Elliptical ? MissionGuidance.OuterColor : MissionGuidance.SingleColor);
        if (mission.Elliptical) innerRing = CreateRing(mission.LowTarget, MissionGuidance.InnerColor);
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
        planner?.CancelForecast();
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
        if (flight.Coverage != null || flight.Encounter != null) ctx.TimeController.BeginPlanningHold();
        ctx.TimeController.SetTimeScale(1);
        ctx.UIRoot.RefreshAllUi();
        if (flight.Coverage != null) { FinishCoverage(); return; }
        if (flight.Encounter != null)
        {
            if (flight.Complete) { SaveBest("dv", flight.DeltaV); PlayerPrefs.Save(); }
            tracker.SetActive(false);
            approach?.Hide();
            return;
        }
        if (flight.Complete && definition.Rules == MissionRules.Training)
        {
            bestDeltaV = SaveBest("dv", flight.DeltaV);
            SaveBest("time", flight.Time);
            SaveBest("error", flight.Error);
            PlayerPrefs.Save();
        }

        expanded.SetActive(true);
        SetRelayReadout(false);
        fold.GetComponentInChildren<TMP_Text>().text = "−";
        hint.GetComponentInChildren<TMP_Text>().text = "Exit mission";
        menu.GetComponentInChildren<TMP_Text>().text = "Flight report";
        string result = flight.Complete ? $"<color={Good}>Mission complete</color>" : $"<color={Warning}>{flight.Failure}</color>";
        headline.text = flight.Hold != null ? $"{result}    /    {flight.Hold.RangeKm:F2} km • {flight.Hold.Speed:F1} m/s"
            : definition.AltitudeGoal ? $"{result}    /    {flight.Perigee:F1} × {flight.Apogee:F1} km"
            : $"{result}    /    {MetricText(flight.Metric)}";
        live.text = $"Orbit review    /    Thrust locked    /    {flight.DeltaV:F1} m/s used";
        progress.fillAmount = Progress();
        progress.color = flight.Complete ? FlightTheme.Good : FlightTheme.Coral;
        Notify("Use the camera or time warp to review your orbit.");
    }

    private void Update()
    {
        if (ctx == null || transitioning || !Input.GetKeyDown(KeyCode.Escape) || UIHelpers.EditingField) return;
        if (Browsing) Back();
        else if (flight != null && !ctx.UIRoot.DismissTool())
        {
            if (flight.Ended) Report();
            else if (!ctx.TimeController.IsPlanningHeld) FlightMenu(false);
        }
    }

    internal void Back()
    {
        if (approach?.Visible == true) approach.Back();
        else if (planner?.Visible == true) planner.Back();
        else if (picker?.Visible == true) ReturnFromList();
        else if (levels.activeSelf || flight == null || flight.Ended) ShowList();
        else Close();
    }

    private void LateUpdate()
    {
        if (ctx == null || transitioning) return;
        if (notice.gameObject.activeSelf && Time.unscaledTime >= hideNotice) notice.gameObject.SetActive(false);
        if (modal.activeSelf)
        {
            // The HUD scales from 1920 x 1080. Leave room around the sheet at small window sizes.
            if (approach?.Visible == true)
            {
                modal.transform.localScale = Vector3.one * Mathf.Clamp(.85f / overlayCanvas.scaleFactor, 1, 1.45f);
                return;
            }
            bool designing = planner?.Visible == true;
            float scale = Mathf.Clamp(.85f / overlayCanvas.scaleFactor, 1, designing ? 1.35f : 1.5f);
            if (designing) planner.Tick();
            if (!Mathf.Approximately(modal.transform.localScale.x, scale))
                modal.transform.localScale = Vector3.one * scale;
            return;
        }
        if (watch != null && !ctx.IsMissionReview) UpdateApproaches();
        if (flight == null) return;
        if (flight.Ended)
        {
            if (flight.Coverage != null || flight.Encounter != null || !flight.Ship) Report();
            return;
        }
        if (Time.unscaledTime < refreshAt) return;
        refreshAt = Time.unscaledTime + .1f;
        if (flight.Encounter != null) RefreshEncounter();
        else if (flight.Coverage != null) RefreshCoverage();
        else RefreshFlight();
    }

    private string MetricText(double value) => definition.Measure switch
    {
        MissionDefinition.Measurement.Inclination => $"Inclination {value:F2}°",
        MissionDefinition.Measurement.Eccentricity => $"Eccentricity {value:F4}",
        _ => $"Period {value:F1} s"
    };

    private string FlightHeadline()
    {
        string prefix = $"<color=#67D5F0>{definition.Number:00}</color>";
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
        string orbit = definition.CheckPerigee
            ? $"Orbit   {flight.Perigee:F1} × {flight.Apogee:F1}"
            : $"Apogee   {flight.Apogee:F1}";
        return $"{prefix}   {orbit}  /  {definition.Target:N0} ± {definition.Tolerance} km";
    }

    private float Progress()
    {
        if (!flight.Bound) return 0;
        if (flight.OnTarget) return 1;
        if (flight.Hold is { } hold)
            return .75f * Mathf.Clamp01(1 - (float)(hold.RangeKm / flight.InitialError)) +
                   .25f * Mathf.Clamp01((float)(hold.Seconds / MissionDefinition.HoldSeconds));
        if (definition.ChecksShape)
        {
            double startE = (definition.Apogee - definition.Perigee) /
                (2 * ctx.BodyService.CentralBody.radius * SimulationUnits.KilometersPerUnit + definition.Apogee + definition.Perigee);
            return .5f * (Mathf.Clamp01(1 - (float)(flight.Error / flight.InitialError)) +
                          Mathf.Clamp01(1 - (float)(Math.Abs(flight.Eccentricity - definition.TargetEccentricity) /
                              Math.Max(definition.ShapeTolerance, Math.Abs(startE - definition.TargetEccentricity)))));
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
        line.SetVisibility(!ctx.UIRoot.HudHidden);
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
        progress.color = flight.OnTarget ? FlightTheme.Good : FlightTheme.Accent;
        if (!expanded.activeSelf) return;
        if (flight.Hold != null && relayReadout) relayReadout.text = RelayReadout();
        string fuel = ship.UnlimitedPropellant ? "Unlimited fuel" : $"{ship.AvailableDeltaVMetersPerSecond:F1} m/s left";
        string status = flight.OnTarget ? "On target • stop thrust" : !flight.Bound ? "Return to a bound orbit" :
            definition.Task == Objective.Recovery && flight.Perigee < MissionDefinition.Floor ? "Stay above 250 km" :
            flight.Perigee < MissionDefinition.Floor ? "Raise perigee to 250 km" :
            flight.Hold is { } hold ? hold.Holding ? $"Hold {(int)hold.Seconds} / {MissionDefinition.HoldSeconds} s" : $"Period {flight.Period:F1} s" :
            definition.HasPlaneGoal ? $"Tilt {flight.Inclination:F2}° / {definition.TargetTilt}° ±{definition.TiltTolerance}°" :
            definition.ChecksShape ? $"e {flight.Eccentricity:F4} / {definition.ShapeGoal()}" :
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
            else if (definition.ChecksShape && orbit.orbitalPeriod > 0)
                status = $"Plan {orbit.orbitalPeriod:F1} s • e {orbit.eccentricity:F4}";
            else if (flight.Hold == null && !definition.AltitudeGoal && orbit.orbitalPeriod > 0)
                status = "Preview " + MetricText(definition.Metric(orbit));
        }
        live.text = $"{status}    /    {fuel}    /    {Clock(flight.Time)}";
    }

    // Sandboxes have the full tutorial. Give a flight only the controls it can use.
    internal void ShowControls()
    {
        if (flight == null || flight.Ended || transitioning || Browsing) return;
        Open();
        section.text = $"MISSION {definition.Number:00}     /     {definition.Title.ToUpperInvariant()}";
        title.text = "Flight controls";
        summary.text = "Right-drag to rotate. Scroll to zoom. Use Fit orbit to get the whole path back in view.";
        flightBand.text = "Pause freezes time. You can still look around and plan.";
        stats.text = "R    Set 1× speed        H    Hide HUD        Esc    Back or mission menu";
        if (definition.IsCoverage)
        {
            detailTitle.text = "WATCH THE SURVEY";
            detail.text = "Press M for Ground Track. Each green cell has a visit this hour. Orange cells still need one. Click a satellite to see its path.";
            history.text = "Mission menu → Redesign keeps your layout and lets you try again.";
        }
        else if (definition.IsEncounter)
        {
            detailTitle.text = "AVOID A CLOSE APPROACH";
            detail.text = "Choose Inspect on the warning. Change direction, delta-v or timing and check the predicted distance. Send burn commits your choice.";
            history.text = "M opens Ground Track. F opens Fleet Operations.";
        }
        else if (definition.IsRendezvous)
        {
            detailTitle.text = "MEETING RELAY";
            detail.text = "The top row shows relative speed. Closing measures how fast the gap shrinks. Draft a burn to preview the closest pass within four hours of cutoff.";
            history.text = "If both limits hold from cutoff, the forecast shows the end of the 30 s hold.";
        }
        else
        {
            detailTitle.text = "PLAN A BURN";
            detail.text = "Open Maneuvers → Plan burn. Choose a direction and duration. Drag the marker to set the start time, then choose Schedule burn.";
            history.text = "For manual control, open Attitude, pick a direction and hold the thrust button.";
        }
        footer.text = "Hints are optional. Your flight stays on hold while this page is open.";
        Actions("Back to flight", Close, "Hint", () => FlightMenu(true), "Mission menu", () => FlightMenu(false));
    }

    private string ResumeCaption => ctx.TimeController.Paused ? "Back to flight" : "Resume";

    private void FlightMenu(bool guidance)
    {
        if (!modal.activeSelf) Open();
        section.text = $"MISSION {definition.Number:00}     /     {definition.Level.ToString().ToUpperInvariant()}     /     PAUSED";
        title.text = definition.Title;
        summary.text = definition.ObjectiveText();
        if (definition.IsCoverage) { CoverageMenu(guidance); return; }
        if (definition.IsEncounter) { EncounterMenu(guidance); return; }
        ShowTelemetry();
        history.text = Records();
        footer.text = "Retry resets the spacecraft and clock. Exit returns to the mission list.";
        if (guidance) ShowHint();
        else
        {
            detailTitle.text = "OBJECTIVES";
            detail.text = FlightReadings() + "\nOnly actual flight counts. End with thrust off.";
            Actions(ResumeCaption, Close, "Retry", () => Leave(true), "Exit mission", () => Leave(false));
        }
    }

    private void ShowHint()
    {
        hintStep = Math.Min(hintStep + 1, 3);
        detailTitle.text = $"FLIGHT GUIDANCE     /     {hintStep} OF 3";
        detail.text = definition.Hint(hintStep - 1, flight.Bound && flight.Apogee > definition.Target + definition.Tolerance);
        Actions(ResumeCaption, Close, hintStep < 3 ? "Next hint" : "Review hints", () => { if (hintStep == 3) hintStep = 0; ShowHint(); });
    }

    private string FlightReadings()
    {
        if (flight.Hold is { } hold)
            return $"Relay   {hold.RangeKm:F2} km     /     {hold.Speed:F2} m/s     /     Hold {hold.Seconds:F1} s";
        if (definition.ChecksShape)
            return $"Period   {flight.Period:F2} s     /     Eccentricity   {flight.Eccentricity:F5}";
        string orbit = $"Perigee   {flight.Perigee:F1} km     /     Apogee   {flight.Apogee:F1} km";
        return definition.HasPlaneGoal ? $"{orbit}     /     Tilt   {flight.Inclination:F2}°" : orbit;
    }

    private void Report()
    {
        if (!modal.activeSelf) Open();
        definition = flight.Mission;
        if (definition.IsCoverage) { CoverageReport(); return; }
        diagram.Show(definition);
        levels.SetActive(false);
        section.text = $"FLIGHT REPORT     /     {definition.Number:00}     /     {definition.Level.ToString().ToUpperInvariant()}";
        title.text = flight.Complete ? $"<color={Good}>Mission complete</color>" : $"<color={Warning}>{flight.Failure}</color>";
        if (definition.IsEncounter) { EncounterReport(); return; }
        string accuracy = flight.Error <= definition.Tolerance ? Good : Warning;
        summary.text = flight.Hold != null || definition.HasPlaneGoal || definition.ChecksShape
            ? FlightReadings() + "\n" + (flight.Hold != null ? $"Required   {definition.Tolerance} km • {definition.SpeedLimit} m/s • 30 s"
                : definition.HasPlaneGoal ? $"Target   {definition.LowTarget} × {definition.Target} km ± {definition.Tolerance} km     /     {definition.TargetTilt}° ± {definition.TiltTolerance}°"
                : $"Target   {definition.MetricTarget:N0} ± {definition.Tolerance} s     /     e {definition.ShapeGoal()}")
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
            "Retry", () => Leave(true), "Missions", ShowList);
    }

    private void ViewOrbit()
    {
        if (!flight.Ship) { Leave(false); return; }
        Close();
        var earth = ctx.BodyService.CentralBody;
        float radius = earth.radius + Mathf.Max(definition.Target, (float)flight.Apogee) / SimulationUnits.KilometersPerUnit;
        ctx.CameraController.TrackEarth(earth);
        ctx.CameraMovement.FrameOrbit(radius, 1.45f);
    }

    private void ShowTelemetry()
    {
        string fuel = flight.UnlimitedFuel ? "Unlimited fuel" : $"{flight.FuelLeft:F2} kg remaining";
        if (!flight.UnlimitedFuel && flight.FuelLeft == 0) fuel = $"<color={Warning}>{fuel}</color>";
        else if (!flight.UnlimitedFuel && flight.Complete) fuel = $"<color={Good}>{fuel}</color>";
        flightBand.text = $"<color=#FFC166>{flight.ShipName}</color>     /     {fuel}     /     " +
            $"{flight.ThrustNewtons / 1000:G5} kN     /     {flight.IspSeconds:G5} s ISP";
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

    private string Records() => definition.Rules != MissionRules.Training ? "" : PlayerPrefs.HasKey(RecordKey + "dv")
        ? $"{definition.Level}    /    Personal bests    {PlayerPrefs.GetFloat(RecordKey + "dv"):F1} m/s     {Clock(PlayerPrefs.GetFloat(RecordKey + "time"))}     {(definition.IsRendezvous ? "Gap " : "±")}{PlayerPrefs.GetFloat(RecordKey + "error"):0.0###} {definition.Unit}"
        : $"{definition.Level}    /    No completed flights yet";

    internal void RefreshRingVisibility()
    {
        bool visible = !Browsing && !ctx.UIRoot.HudHidden;
        if (ring) ring.SetVisibility(visible);
        if (innerRing) innerRing.SetVisibility(visible);
    }

    private void Open()
    {
        approach?.Hide();
        notice.gameObject.SetActive(false);
        restoreTracker = tracker.activeSelf;
        if (restoreTracker) tracker.SetActive(false);
        cameraEnabled = ctx.CameraMovement.enabled;
        freeEnabled = ctx.FreeCamera.enabled;
        ctx.CameraMovement.enabled = ctx.FreeCamera.enabled = false;
        ctx.TimeController.BeginPlanningHold();
        EventSystem.current?.SetSelectedGameObject(null);
        modal.SetActive(true);
        RefreshRingVisibility();
        transform.SetAsLastSibling();
    }

    internal void Close()
    {
        transitioning = false;
        modal.SetActive(false);
        if (restoreTracker) tracker.SetActive(true);
        RefreshRingVisibility();
        restoreTracker = false;
        ctx.CameraMovement.enabled = cameraEnabled;
        ctx.FreeCamera.enabled = freeEnabled;
        ctx.TimeController.EndPlanningHold();
        EventSystem.current?.SetSelectedGameObject(null);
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

    private void Actions(string a, Action first, string b, Action second, string c = null, Action third = null)
    {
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
