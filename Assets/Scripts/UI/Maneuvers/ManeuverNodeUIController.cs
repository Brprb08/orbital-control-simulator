using UnityEngine;
using UnityEngine.UI;
using TMPro;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

public partial class ManeuverNodeUIController : MonoBehaviour
{
    private bool insufficientFuel;
    private int offAxisTenths;
    private string turnWarning;
    private string uploadHint;
    private string baseFeedback = "";

    internal void SetBurnWarnings(ManeuverNode node, string upload = null)
    {
        bool insufficient = node != null && node.insufficientPropellant;
        int tenths = node == null || node.isFinalized ? 0 : (int)Math.Round(node.ignitionErrorDegrees * 10);
        if (node == null || node.isFinalized) upload = null;
        if (insufficientFuel == insufficient && offAxisTenths == tenths && upload == uploadHint) return;
        uploadHint = upload;
        insufficientFuel = insufficient;
        offAxisTenths = tenths;
        turnWarning = tenths > 0 ? TurnWarning(node) : null;
        SetManeuverFeedback(baseFeedback);
    }

    internal static string TurnWarning(ManeuverNode burn)
    {
        var attitude = burn.targetBody.GetComponent<AttitudeController>();
        double rate = attitude ? attitude.maxSlewRateDegPerSec : 0;
        string advice = rate > 0 ? $"Allow {Math.Ceiling(180 / rate):N0} s for a full turn." : "Slew rate is zero.";
        return $"<color=#FFC166>{burn.ignitionErrorDegrees:0.#}° off at ignition. {advice}</color>";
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
    [SerializeField] private TMP_Text timeLabel;
    [SerializeField] private TMP_Text panelHeading;
    [SerializeField] private Button centerPerigee, centerApogee;
    [SerializeField] private GameObject feedbackPanel;
    [SerializeField] private TMP_Text maneuverFeedbackText;
    [SerializeField] private TMP_Text burnTimeline;
    [SerializeField] private RectTransform maneuverPanel, draftSettings, scheduledBurns;
    [SerializeField] private TMP_Text burnPrompt;
    private string planningHint;
    internal bool TimelineVisible => visibleBurns > 0 && burnTimeline && burnTimeline.isActiveAndEnabled;

    private readonly (bool vector, BurnType direction, double seconds, double duration, double dv, bool limited)[] timelineRows =
        new (bool, BurnType, double, double, double, bool)[ManeuverNodeManager.MaxManualNodes];
    private readonly StringBuilder timelineText = new(640);
    private int visibleBurns;
    private bool showingActiveBurn;
    private ManeuverNode promptNode;
    private int displayedAngle;
    private bool displayedFiring;
    private int displayedCount;
    private int displayedIgnition;
    private float nextPointingReadout;

    private void RefreshPointing(ManeuverNode node, double now, bool firing, int count)
    {
        if (!burnPrompt || !burnPrompt.isActiveAndEnabled || !node.targetBody) return;
        bool changed = promptNode != node || displayedFiring != firing || count != displayedCount;
        if (!changed && Time.unscaledTime < nextPointingReadout) return;
        nextPointingReadout = Time.unscaledTime + .1f;
        var body = node.targetBody;
        int error = -1;
        if (ScheduledBurn.ControlsAttitude(node, now))
        {
            var target = BurnAxis.Target(node, body.state.position, body.state.velocity).ToVector3();
            error = Mathf.RoundToInt(10 * Vector3.Angle(body.transform.forward, target));
        }
        int ignition = (int)Math.Round(10 * node.ignitionErrorDegrees);
        if (!changed && displayedAngle == error && displayedIgnition == ignition) return;
        promptNode = node;
        displayedAngle = error;
        displayedIgnition = ignition;
        displayedCount = count;
        displayedFiring = firing;
        string caption = error < 0 ? PlanCaption(count) : error == 0 ? "Auto · Aligned" :
            $"Auto · {error / 10f:0.#}° off";
        if (firing)
            caption = error > 0 ? $"<color=#FFC166>Firing · {error / 10f:0.#}° off</color>" : "Firing · Aligned";
        else if (ignition > 0)
            caption += $"\n<color=#FFC166>{ignition / 10f:0.#}° at ignition</color>";
        burnPrompt.text = caption;
    }

    public void UpdateTimeline(Queue<ManeuverNode> plan, double now, bool firing)
    {
        if (!burnTimeline) return;
        if (plan == null || plan.Count == 0 || !plan.Peek().isFinalized)
        {
            if (visibleBurns > 0) burnTimeline.text = string.Empty;
            if (scheduledBurns) UIHelpers.SetActive(scheduledBurns.gameObject, false);
            visibleBurns = 0;
            promptNode = null;
            return;
        }

        int count = 0;
        bool changed = showingActiveBurn != firing;
        foreach (var node in plan) Read(node);
        RefreshPointing(plan.Peek(), now, firing, count);
        if (!changed && visibleBurns == count) return;
        if (scheduledBurns && count != visibleBurns)
        {
            UIHelpers.SetActive(scheduledBurns.gameObject, true);
            scheduledBurns.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, 46 + 22 * count);
        }
        visibleBurns = count;
        showingActiveBurn = firing;

        timelineText.Clear().Append("<b><color=#67D5F0>BURN PLAN<pos=158>START IN<pos=271>SEC<pos=350>Δv m/s</color></b>");
        for (int i = 0; i < count; i++)
        {
            var row = timelineRows[i];
            bool active = i == 0 && firing;
            timelineText.Append('\n').Append(i == 0 ? "<color=#77E6AE>" : "<color=#EDF4FA>")
                .Append(i + 1).Append("  ").Append(row.vector ? "Vector" : row.direction.ToDisplayName())
                .Append("<pos=158>").Append(active ? "FIRING" : UIHelpers.FormatCountdown(row.seconds))
                .Append("<pos=271>").Append(row.duration.ToString("0.###", CultureInfo.InvariantCulture))
                .Append("<pos=350>");
            if (row.limited) timelineText.Append("<color=#FF978D>");
            timelineText.Append(row.dv < 0 ? "—" : row.dv.ToString("0.0##", CultureInfo.InvariantCulture));
            if (row.limited) timelineText.Append("</color>");
            timelineText.Append("</color>");
        }
        burnTimeline.SetText(timelineText);

        // Compare display values before formatting. Warp can cross several countdown ticks per frame.
        void Read(ManeuverNode node)
        {
            var next = (node.usesVectorDirection, node.burnType, Math.Max(0, UIHelpers.BurnCountdown(node.burnTime - now)), node.duration,
                node.hasPredictedPostBurnState || node.predictedPropulsiveDeltaVMetersPerSecond>0 ? node.predictedPropulsiveDeltaVMetersPerSecond : -1,
                node.insufficientPropellant);
            changed |= timelineRows[count] != next;
            timelineRows[count++] = next;
        }
    }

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

