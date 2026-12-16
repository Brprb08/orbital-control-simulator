using UnityEngine;
using UnityEngine.UI;
using TMPro;
using System;
using System.Globalization;
using System.Text;

public partial class ManeuverNodeUIController : MonoBehaviour
{
    private bool insufficientFuel;
    private string baseFeedback = "";

    public void SetInsufficientFuelWarning(bool insufficient)
    {
        if (insufficientFuel == insufficient) return;
        insufficientFuel = insufficient;
        SetManeuverFeedback(baseFeedback);
    }
    [Header("Node UI")]
    public Slider nodeTimeSlider;
    public TMP_Dropdown burnDropdown;
    public Button placeNodeButton;
    public Button removeNodeButton;
    public Button setupNodeButton;

    [Header("Burn Tuning UI")]
    public Slider burnDurationSlider;
    public Slider thrustScaleSlider;
    public TMP_Text burnDurationLabel;
    public TMP_Text thrustScaleLabel;
    [SerializeField] private TMP_Text maneuverFeedbackText;

    [Header("Exact Input UI (Optional)")]
    [SerializeField] private TMP_InputField nodeTimeInputField;
    [SerializeField] private TMP_InputField burnDurationInputField;
    [SerializeField] private TMP_InputField thrustScaleInputField;

    [Header("Exact Input Step Buttons (Optional)")]
    [SerializeField] private Button nodeTimeDecreaseButton;
    [SerializeField] private Button nodeTimeIncreaseButton;
    [SerializeField] private Button burnDurationDecreaseButton;
    [SerializeField] private Button burnDurationIncreaseButton;
    [SerializeField] private Button thrustScaleDecreaseButton;
    [SerializeField] private Button thrustScaleIncreaseButton;

    [Header("Burn Duration Settings")]
    [SerializeField] private float minBurnDuration = 1f;
    [SerializeField] private float maxBurnDuration = 120f;
    [SerializeField] private float burnDurationStep = 0.01f;

    [Header("Thrust Scale Settings")]
    [SerializeField] private float minThrustScale = 0.1f;
    [SerializeField] private float maxThrustScale = 3f;
    [SerializeField] private float thrustScaleStep = 0.01f;

    [Header("UX Settings")]
    [SerializeField] private float sliderUpdateMinInterval = 0.02f;
    [SerializeField] private float stepButtonInitialDelay = 0.3f;
    [SerializeField] private float stepButtonRepeatInterval = 0.1f;
    [SerializeField] private float stepButtonFastRepeatInterval = 0.04f;
    [SerializeField] private float stepButtonAccelerationDelay = 0.8f;
    [SerializeField] private string setupNodePreviewMessage = "Set maneuver timing and thrust, then place node.";
    [SerializeField] private string setupNodeFinalizedMessage = "Node queued. Use Add Next Node to plan another burn, or Remove Node to clear it.";
    [SerializeField] private string previewHorizonLimitMessage = "Preview is approximate beyond 48 hours.";
    [SerializeField] private string noTrackedBodyMessage = "Track a satellite before setting up a maneuver.";
    [SerializeField] private string burnInProgressMessage = "Burn in progress. Maneuver controls are locked.";
    [SerializeField] private string nodeSnapshotUnavailableMessage = "Orbit preview is still loading. Try setup again in a moment.";

    private bool allowNodeSlider = true;
    private float nextNodeSliderAllowed;
    private bool setupButtonResolved;
    private float nodeTimeSampleDelta;
    private string originalSetupLabel;
    private string originalRemoveLabel;

    private NumericControlBinding nodeTimeControl;
    private NumericControlBinding burnDurationControl;
    private NumericControlBinding thrustScaleControl;

    private const int TimeDecimalPlaces = 2;
    private const int BurnDurationDecimalPlaces = 2;
    private const int ThrustScaleDecimalPlaces = 3;

    public float BurnDuration { get; private set; }
    public float ThrustScale { get; private set; }

    public event Action<float> NodeTimeSliderChanged;
    public event Action<float> BurnDurationChanged;
    public event Action<float> ThrustScaleChanged;

    public void Initialize(float defaultBurnDuration, float defaultThrustScale, bool allowNodeSlider)
    {
        this.allowNodeSlider = allowNodeSlider;
        nodeTimeSampleDelta = 0f;

        PopulateBurnDropdown();
        SetupControls(defaultBurnDuration, defaultThrustScale);

        if (placeNodeButton != null)
            placeNodeButton.interactable = false;

        if (removeNodeButton != null)
            removeNodeButton.interactable = false;

        SetBurnTuningInteractable(false);
        SetNodeTimeSliderInteractable(false);
        SetSetupNodeButtonInteractable(true);
        ClearManeuverFeedback();
    }

