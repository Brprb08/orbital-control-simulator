using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

/// <summary>
/// Handles a UI button that toggles visibility for specific line types (Prediction, Origin, or Apogee/Perigee).
/// Integrates with LineVisibilityController and updates its visual state using color changes.
/// </summary>
[RequireComponent(typeof(Button))]
public class ToggleButton : MonoBehaviour
{
    private LineVisibilityController controller;
    private Button button;

    [Header("Line Type")]
    public LineVisibilityController.LineType lineType;

    private ScenarioChanges changes;

    internal void Initialize(LineVisibilityController lines, ScenarioChanges changes)
    {
        controller = lines;
        this.changes = changes;
        RefreshVisibility();
    }

    /// <summary>
    /// Initializes button references.
    /// </summary>
    void Awake()
    {
        button = GetComponent<Button>();
        button.onClick.AddListener(ToggleState);
    }

    // A collapsed panel can run Awake after the UI has already been wired.
    private void Start() => RefreshVisibility();

    /// <summary>
    /// Toggles the current visibility state for the assigned line type and updates the button color.
    /// </summary>
    public void ToggleState()
    {
        if (!controller) return;
        controller.SetLineVisibility(lineType, !controller.IsVisible(lineType));
        changes?.Modified();

        RefreshVisibility();

        if (EventSystem.current)
            EventSystem.current.SetSelectedGameObject(null);
    }

    /// <summary>
    /// Show the next action and tint the button according to current visibility.
    /// </summary>
    internal void RefreshVisibility()
    {
        if (!button) return;
        bool isOn = controller && controller.IsVisible(lineType);
        if (button.GetComponentInChildren<TMPro.TMP_Text>(true) is { } label)
        {
            label.text = lineType switch
            {
                LineVisibilityController.LineType.Prediction => isOn ? "Hide Trajectory" : "Show Trajectory",
                LineVisibilityController.LineType.Origin => isOn ? "Hide Origin" : "Show Origin",
                LineVisibilityController.LineType.ApogeePerigee => isOn ? "Hide Apo/Peri" : "Show Apo/Peri",
                _ => label.text
            };
        }
        FlightTheme.OverlayTint(button, isOn);
    }
}
