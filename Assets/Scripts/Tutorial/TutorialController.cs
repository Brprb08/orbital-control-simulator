using System.Collections.Generic;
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

    [SerializeField] internal bool inTutorialMode = true;
    private SimContext ctx;
    private FreeCamera freeCamera;
    private readonly HashSet<RequirementType> completed = new();
    private readonly TutorialStep[] steps = TutorialSequence.Default();
    private TMP_Text nextLabel;
    private Button topics;
    private int page;
    private bool browsing = true;
    private bool started;
    private bool watching;

    public bool IsOpen => tutorialPanel && tutorialPanel.activeInHierarchy;

    internal void Initialize(SimContext context, FreeCamera freeCamera)
    {
        ctx = context;
        this.freeCamera = freeCamera;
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
            completed.Clear();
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

    // A flight action can be completed on an earlier page or while the guide is minimized.
    internal void Record(RequirementType action)
    {
        if (!started || !inTutorialMode || !completed.Add(action)) return;
        if (watching && IsOpen) DrawPractice();
    }

    private void LateUpdate()
    {
        if (!watching || !IsOpen || ctx == null) return;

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

    private void DrawPractice()
    {
        var actions = steps[page].Practice;
        var labels = new StringBuilder();
        int done = 0;
        foreach (var (action, label) in actions)
        {
            bool complete = completed.Contains(action);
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
