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

    public void Initialize()
    {
        launcher = refs.instructionsButton?.GetComponentInChildren<TMP_Text>(true);
        Apply();
    }

    public void Apply()
    {
        if (refs.instructionsPanel) refs.instructionsPanel.SetActive(false);
        if (launcher) launcher.text = IsOpen ? "Minimize Tutorial" : "Open Tutorial";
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