    [Header("Fine adjustment")]
    [SerializeField] private Button durationPrecision, thrustPrecision, timePrecision;

    [Header("Burn Duration Settings")]
    [SerializeField] private float minBurnDuration = 1f;
    [SerializeField] private float maxBurnDuration = 120f;
    [SerializeField] private float burnDurationStep = 0.01f;

    [Header("Thrust Scale Settings")]
    [SerializeField] private float minThrustScale = 0.1f;
    [SerializeField] private float maxThrustScale = 3f;
    [SerializeField] private float thrustScaleStep = 0.01f;

    [Header("UX Settings")]
    [SerializeField] private float stepButtonInitialDelay = 0.3f;
    [SerializeField] private float stepButtonRepeatInterval = 0.1f;
    [SerializeField] private float stepButtonFastRepeatInterval = 0.04f;
    [SerializeField] private float stepButtonAccelerationDelay = 0.8f;
    [SerializeField] private string setupNodePreviewMessage = "Offset starts when you open the draft. Pause to fine-tune the burn.";

    [SerializeField] private string previewHorizonLimitMessage = "Preview is approximate beyond 48 hours.";
    [SerializeField] private string noTrackedBodyMessage = "Track a satellite before setting up a maneuver.";
    [SerializeField] private string burnInProgressMessage = "Burn in progress. Maneuver controls are locked.";
    [SerializeField] private string nodeSnapshotUnavailableMessage = "Orbit preview is loading. Try Plan burn again in a moment.";