    public void Dispose()
    {
        nodeTimeControl?.Dispose();
        burnDurationControl?.Dispose();
        thrustScaleControl?.Dispose();
    }

    private void PopulateBurnDropdown()
    {
        if (burnDropdown == null)
            return;

        burnDropdown.ClearOptions();

        var burnOptions = Enum.GetValues(typeof(BurnType));
        foreach (BurnType t in burnOptions)
            burnDropdown.options.Add(new TMP_Dropdown.OptionData(t.ToDisplayName()));
    }

    public BurnType GetBurnChoice()
    {
        if (burnDropdown == null)
            return BurnType.Prograde;

        return BurnTypeExtensions.FromDropdownIndex(burnDropdown.value);
    }

    private void SetupControls(float defaultBurnDuration, float defaultThrustScale)
    {
        nodeTimeControl = new NumericControlBinding(
            slider: nodeTimeSlider,
            input: nodeTimeInputField,
            decreaseButton: nodeTimeDecreaseButton,
            increaseButton: nodeTimeIncreaseButton,
            label: null,
            decimals: TimeDecimalPlaces,
            suffix: string.Empty,
            stepProvider: () => 1f,
            inputToSlider: SecondsToNodeIndex,
            sliderToInput: NodeIndexToSeconds,
            quantize: seconds => QuantizeTimeSeconds(seconds, GetNodeTimeSampleDelta()),
            canEdit: () => allowNodeSlider,
            configureStepButton: ConfigureStepButton,
            onValueChanged: HandleNodeTimeControlChanged);
        nodeTimeControl.Initialize(0f, 0f, 1f, startInteractable: false, clearInput: true);

        burnDurationControl = new NumericControlBinding(
            slider: burnDurationSlider,
            input: burnDurationInputField,
            decreaseButton: burnDurationDecreaseButton,
            increaseButton: burnDurationIncreaseButton,
            label: burnDurationLabel,
            decimals: BurnDurationDecimalPlaces,
            suffix: " s",
            stepProvider: GetBurnDurationStep,
            inputToSlider: value => value,
            sliderToInput: value => value,
            quantize: QuantizeBurnDuration,
            canEdit: null,
            configureStepButton: ConfigureStepButton,
            onValueChanged: OnBurnDurationControlChanged);
        BurnDuration = Mathf.Clamp(defaultBurnDuration, minBurnDuration, maxBurnDuration);
        burnDurationControl.Initialize(BurnDuration, minBurnDuration, maxBurnDuration, startInteractable: true, clearInput: false);

        thrustScaleControl = new NumericControlBinding(
            slider: thrustScaleSlider,
            input: thrustScaleInputField,
            decreaseButton: thrustScaleDecreaseButton,
            increaseButton: thrustScaleIncreaseButton,
            label: thrustScaleLabel,
            decimals: ThrustScaleDecimalPlaces,
            suffix: "x",
            stepProvider: GetThrustScaleStep,
            inputToSlider: value => value,
            sliderToInput: value => value,
            quantize: QuantizeThrustScale,
            canEdit: null,
            configureStepButton: ConfigureStepButton,
            onValueChanged: OnThrustScaleControlChanged);
        ThrustScale = Mathf.Clamp(defaultThrustScale, minThrustScale, maxThrustScale);
        thrustScaleControl.Initialize(ThrustScale, minThrustScale, maxThrustScale, startInteractable: true, clearInput: false);
    }

    public void SetupNodeSlider(ManeuverNode node)
    {
        if (!allowNodeSlider || node == null || nodeTimeSlider == null)
            return;

        var trajectory = node.trajectorySnapshot;
        if (trajectory == null || trajectory.Count < 2)
            return;

        float dt = Mathf.Max(1e-5f, node.snapshotDeltaTime);
        float floatIndex = (float)((node.burnTime - node.snapshotStartTime) / dt);
        nodeTimeSampleDelta = dt;

        nodeTimeControl.Initialize(
            value: Mathf.Clamp(floatIndex, 0f, trajectory.Count - 1),
            min: 0f,
            max: trajectory.Count - 1,
            startInteractable: true,
            clearInput: false);
    }

    public void SetNodeSliderValueWithoutNotify(float value)
    {
        nodeTimeControl?.SetValueWithoutNotify(value);
    }

    public void SetThrustScaleWithoutNotify(float value)
    {
        ThrustScale = value;
        thrustScaleControl?.SetValueWithoutNotify(value, expandSliderRange: true);
    }

    public void SetEditingEnabled(bool enabled)
    {
        SetNodeTimeSliderInteractable(enabled);
        SetBurnTuningInteractable(enabled);

        if (placeNodeButton != null)
            placeNodeButton.interactable = enabled;

        if (removeNodeButton != null)
            removeNodeButton.interactable = true;
    }

