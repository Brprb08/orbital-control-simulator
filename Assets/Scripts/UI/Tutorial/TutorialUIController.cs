using TMPro;

public class TutorialUIController
{
    private readonly UIReferences.Tutorial refs;
    private readonly TutorialController tutorialController;

    public TutorialUIController(UIReferences.Tutorial refs, TutorialController tutorialController)
    {
        this.refs = refs;
        this.tutorialController = tutorialController;
    }

    private TMP_Text launcher;

    private bool mission;

    public void Initialize(bool inMission = false)
    {
        mission = inMission;
        launcher = refs.instructionsButton?.GetComponentInChildren<TMP_Text>(true);
        Apply();
    }

    public void Apply()
    {
        if (launcher) launcher.text = mission ? "Controls" : IsOpen ? "Hide tutorial" : "Tutorial";
    }

    private bool IsOpen => tutorialController ? tutorialController.IsOpen :
        refs.tutorialPanel && refs.tutorialPanel.activeInHierarchy;

    public void ToggleTutorial() => SetOpen(!IsOpen);
    public void OpenTutorial() => SetOpen(true);
    public void MinimizeTutorial() => SetOpen(false);

    private void SetOpen(bool open)
    {
        if (tutorialController)
        {
            if (open) tutorialController.OpenTutorial();
            else tutorialController.MinimizeTutorial();
        }
        else if (refs.tutorialPanel) refs.tutorialPanel.SetActive(open);

        Apply();
    }

    public void SkipTutorial()
    {
        if (tutorialController) tutorialController.SkipTutorial();
        else SetOpen(false);
    }
}
