using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using static RequirementType;

public class TutorialController : MonoBehaviour
{
    [SerializeField] private GameObject tutorialPanel;
    [SerializeField] private TMP_Text bodyText, practiceText;
    [SerializeField] private Button nextButton, backButton, topics;
    [SerializeField] private Transform topicList;
    [SerializeField] private Button[] topicLinks;
    [SerializeField] private RectTransform progress;
    [SerializeField] internal bool inTutorialMode = true;

    private SimContext ctx;
    private FreeCamera freeCamera;
    private readonly HashSet<RequirementType> completed = new();
    private readonly TutorialStep[] steps = TutorialSequence.Default();
    private TMP_Text nextLabel;
    private int page;
    private bool browsing = true;
    private bool started, watching;

    private const int GoalKm = 50;
    private NBody burnTarget;
    private float initialApogee, initialPerigee;
    private int gainKm, lowPointChange;
    private bool showingAttitude;
    private bool measuring;
    private string burnHint;
    private NBody speedTarget;
    private double speedTargetImpulse, perigeeSpeed, apogeeSpeed;
    public bool IsOpen => tutorialPanel && tutorialPanel.activeInHierarchy;
    internal bool FirstBurn => !browsing && page == 0;
    private bool ComparingSpeeds => !browsing && steps[page].Practice.Length > 0 &&
        steps[page].Practice[0].Action == VisitPerigee;

    internal void Initialize(SimContext context, FreeCamera freeCamera)
    {
        ctx = context;
        this.freeCamera = freeCamera;
        if (IsOpen) OpenTutorial();
    }

    private void BindNavigation()
    {
        ctx.TimeController.Arrived += SampleSpeed;
        nextLabel = nextButton.GetComponentInChildren<TMP_Text>(true);
        nextButton.onClick.AddListener(OnNextClicked);
        backButton.onClick.AddListener(() => ShowPage(page - 1));
        topics.onClick.AddListener(ShowTopics);
        int number = 0;
        for (int i = 0; i < steps.Length; i++)
        {
            if (i > 0 && steps[i].Topic == steps[i - 1].Topic) continue;
            int first = i;
            var link = topicLinks[number++];
            var label = link.GetComponentInChildren<TMP_Text>(true);
            label.text = $"<color=#62EED8>{number:00}</color>     {steps[i].Topic}";
            link.onClick.AddListener(() => ShowPage(first));
        }
    }

    private void OnDestroy()
    {
        if (ctx?.TimeController) ctx.TimeController.Arrived -= SampleSpeed;
    }

    // Only the start screen sets up a practice flight. Opening the guide in an
    // existing sandbox or a mission must never retarget it or discard a draft.
    internal void StartFirstFlight()
    {
        foreach (var body in ctx.BodyService.Satellites)
        {
            if (body.name != "Sat1") continue;
            ctx.CameraController.TrackBody(body);
            break;
        }
        ctx.CameraController.TrackEarth(ctx.BodyService.CentralBody);
        var orbit = BodyOrbit.Parameters(ctx.CameraController.CurrentBody, ctx.BodyService);
        ctx.CameraMovement.FrameOrbit(orbit.apogeeRadius, 1.24f);
        var flight = ctx.UIRoot.FlightUI;
        if (flight.PanelState != 1)
            flight.SelectPanel(FlightUIController.ThrustUiMode.FreeThrust);
        ctx.UIRoot.RefreshFlightUi();
        page = 0;
        browsing = false;
        OpenTutorial();
        ctx.UIRoot.TutorialUI.Apply();
    }

    public void ToggleTutorial()
    {
        if (IsOpen) MinimizeTutorial();
        else OpenTutorial();
    }

    public void OpenTutorial()
    {
        if (!tutorialPanel) return;
        inTutorialMode = true;
        if (!nextLabel) BindNavigation();
        tutorialPanel.SetActive(true);
        tutorialPanel.GetComponent<TutorialDragPanel>()?.BringToFront();
        if (browsing) ShowTopics();
        else ShowPage(page);
    }

