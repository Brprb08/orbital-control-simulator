using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Owns manual velocity input, slider and control visibility.
/// </summary>
public sealed class ManualVelocityControlsView
{
    private readonly TMP_InputField velocityInputField;
    private readonly Slider speedSlider;
    private readonly Button setVelocityButton;
    private readonly float intentSpeedTrimRange;
    private readonly System.Action<float> speedChanged;
    private readonly System.Action<string> velocityTextChanged;

    private bool capturedSpeedSliderBounds;
    private float defaultSpeedSliderMin;
    private float defaultSpeedSliderMax;
    private bool suppressSpeedSliderEvents;

    public ManualVelocityControlsView(
        TMP_InputField velocityInputField,
        Slider speedSlider,
        Button setVelocityButton,
        float intentSpeedTrimRange,
        System.Action<float> speedChanged,
        System.Action<string> velocityTextChanged)
    {
        this.velocityInputField = velocityInputField;
        this.speedSlider = speedSlider;
        this.setVelocityButton = setVelocityButton;
        this.intentSpeedTrimRange = intentSpeedTrimRange;
        this.speedChanged = speedChanged;
        this.velocityTextChanged = velocityTextChanged;
    }

    public void Initialize()
    {
        if (speedSlider != null)
        {
            CaptureSpeedSliderBounds();
            speedSlider.onValueChanged.AddListener(OnSpeedSliderChanged);
            speedSlider.interactable = false;
        }

        if (velocityInputField != null)
        {
            velocityInputField.onValueChanged.AddListener(OnVelocityInputChanged);
            velocityInputField.interactable = false;
        }

        if (setVelocityButton != null)
            setVelocityButton.interactable = false;
    }

    public void Dispose()
    {
        if (speedSlider != null)
            speedSlider.onValueChanged.RemoveListener(OnSpeedSliderChanged);

        if (velocityInputField != null)
            velocityInputField.onValueChanged.RemoveListener(OnVelocityInputChanged);
    }

    public void SetPendingInteractable(bool pending)
    {
        if (velocityInputField != null)
            velocityInputField.interactable = pending;

        if (speedSlider != null)
            speedSlider.interactable = pending;

        if (setVelocityButton != null)
            setVelocityButton.interactable = false;
    }

    public void SyncVelocityInput(Vector3 velocity)
    {
        if (velocityInputField == null)
            return;

        velocityInputField.onValueChanged.RemoveListener(OnVelocityInputChanged);
        velocityInputField.text = FormatVelocityForUI(velocity);
        velocityInputField.onValueChanged.AddListener(OnVelocityInputChanged);
        velocityInputField.interactable = true;
    }

    public void SyncSpeedSlider(bool useOrbitTrim, float trimScale, float sliderSpeed)
    {
        if (speedSlider == null)
            return;

        suppressSpeedSliderEvents = true;
        try
        {
            if (useOrbitTrim)
                ConfigureSpeedSliderForOrbitTrim();
            else
                RestoreDefaultSpeedSliderBounds();

            float sliderValue = useOrbitTrim ? trimScale : sliderSpeed;
            speedSlider.SetValueWithoutNotify(Mathf.Clamp(sliderValue, speedSlider.minValue, speedSlider.maxValue));
            speedSlider.interactable = true;
        }
        finally
        {
            suppressSpeedSliderEvents = false;
        }
    }

    public void SyncVelocityInputFromSlider(Vector3 velocity)
    {
        if (velocityInputField == null || velocity == Vector3.zero)
            return;

        velocityInputField.onValueChanged.RemoveListener(OnVelocityInputChanged);
        velocityInputField.text = FormatVelocityForUI(velocity);
        velocityInputField.onValueChanged.AddListener(OnVelocityInputChanged);
    }

    public void RefreshSetVelocityButton(bool canApply)
    {
        if (setVelocityButton != null)
            setVelocityButton.interactable = canApply;
    }

    public void ResetVelocityControls()
    {
        UIHelpers.ClearInput(velocityInputField, clearSelection: false);
        UIHelpers.SetInteractable(velocityInputField, false);

        RestoreDefaultSpeedSliderBounds();

        if (speedSlider != null)
            speedSlider.SetValueWithoutNotify(0f);

        UIHelpers.SetInteractable(speedSlider, false);
        UIHelpers.SetInteractable(setVelocityButton, false);
    }

    public static string FormatVelocityForUI(Vector3 velocity)
    {
        Vector3 km = velocity * SimulationUnits.KilometersPerUnit;
        return System.FormattableString.Invariant($"{km.x:0.00#}, {km.z:0.00#}, {km.y:0.00#}");
    }

    public static bool TryParseVelocityFromUI(string inputText, out Vector3 velocity)
    {
        velocity = Vector3.zero;

        if (!ParsingUtils.TryParseVector3(inputText, out var uiVelocity))
            return false;

        velocity = new Vector3(
            uiVelocity.x / SimulationUnits.KilometersPerUnit,
            uiVelocity.z / SimulationUnits.KilometersPerUnit,
            uiVelocity.y / SimulationUnits.KilometersPerUnit
        );
        return PlacementSafety.TryValidateVelocity(velocity, out _);
    }

    private void OnSpeedSliderChanged(float value)
    {
        if (suppressSpeedSliderEvents)
            return;

        speedChanged?.Invoke(value);
    }

    private void OnVelocityInputChanged(string inputText)
    {
        velocityTextChanged?.Invoke(inputText);
    }

    private void CaptureSpeedSliderBounds()
    {
        if (speedSlider == null || capturedSpeedSliderBounds)
            return;

        defaultSpeedSliderMin = speedSlider.minValue;
        defaultSpeedSliderMax = speedSlider.maxValue;
        capturedSpeedSliderBounds = true;
    }

    private void ConfigureSpeedSliderForOrbitTrim()
    {
        if (speedSlider == null)
            return;

        CaptureSpeedSliderBounds();
        float range = Mathf.Max(0.05f, intentSpeedTrimRange);
        speedSlider.minValue = Mathf.Max(0.01f, 1f - range);
        speedSlider.maxValue = 1f + range;
    }

    private void RestoreDefaultSpeedSliderBounds()
    {
        if (speedSlider == null || !capturedSpeedSliderBounds)
            return;

        speedSlider.minValue = defaultSpeedSliderMin;
        speedSlider.maxValue = defaultSpeedSliderMax;
    }
}
