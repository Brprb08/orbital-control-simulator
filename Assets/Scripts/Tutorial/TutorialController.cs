using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using static RequirementType;

public class TutorialController : MonoBehaviour
{
    [SerializeField] private GameObject tutorialPanel;
    [SerializeField] private TMP_Text bodyText;
    [SerializeField] private TMP_Text practiceText;
    [SerializeField] private Button nextButton;
    [SerializeField] private Button backButton;
    [SerializeField] private Transform topicList;

    // Existing flight and placement controllers report successful actions here.
    public bool inTutorialMode = true;
    [System.NonSerialized] public bool hasSwitchedSatellites, hasSwitchedToEarthCam;
    [System.NonSerialized] public bool hasPositionBeenEnteredForSatellite, hasMassBeenEnteredForSatellite;
    [System.NonSerialized] public bool hasRadiusBeenEnteredForSatellite, hasSatelliteBeenPlaced;
    [System.NonSerialized] public bool hasAddVelocity, hasSetVelocity, hasChangedTimeScale;
    [System.NonSerialized] public bool hasAppliedThrust, hasSetupNode, hasPlacedNode;

    private SimContext ctx;
    private readonly TutorialProgress progress = new();
    private readonly TutorialStep[] steps = TutorialSequence.Default();
    private TMP_Text nextLabel;
    private Button topics;
    private int page;
    private bool browsing = true;
    private bool started;
    private bool watching;
    private bool rightSide;
    private Vector2 otherPosition = new(404, 171);

    // Preserve the user's drag position independently in each workspace.
    public void SetRightSide(bool active)
    {
        if (!tutorialPanel || active == rightSide) return;
        var rect = (RectTransform)tutorialPanel.transform;
        (rect.anchoredPosition, otherPosition) = (otherPosition, rect.anchoredPosition);
        rightSide = active;
    }

    public bool IsOpen => tutorialPanel && tutorialPanel.activeInHierarchy;

    public void Initialize(SimContext context)
    {
        ctx = context;
        if (IsOpen) OpenTutorial();
    }

    // Build the topic links once, on first use. No controls are recreated on page changes.
    private void BuildNavigation()
    {
        nextLabel = nextButton.GetComponentInChildren<TMP_Text>(true);
        nextButton.onClick.AddListener(OnNextClicked);
        backButton.onClick.AddListener(() => ShowPage(page - 1));

        topics = Instantiate(backButton, backButton.transform.parent);
        topics.name = "Topics";
        ((RectTransform)topics.transform).anchoredPosition = new Vector2(-165, -179);
        topics.GetComponentInChildren<TMP_Text>(true).text = "Topics";
        topics.onClick.AddListener(ShowTopics);

        int number = 0;
        for (int i = 0; i < steps.Length; i++)
        {
            if (i > 0 && steps[i].Topic == steps[i - 1].Topic) continue;
            int first = i;
            var link = Instantiate(backButton, topicList);
            link.name = steps[i].Topic;
            var label = link.GetComponentInChildren<TMP_Text>(true);
            label.alignment = TextAlignmentOptions.MidlineLeft;
            label.margin = new Vector4(16, 0, 12, 0);
            label.text = $"<color=#78D8F4>{++number:00}</color>     {steps[i].Topic}";
            link.onClick.AddListener(() => ShowPage(first));
        }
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
        if (!topics) BuildNavigation();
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

    private void ShowTopics()
    {
        browsing = true;
        watching = false;
        topicList.gameObject.SetActive(true);
        topics.gameObject.SetActive(false);
        backButton.gameObject.SetActive(false);
        practiceText.gameObject.SetActive(false);
        bodyText.text = "<size=26><b>Flight tutorial</b></size>\n" +
            "<color=#B9CDDD>Pick a topic. Drag the guide to move it.</color>";
        nextLabel.text = started ? "Resume" : "Start";
    }

    private void ShowPage(int index)
    {
        page = index;
        if (!started)
        {
            progress.Reset();
            hasSwitchedSatellites = hasSwitchedToEarthCam = hasChangedTimeScale = false;
            hasPositionBeenEnteredForSatellite = hasMassBeenEnteredForSatellite = false;
            hasRadiusBeenEnteredForSatellite = hasSatelliteBeenPlaced = false;
            hasAddVelocity = hasSetVelocity = hasAppliedThrust = hasSetupNode = hasPlacedNode = false;
            started = true;
        }
        browsing = false;
        topicList.gameObject.SetActive(false);
        topics.gameObject.SetActive(true);
        backButton.gameObject.SetActive(true);
        backButton.interactable = page > 0;

        var step = steps[page];
        bodyText.text = $"<color=#77D5F5><b>{page + 1:00} / {steps.Length}     {step.Topic}</b></color>\n" +
            $"<size=26><b>{step.Title}</b></size>\n\n{step.Body}";
        watching = step.Practice.Length > 0;
        practiceText.gameObject.SetActive(true);
        if (watching) DrawPractice();
        else
        {
            practiceText.text = $"<b>FLIGHT TIP</b>\n<color=#C8D8E5>{step.Tip}</color>";
            nextLabel.text = page == steps.Length - 1 ? "Finish" : "Next";
        }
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

    private void LateUpdate()
    {
        if (!watching || !IsOpen || ctx == null) return;

        bool changed = false;
        foreach (var (action, _) in steps[page].Practice)
            if (!progress.Done(action))
                changed |= progress.Record(action, Observed(action));
        if (changed) DrawPractice();
    }

    private bool Observed(RequirementType action) => action switch
    {
        SwitchSatelliteTrack => hasSwitchedSatellites,
        SwitchToEarthCam => hasSwitchedToEarthCam,
        ChangedTimeScale => hasChangedTimeScale,
        EnterPosition => hasPositionBeenEnteredForSatellite,
        EnterMass => hasMassBeenEnteredForSatellite,
        EnterRadius => hasRadiusBeenEnteredForSatellite,
        PlaceSatellite => hasSatelliteBeenPlaced,
        AddVelocity => hasAddVelocity,
        SetVelocity => hasSetVelocity,
        Engine => ctx.UIRoot.References.engine.enginePanel.activeInHierarchy,
        ApplyThrust => hasAppliedThrust,
        ClickSetupForNode => hasSetupNode,
        PlaceManeuverNode => hasPlacedNode,
        Rendezvous => ctx.UIRoot.FlightUI.Rendezvous.IsModeActive,
        Target => ctx.UIRoot.FlightUI.Rendezvous.TargetBody != null,
        _ => TutorialProgress.CameraAction(action, ctx.CameraMovement)
    };

    private void DrawPractice()
    {
        var actions = steps[page].Practice;
        var labels = new StringBuilder();
        int done = 0;
        foreach (var (action, label) in actions)
        {
            bool complete = progress.Done(action);
            if (complete) done++;
            labels.Append(complete ? "<color=#75E5B5>[x] " : "<color=#C8D8E5>[ ] ")
                .Append(label).Append("</color>    ");
        }

        watching = done < actions.Length;
        string status = watching ? "TRY IT" : "COMPLETE";
        practiceText.text = $"<b>{status}    {done}/{actions.Length}</b>\n{labels}";
        nextLabel.text = watching ? "Skip step" : "Next";
    }
}
