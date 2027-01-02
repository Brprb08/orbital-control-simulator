using TMPro;
using UnityEngine;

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

    // The guide can be dragged independently in each workspace. Leave room
    // for the orbit preview, the flight tools or the pair of encounter panels.
    internal enum Dock { Left, Flight, Rendezvous, Launch }
    private readonly Vector2[] offsets = new Vector2[4];
    private (Dock dock, Vector2 canvas, int width, float height) layout;
    private Vector2 lastPlacement;
    private Vector2? originalReadout;

    internal void FitGuide(RectTransform hud, Dock dock, RectTransform readout)
    {
        if (!IsOpen)
        {
            RestoreReadout(readout);
            if (layout.canvas != Vector2.zero) Remember();
            return;
        }

        var rect = (RectTransform)refs.tutorialPanel.transform;
        var key = (dock, hud.rect.size, Screen.width, rect.rect.height);
        if (layout == key) return;
        if (layout.canvas != Vector2.zero) Remember();

        if (dock != Dock.Launch) RestoreReadout(readout);
        else if (readout) originalReadout ??= readout.anchoredPosition;

        var canvas = hud.rect;
        float zoom = Mathf.Clamp(.69f * canvas.width / Mathf.Max(Screen.width, 1), 1, 1.32f);
        float top = canvas.yMax - 86;
        float h = rect.rect.height;
        if (dock == Dock.Launch && readout)
        {
            // The readout's surface extends beyond its text block. Stack them
            // under the toolbar as a unit, including in a short 16:9 viewport.
            float block = readout.rect.height + 37;
            zoom = Mathf.Min(zoom, (canvas.height - 86 - block - 26) / h);
            var home = originalReadout.Value;
            float y = Mathf.Min(home.y, top - h * zoom - 10 - block * .5f + 3.5f);
            readout.anchoredPosition = new Vector2(home.x, y);
        }
        else if (dock == Dock.Flight || dock == Dock.Rendezvous)
            zoom = Mathf.Min(zoom, (top - 24) / h);

        rect.localScale = Vector3.one * zoom;
        Vector2 half = rect.rect.size * (.5f * zoom);
        // Satellite tools start at x = 667. The two rendezvous panels
        // leave the upper center free even with their settings expanded.
        float x = dock switch
        {
            Dock.Flight => 640 - half.x,
            Dock.Rendezvous => 0,
            _ => -920 + half.x
        };
        Vector2 to = new Vector2(x, top - half.y) + offsets[(int)dock];
        to.x = Mathf.Clamp(to.x, canvas.xMin + half.x, canvas.xMax - half.x);
        to.y = Mathf.Clamp(to.y, canvas.yMin + half.y + 86, top - half.y);
        rect.anchoredPosition = lastPlacement = to;
        layout = key;
    }

    private void Remember()
    {
        var position = ((RectTransform)refs.tutorialPanel.transform).anchoredPosition;
        offsets[(int)layout.dock] += position - lastPlacement;
        layout = default;
    }

    private void RestoreReadout(RectTransform readout)
    {
        if (!originalReadout.HasValue) return;
        if (readout) readout.anchoredPosition = originalReadout.Value;
        originalReadout = null;
    }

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