    public void ResetEditingUI()
    {
        nodeTimeControl?.Reset(clearInput: true);
        nodeTimeSampleDelta = 0f;

        SetBurnTuningInteractable(false);

        if (placeNodeButton != null)
            placeNodeButton.interactable = false;

        if (removeNodeButton != null)
            removeNodeButton.interactable = false;
    }

    public void SetSetupNodeButtonInteractable(bool active)
    {
        SetSetupNodeButtonState(active, blockedByExistingNode: false);
    }

    public void SetSetupNodeButtonState(bool active, bool blockedByExistingNode)
    {
        Button button = ResolveSetupNodeButton();

        if (button != null)
        {
            button.interactable = active;

            // Clear keyboard/controller focus so the button cannot look selected
            // after transitioning into a blocked state.
            if (!active && UnityEngine.EventSystems.EventSystem.current != null &&
                UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject == button.gameObject)
            {
                UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);
            }
        }
    }

    public void SetManualSequenceState(int count, bool editingDraft)
    {
        Button setup = ResolveSetupNodeButton();
        TMP_Text setupLabel = setup != null ? setup.GetComponentInChildren<TMP_Text>() : null;
        TMP_Text removeLabel = removeNodeButton != null ? removeNodeButton.GetComponentInChildren<TMP_Text>() : null;
        if (setupLabel != null)
        {
            originalSetupLabel ??= setupLabel.text;
            setupLabel.text = count >= ManeuverNodeManager.MaxManualNodes
                ? editingDraft ? "4th Node Draft" : "4 Nodes Queued"
                : count > 0 && !editingDraft ? "Add Next Node" : originalSetupLabel;
        }
        if (removeLabel != null)
        {
            originalRemoveLabel ??= removeLabel.text;
            removeLabel.text = count > 1 ? "Clear Plan" : originalRemoveLabel;
        }
    }

    public void SetNodeTimeSliderInteractable(bool active)
    {
        nodeTimeControl?.SetInteractable(active);
    }

    public void SetPlaceButtonInteractable(bool active)
    {
        if (placeNodeButton != null)
            placeNodeButton.interactable = active;
    }

    public void SetBurnTuningInteractable(bool interactable)
    {
        burnDurationControl?.SetInteractable(interactable);
        thrustScaleControl?.SetInteractable(interactable);
    }

    private void HandleNodeTimeControlChanged(float sliderValue)
    {
        if (Time.unscaledTime < nextNodeSliderAllowed)
            return;

        nextNodeSliderAllowed = Time.unscaledTime + sliderUpdateMinInterval;
        NodeTimeSliderChanged?.Invoke(sliderValue);
    }

    private void OnBurnDurationControlChanged(float value)
    {
        BurnDuration = value;
        BurnDurationChanged?.Invoke(BurnDuration);
    }

    private void OnThrustScaleControlChanged(float value)
    {
        ThrustScale = value;
        ThrustScaleChanged?.Invoke(ThrustScale);
    }

    private float SecondsToNodeIndex(float seconds)
    {
        float sampleDt = GetNodeTimeSampleDelta();
        if (sampleDt <= 0f)
            return nodeTimeSlider != null ? nodeTimeSlider.value : 0f;

        return seconds / sampleDt;
    }

    private float NodeIndexToSeconds(float index)
    {
        return index * GetNodeTimeSampleDelta();
    }

    private float GetNodeTimeSampleDelta()
    {
        return Mathf.Max(0f, nodeTimeSampleDelta);
    }

    private float GetBurnDurationStep()
    {
        return Mathf.Max(BodyRuntimeCoordinator.BaseSimulationStep, burnDurationStep);
    }

    private float GetThrustScaleStep()
    {
        float minStep = 1f / Mathf.Pow(10f, ThrustScaleDecimalPlaces);
        return Mathf.Max(minStep, thrustScaleStep);
    }

    private void ConfigureStepButton(Button button, Action action)
    {
        if (button == null || action == null)
            return;

        // Replace the click event entirely so old inspector-wired listeners
        // cannot double-fire alongside the hold-repeat handler.
        button.onClick = new Button.ButtonClickedEvent();

        HoldRepeatButton repeatButton = button.GetComponent<HoldRepeatButton>();
        if (repeatButton == null)
            repeatButton = button.gameObject.AddComponent<HoldRepeatButton>();

        repeatButton.SetTiming(
            stepButtonInitialDelay,
            stepButtonRepeatInterval,
            stepButtonFastRepeatInterval,
            stepButtonAccelerationDelay
        );
        repeatButton.Configure(action);
    }

    private static bool TryParseFloat(string value, out float parsed)
    {
        parsed = 0f;

        if (string.IsNullOrWhiteSpace(value))
            return false;

        return float.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) ||
               float.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out parsed);
    }

    private static float QuantizeTimeSeconds(float seconds, float step)
    {
        if (step <= 0f)
            return seconds;

        // Match the upward rounding used when the manager finalizes a burn schedule.
        return Mathf.Ceil(seconds / step) * step;
    }

    private static float QuantizeBurnDuration(float seconds)
    {
        float step = Mathf.Max(1e-5f, BodyRuntimeCoordinator.BaseSimulationStep);
        return Mathf.Ceil(seconds / step) * step;
    }

    private static float QuantizeThrustScale(float scale)
    {
        float multiplier = Mathf.Pow(10f, ThrustScaleDecimalPlaces);
        return Mathf.Round(scale * multiplier) / multiplier;
    }

    private static char ValidateDecimalCharacter(string text, int charIndex, char addedChar, int maxDecimals)
    {
        if (char.IsControl(addedChar))
            return addedChar;

        if (char.IsDigit(addedChar))
        {
            string decimalSeparator = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;
            char separator = decimalSeparator.Length > 0 ? decimalSeparator[0] : '.';
            int separatorIndex = text.IndexOf(separator);
            if (separatorIndex < 0)
                separatorIndex = text.IndexOf('.');

            if (separatorIndex >= 0 && charIndex > separatorIndex)
            {
                int decimalsExisting = text.Length - separatorIndex - 1;
                if (decimalsExisting >= maxDecimals)
                    return '\0';
            }

            return addedChar;
        }

        if (addedChar == '.' || addedChar == ',')
        {
            if (text.Contains(".") || text.Contains(","))
                return '\0';

            return CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator[0];
        }

        return '\0';
    }

    private static string FormatFixedDecimals(float value, int decimals)
    {
        var builder = new StringBuilder("0");
        if (decimals > 0)
        {
            builder.Append('.');
            builder.Append('0', decimals);
        }

        return value.ToString(builder.ToString(), CultureInfo.InvariantCulture);
    }

    private Button ResolveSetupNodeButton()
    {
        if (setupButtonResolved)
            return setupNodeButton;

        setupButtonResolved = true;
        if (setupNodeButton != null)
            return setupNodeButton;

        Button[] buttons = GetComponentsInChildren<Button>(true);
        for (int i = 0; i < buttons.Length; i++)
        {
            Button candidate = buttons[i];
            if (candidate == null || candidate == placeNodeButton || candidate == removeNodeButton)
                continue;

            TMP_Text label = candidate.GetComponentInChildren<TMP_Text>(true);
            if (label == null)
                continue;

            string text = label.text;
            if (string.IsNullOrWhiteSpace(text))
                continue;

            text = text.Trim().ToLowerInvariant();
            if (text.Contains("setup"))
            {
                setupNodeButton = candidate;
                break;
            }
        }

        return setupNodeButton;
    }

    public void ShowPreviewManeuverFeedback(bool laterNode = false)
    {
        SetManeuverFeedback(laterNode
            ? "Set the next burn on the projected path after queued burns. The path may change during flight."
            : setupNodePreviewMessage);
    }

    public void ShowFinalizedManeuverFeedback(int count = 1)
    {
        SetManeuverFeedback(count >= ManeuverNodeManager.MaxManualNodes
            ? "Four nodes queued. The plan is full; Clear Plan removes the sequence."
            : count > 1
            ? $"{count} nodes queued. Use Add Next Node for another burn, or Clear Plan to remove the sequence."
            : setupNodeFinalizedMessage);
    }

    public void ShowManualNodeLimitFeedback(int maxNodes)
    {
        SetManeuverFeedback($"Up to {maxNodes} maneuver nodes can be queued at once.");
    }

    public void ShowPreviewHorizonLimitFeedback()
    {
        SetManeuverFeedback(previewHorizonLimitMessage);
    }

    public void ShowNoTrackedBodyFeedback()
    {
        SetManeuverFeedback(noTrackedBodyMessage);
    }

    public void ShowBurnInProgressFeedback()
    {
        SetManeuverFeedback(burnInProgressMessage);
    }

    public void ShowNodeSnapshotUnavailableFeedback()
    {
        SetManeuverFeedback(nodeSnapshotUnavailableMessage);
    }

    public void ShowThrustTimeScaleLimitFeedback(string message)
    {
        SetManeuverFeedback(message);
    }

    public void ClearManeuverFeedback()
    {
        SetManeuverFeedback(string.Empty);
    }

    private void SetManeuverFeedback(string message)
    {
        baseFeedback = message ?? string.Empty;
        if (maneuverFeedbackText != null)
            maneuverFeedbackText.text = baseFeedback + (insufficientFuel
                ? "\nInsufficient fuel for the full burn. Preview includes early thrust cutoff." : "");
    }

}