    public void MinimizeTutorial()
    {
        if (tutorialPanel) tutorialPanel.SetActive(false);
        watching = false;
    }

    public void SkipTutorial()
    {
        inTutorialMode = false;
        MinimizeTutorial();
        ctx?.UIRoot?.TutorialUI?.Apply();
    }

    private void SetLayout(bool index)
    {
        browsing = index;
        var rect = (RectTransform)tutorialPanel.transform;
        rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, index ? 440 : 362);
        topicList.gameObject.SetActive(index);
        topics.gameObject.SetActive(!index);
        backButton.gameObject.SetActive(!index && page > 0);
        practiceText.gameObject.SetActive(!index);
        progress.gameObject.SetActive(!index);
    }

    private void ShowTopics()
    {
        SetLayout(true);
        watching = false;
        bodyText.text = "<size=26><b>Flight guide</b></size>\n<color=#ADC1D6>Choose a lesson. Drag the guide to move it.</color>";
        ActionLabel(started ? "Resume" : "Start");
    }

    private void ShowPage(int index)
    {
        page = Mathf.Clamp(index, 0, steps.Length - 1);
        if (!started)
        {
            completed.Clear();
            burnTarget = null;
            speedTarget = null;
            gainKm = 0;
            measuring = false;
            started = true;
        }
        SetLayout(false);
        var step = steps[page];
        int first = page, last = page;
        while (first > 0 && steps[first - 1].Topic == step.Topic) first--;
        while (last + 1 < steps.Length && steps[last + 1].Topic == step.Topic) last++;
        int current = page - first + 1, total = last - first + 1;
        progress.localScale = new Vector3((float)current / total, 1, 1);
        heading = $"<size=16><color=#62EED8><b>{step.Topic.ToUpperInvariant()}    {current} / {total}</b></color></size>\n<size=12> </size>\n";
        burnHint = null;
        if (!FirstBurn && !ComparingSpeeds) ShowLesson(step.Title, step.Body);
        watching = step.Practice.Length > 0;
        if (watching) DrawPractice();
        else
        {
            practiceText.text = $"<color=#ADC1D6>{step.Tip}</color>";
            ActionLabel(page == steps.Length - 1 ? "Finish" : "Next");
        }
    }

    private string heading;
    private void ShowLesson(string title, string instructions)
    {
        bodyText.text = $"{heading}<size=26><b>{title}</b></size>\n<size=6> </size>\n{instructions}";
    }

    private void ActionLabel(string label, bool optional = false)
    {
        nextLabel.text = label;
        nextLabel.color = optional ? FlightTheme.Ink : FlightTheme.Canvas;
        nextButton.image.color = optional ? FlightTheme.Control : FlightTheme.Accent;
    }

    public void OnNextClicked()
    {
        if (browsing) ShowPage(page);
        else if (page < steps.Length - 1) ShowPage(page + 1);
        else
        {
            started = false;
            page = 0;
            ShowTopics();
            MinimizeTutorial();
            ctx?.UIRoot?.TutorialUI?.Apply();
        }
    }

    // Even a very short press may end between two UI samples. Capture the
    // pre-burn radius here and read the integrated state in LateUpdate.
    internal void Record(RequirementType action)
    {
        if (!started || !inTutorialMode || completed.Contains(action)) return;
        if (action == ApplyThrust)
        {
            if (measuring || !FirstBurn) return;
            var body = ctx.CameraController.CurrentBody;
            if (!body) return;
            if (burnTarget != body || initialApogee <= 0)
            {
                burnTarget = body;
                var before = BodyOrbit.Parameters(body, ctx.BodyService);
                initialApogee = before.apogeeRadius;
                initialPerigee = before.perigeeRadius;
                gainKm = 0;
            }
            measuring = initialApogee > 0;
            return;
        }
        completed.Add(action);
        if (watching && IsOpen) DrawPractice();
    }

    private void MeasureBurn()
    {
        measuring = burnTarget && burnTarget.isThrusting;
        if (!burnTarget) return;
        var orbit = BodyOrbit.Parameters(burnTarget, ctx.BodyService);
        if (!orbit.isValid || orbit.apogeeRadius <= 0)
        {
            gainKm = 0;
            initialApogee = 0;
            measuring = false;
            if (IsOpen && FirstBurn) DrawPractice();
            return;
        }
        var rise = (orbit.apogeeRadius - initialApogee) * SimulationUnits.KilometersPerUnit;
        int km = Mathf.FloorToInt(rise);
        if (km == gainKm && measuring) return;
        gainKm = km;
        if (gainKm >= GoalKm && !measuring)
        {
            lowPointChange = Mathf.RoundToInt((orbit.perigeeRadius - initialPerigee) * SimulationUnits.KilometersPerUnit);
            completed.Add(ApplyThrust);
        }
        if (IsOpen && FirstBurn) DrawPractice();
    }

    // Sample at the clipped physics tick, even if the player minimizes the guide
    // during warp. Never compare different vehicles or readings across a burn.
    private void SampleSpeed(CoastStop stop)
    {
        if (!ComparingSpeeds || !inTutorialMode || stop.Receipt != null ||
            stop.Kind is not (CoastStop.Event.Perigee or CoastStop.Event.Apogee)) return;
        if (speedTarget != stop.Body || speedTargetImpulse != stop.Body.DeliveredDeltaVMetersPerSecond)
        {
            speedTarget = stop.Body;
            speedTargetImpulse = stop.Body.DeliveredDeltaVMetersPerSecond;
            completed.Remove(VisitPerigee);
            completed.Remove(VisitApogee);
        }
        double speed = Unity.Mathematics.math.length(speedTarget.state.velocity) * SimulationUnits.MetersPerUnit;
        if (stop.Kind == CoastStop.Event.Perigee)
        {
            perigeeSpeed = speed;
            completed.Add(VisitPerigee);
        }
        else
        {
            apogeeSpeed = speed;
            completed.Add(VisitApogee);
        }
        if (IsOpen) DrawPractice();
    }

    private void LateUpdate()
    {
        if (measuring) MeasureBurn();
        if (!watching || !IsOpen || ctx == null) return;
        if (FirstBurn)
        {
            if (!measuring && (burnTarget || gainKm != 0) && burnTarget != ctx.CameraController.CurrentBody)
            {
                burnTarget = null;
                gainKm = 0;
                burnHint = null;
            }
            if (showingAttitude != ctx.UIRoot.References.flight.attitudeControlPanel.activeInHierarchy ||
                burnHint != BurnHint())
                DrawPractice();
            return;
        }
        bool changed = false;
        foreach (var (action, _) in steps[page].Practice)
            if (!completed.Contains(action) && Observed(action))
                changed |= completed.Add(action);
        if (changed) DrawPractice();
    }

    private bool Observed(RequirementType action) => action switch
    {
        SurveyStarted => ctx.Survey != null,
        SurveyDelivered => ctx.Survey?.Deliveries > 0,
        DetailedData => ctx.UIRoot.ShowingDetailedData,
        ReviewTransfer => ctx.UIRoot.FlightUI.Rendezvous.ReviewingTransfer,
        Engine => ctx.UIRoot.References.engine.enginePanel.activeInHierarchy,
        Rendezvous => ctx.UIRoot.FlightUI.Rendezvous.IsModeActive,
        Target => ctx.UIRoot.FlightUI.Rendezvous.TargetBody != null,
        RotateViewRMB => ctx.CameraMovement && ctx.CameraMovement.RotatedThisFrame,
        ZoomScroll => ctx.CameraMovement && ctx.CameraMovement.ZoomedThisFrame,
        SwitchToFreeCam => ctx.CameraMovement && ctx.CameraMovement.IsFreeCamMode,
        MoveFree => freeCamera && freeCamera.MovedHorizontally,
        RotateViewRMBFree => freeCamera && freeCamera.RotatedThisFrame,
        _ => false
    };

    private string BurnHint()
    {
        if (!watching) return "<color=#7DEEB2>✓   First burn complete</color>";
        if (ctx.CameraMovement.IsFreeCamMode) return "Select Track Cam to fly a satellite.";
        var body = ctx.CameraController.CurrentBody;
        if (!body) return "Choose a satellite in Satellite tools.";
        if (burnTarget && initialApogee <= 0) return "Choose a satellite in a closed orbit.";
        if (body.NextCommand != null) return "Wait for the scheduled burn to finish.";
        if (!body.HasUsableThrust) return "Check thrust and fuel in Engine.";
        if (ctx.TimeController.Paused) return "Select Resume before firing.";
        if (gainKm >= GoalKm) return "Release thrust now.";
        if (!measuring && ctx.TimeController.ActiveTimeScale > 1) return "Press R to return to 1× for finer control.";
        if (gainKm < 0) return "Choose Prograde to raise the high point.";
        return gainKm > 0 ? "Short bursts count too." : "Watch the high point rise as you burn.";
    }

    private void DrawPractice()
    {
        if (FirstBurn) DrawBurn();
        else if (ComparingSpeeds) DrawSpeeds();
        else DrawChecklist();
        ActionLabel(watching ? "Skip step" : "Next", watching);
    }

    private void DrawBurn()
    {
        watching = !completed.Contains(ApplyThrust);
        bool attitude = ctx.UIRoot.References.flight.attitudeControlPanel.activeInHierarchy;
        if (!watching)
        {
            string low = lowPointChange == 0 ? "changed by less than 1 km" : $"changed by {lowPointChange:+0;-0} km";
            ShowLesson("Your orbit changed", $"You raised <color=#FFC570>apogee</color> by <b>{gainKm} km</b>. " +
                $"The low point, <color=#87DCFF>perigee</color>, {low}.\n\nTry <b>Fit orbit</b> to see the new path.");
        }
        else if (burnHint == null || showingAttitude != attitude)
        {
            showingAttitude = attitude;
            var lesson = steps[page];
            ShowLesson(lesson.Title, showingAttitude ? lesson.Body : "<b>Open Attitude</b> at the bottom left.\n\n" + lesson.Body);
        }
        progress.localScale = new Vector3(Mathf.Clamp01((float)gainKm / GoalKm), 1, 1);
        burnHint = BurnHint();
        practiceText.text = $"<color=#FFC570><b>APOGEE GAIN    {gainKm:+0;-0;0} km</b></color>    /    +{GoalKm} km\n{burnHint}";
    }

    private void DrawSpeeds()
    {
        bool low = completed.Contains(VisitPerigee), high = completed.Contains(VisitApogee);
        watching = !low || !high;
        string first = low ? $"{perigeeSpeed:N1} m/s" : "Awaiting warp";
        string second = high ? $"{apogeeSpeed:N1} m/s" : "Awaiting warp";
        practiceText.text = $"<color=#87DCFF>PERIGEE</color>     {first}\n<color=#FFC570>APOGEE</color>     {second}";
        if (!watching)
        {
            double delta = perigeeSpeed - apogeeSpeed;
            string result = delta > 1 ? $"You were <b>{delta:N1} m/s</b> faster at perigee." :
                "Those speeds are close. Try a more oval orbit to see a bigger difference.";
            ShowLesson("Two points, one orbit", result +
                "\n\nGravity speeds you up as you fall toward Earth. You slow down as you climb away.");
        }
        else ShowLesson(steps[page].Title, steps[page].Body);
    }

    private void DrawChecklist()
    {
        var actions = steps[page].Practice;
        var labels = new StringBuilder();
        int done = 0;
        foreach (var (action, label) in actions)
        {
            bool complete = completed.Contains(action);
            if (complete) done++;
            labels.Append(complete ? "<color=#7DEEB2>✓ " : "<color=#ADC1D6>○ ")
                .Append(label).Append("</color>    ");
        }
        watching = done < actions.Length;
        string status = watching ? "TRY IT" : "COMPLETE";
        practiceText.text = $"<color=#62EED8><b>{status}    {done}/{actions.Length}</b></color>\n{labels}";
    }
}
