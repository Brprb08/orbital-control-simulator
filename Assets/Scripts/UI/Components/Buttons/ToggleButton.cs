using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

[RequireComponent(typeof(Button))]
/// <summary>
/// Handles a UI button that toggles visibility for specific line types (Prediction, Origin, or Apogee/Perigee).
/// Integrates with LineVisibilityController and updates its visual state using color changes.
/// </summary>
public class ToggleButton : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private LineVisibilityController controller; // Assigned in Inspector when possible
    private Button button;

    [Header("Button Colors")]
    [SerializeField] private string activeColorHex = "#2A4E6C";
    [SerializeField] private string inactiveColorHex = "#1B2735";

    [Header("Line Type")]
    public LineVisibilityController.LineType lineType;

    private bool isOn;
    private SimContext ctx;

    /// <summary>
    /// Injects the simulation context used for resolving the line visibility controller.
    /// </summary>
    public void Initialize(SimContext ctx) => this.ctx = ctx;

    /// <summary>
    /// Initializes button references.
    /// </summary>
    void Awake()
    {
        button = GetComponent<Button>();
        button.onClick.AddListener(ToggleState);
    }

    /// <summary>
    /// Resolves controller reference and sets initial button color state.
    /// </summary>
    void Start()
    {
        EnsureController();
        RefreshVisibility();
    }

    /// <summary>
    /// Ensures that a valid LineVisibilityController reference exists, resolving through context or fallback lookup.
    /// </summary>
    private void EnsureController()
    {
        if (controller != null) return;

        if (ctx != null) controller = ctx.LineVisibilityController;

#if UNITY_2023_1_OR_NEWER
        if (controller == null) controller = FindFirstObjectByType<LineVisibilityController>();
#else
        if (controller == null) controller = FindObjectOfType<LineVisibilityController>();
#endif

        if (controller == null)
            Debug.LogError($"[{nameof(ToggleButton)}] No {nameof(LineVisibilityController)} found.");
    }

    /// <summary>
    /// Toggles the current visibility state for the assigned line type and updates the button color.
    /// </summary>
    public void ToggleState()
    {
        isOn = !isOn;
        ctx?.Scenarios?.Modified();
        if (controller != null)
            controller.SetLineVisibility(lineType, isOn);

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
        if (controller) isOn = controller.GetInitialLineState(lineType);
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
        ApplyOverlayTint(button, isOn);
    }

    internal void ApplyOverlayTint(Button target, bool useDefaultTint)
    {
        if (!target) return;
        // Vectors can initialize before the collapsed overlay buttons have run Awake.
        if (!ColorUtility.TryParseHtmlString(useDefaultTint ? activeColorHex : inactiveColorHex, out var tint))
            tint = useDefaultTint ? Color.gray : Color.white;
        var colors = target.colors;
        colors.normalColor = tint;
        colors.highlightedColor = colors.normalColor;
        colors.selectedColor = colors.normalColor;
        target.colors = colors;
    }
}