    private bool allowNodeSlider = true;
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
    public event Action<BurnType> BurnDirectionChanged;
    public event Action<float> BurnDurationChanged;
    public event Action<float> ThrustScaleChanged;
    internal event Action<FleetTiming> CenterRequested;

    public void Initialize(float defaultBurnDuration, float defaultThrustScale, bool allowNodeSlider)
    {
        this.allowNodeSlider = allowNodeSlider;
        nodeTimeSampleDelta = 0f;

        PopulateBurnDropdown();
        if (centerPerigee) centerPerigee.onClick.AddListener(CenterPerigee);
        if (centerApogee) centerApogee.onClick.AddListener(CenterApogee);
        if (burnDropdown) burnDropdown.onValueChanged.AddListener(SelectBurnDirection);
        SetupControls(defaultBurnDuration, defaultThrustScale);
        burnDurationControl.BindPrecision(durationPrecision, 2f, BodyRuntimeCoordinator.BaseSimulationStep);
        thrustScaleControl.BindPrecision(thrustPrecision, .1f, .001f);
        nodeTimeControl.BindPrecision(timePrecision, 20f, .1f);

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
        if (centerPerigee) centerPerigee.onClick.RemoveListener(CenterPerigee);
        if (centerApogee) centerApogee.onClick.RemoveListener(CenterApogee);
        if (burnDropdown) burnDropdown.onValueChanged.RemoveListener(SelectBurnDirection);
        nodeTimeControl?.Dispose();
        burnDurationControl?.Dispose();
        thrustScaleControl?.Dispose();
    }

    private void CenterPerigee() => CenterRequested?.Invoke(FleetTiming.Perigee);
    private void CenterApogee() => CenterRequested?.Invoke(FleetTiming.Apogee);

    internal void ShowTimingFeedback(string message) => SetManeuverFeedback(message);

    internal void ShowCenter(FleetTiming? apsis)
    {
        if (centerPerigee) centerPerigee.image.color = apsis == FleetTiming.Perigee ? FlightTheme.Primary : FlightTheme.Control;
        if (centerApogee) centerApogee.image.color = apsis == FleetTiming.Apogee ? FlightTheme.Primary : FlightTheme.Control;
    }

    internal void ResetBurnChoice(float defaultDuration)
    {
        if (burnDropdown) burnDropdown.SetValueWithoutNotify(0);
        BurnDuration = Mathf.Clamp(defaultDuration, minBurnDuration, maxBurnDuration);
        burnDurationControl?.SetValueWithoutNotify(BurnDuration);
    }

    private void PopulateBurnDropdown()
    {
        if (burnDropdown == null)
            return;

        burnDropdown.ClearOptions();

        var burnOptions = Enum.GetValues(typeof(BurnType));
        foreach (BurnType t in burnOptions)
            burnDropdown.options.Add(new TMP_Dropdown.OptionData(t.ToDisplayName()));
        burnDropdown.RefreshShownValue();
    }

    private void SelectBurnDirection(int index) => BurnDirectionChanged?.Invoke(BurnTypeExtensions.FromDropdownIndex(index));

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
            stepProvider: () => SecondsToNodeIndex(1f),
            inputToSlider: SecondsToNodeIndex,
            sliderToInput: NodeIndexToSeconds,
            quantize: null,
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
        ShowCenter(null);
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
        if (!setupNodeButton) return;
        setupNodeButton.interactable = active;
        var events = UnityEngine.EventSystems.EventSystem.current;
        if (!active && events && events.currentSelectedGameObject == setupNodeButton.gameObject)
            events.SetSelectedGameObject(null);
    }

    public void SetManualSequenceState(int count, bool editingDraft)
    {
        // Thrust scale belongs to the satellite. Changing it invalidates every later burn.
        bool followsBurn = editingDraft && count > 1;
        if (panelHeading) panelHeading.text = editingDraft && allowNodeSlider ? "CENTER BURN" : "MANEUVERS";
        if (followsBurn) thrustScaleControl?.SetInteractable(false);
        if (timeLabel) timeLabel.text = followsBurn ? "Wait (s)" : "Offset (s)";
        if (maneuverPanel && draftSettings && burnPrompt)
        {
            // The draft rows have no editable values before planning or after scheduling.
            // Keep the action row at the top and the panel anchored to the flight tabs.
            UIHelpers.SetActive(draftSettings.gameObject, editingDraft);
            UIHelpers.SetActive(burnPrompt.gameObject, !editingDraft);
            UIHelpers.SetActive(removeNodeButton?.gameObject, count > 0);
            maneuverPanel.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical,
                editingDraft ? draftSettings.sizeDelta.y : 164);
            promptNode = null;
            planningHint ??= burnPrompt.text;
            burnPrompt.text = count == 0 ? planningHint : PlanCaption(count);
            FlightPanelStyle.Place(burnPrompt, count == 0 ? 0 : -114, 36, count == 0 ? 440 : 212, 52);
        }
        TMP_Text setupLabel = setupNodeButton ? setupNodeButton.GetComponentInChildren<TMP_Text>(true) : null;
        TMP_Text removeLabel = removeNodeButton != null ? removeNodeButton.GetComponentInChildren<TMP_Text>(true) : null;
        if (setupLabel != null)
        {
            originalSetupLabel ??= setupLabel.text;
            setupLabel.text = editingDraft ? $"Draft {count} of {ManeuverNodeManager.MaxManualNodes}"
                : count >= ManeuverNodeManager.MaxManualNodes ? $"{count} burns queued"
                : count > 0 ? "Add next burn" : originalSetupLabel;
        }
        if (removeLabel != null)
        {
            originalRemoveLabel ??= removeLabel.text;
            removeLabel.text = editingDraft ? "Discard draft" : count > 1 ? "Clear plan" : originalRemoveLabel;
        }
    }

    private static string PlanCaption(int count) => count == 1 ? "1 burn scheduled" : $"{count} burns scheduled";

    public void SetNodeTimeSliderInteractable(bool active)
    {
        if (centerPerigee) centerPerigee.interactable = active && allowNodeSlider;
        if (centerApogee) centerApogee.interactable = active && allowNodeSlider;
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

        return (float.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) ||
                float.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out parsed)) && float.IsFinite(parsed);
    }

    private static float QuantizeBurnDuration(float seconds)
    {
        const float step = BodyRuntimeCoordinator.BaseSimulationStep;
        return (float)(ManeuverNodeTiming.DurationSteps(seconds) * step);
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

    public void ShowPreviewManeuverFeedback(bool laterNode = false)
    {
        SetManeuverFeedback(laterNode
            ? "Wait starts when the last burn ends. All burns share one thrust scale."
            : setupNodePreviewMessage);
    }

    public void ShowPlanChangedFeedback() =>
        SetManeuverFeedback("Flight settings changed. First burn kept, later nodes removed.");

    public void ShowTrackingLockedFeedback() =>
        SetManeuverFeedback("Finish or remove your maneuvers before leaving this satellite.");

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

    public void ClearManeuverFeedback()
    {
        SetManeuverFeedback(string.Empty);
    }

    private void SetManeuverFeedback(string message)
    {
        baseFeedback = message ?? string.Empty;
        if (feedbackPanel) UIHelpers.SetActive(feedbackPanel, insufficientFuel || turnWarning != null || uploadHint != null || baseFeedback.Length > 0);
        if (maneuverFeedbackText != null)
            maneuverFeedbackText.text = insufficientFuel
                ? "<color=#FF916E>Insufficient fuel. Extra burn time adds no thrust.</color>\n" + (turnWarning ?? uploadHint ?? baseFeedback)
                : turnWarning ?? uploadHint ?? baseFeedback;
    }

}
