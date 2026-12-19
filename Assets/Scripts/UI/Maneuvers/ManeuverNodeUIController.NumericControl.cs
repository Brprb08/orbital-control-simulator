using UnityEngine;
using UnityEngine.UI;
using TMPro;
using System;

public partial class ManeuverNodeUIController
{
    private sealed class NumericControlBinding
    {
        private readonly Slider slider;
        private readonly TMP_InputField input;
        private readonly Button decreaseButton;
        private readonly Button increaseButton;
        private readonly TMP_Text label;
        private readonly int decimals;
        private readonly string suffix;
        private readonly Func<float> stepProvider;
        private readonly Func<float, float> inputToSlider;
        private readonly Func<float, float> sliderToInput;
        private readonly Func<float, float> quantize;
        private readonly Func<bool> canEdit;
        private readonly Action<Button, Action> configureStepButton;
        private readonly Action<float> onValueChanged;

        private bool suppressSync;
        private float value;

        public NumericControlBinding(
            Slider slider,
            TMP_InputField input,
            Button decreaseButton,
            Button increaseButton,
            TMP_Text label,
            int decimals,
            string suffix,
            Func<float> stepProvider,
            Func<float, float> inputToSlider,
            Func<float, float> sliderToInput,
            Func<float, float> quantize,
            Func<bool> canEdit,
            Action<Button, Action> configureStepButton,
            Action<float> onValueChanged)
        {
            this.slider = slider;
            this.input = input;
            this.decreaseButton = decreaseButton;
            this.increaseButton = increaseButton;
            // With an exact input the adjacent text is the control's caption.
            this.label = input == null ? label : null;
            this.decimals = decimals;
            this.suffix = suffix;
            this.stepProvider = stepProvider;
            this.inputToSlider = inputToSlider;
            this.sliderToInput = sliderToInput;
            this.quantize = quantize;
            this.canEdit = canEdit;
            this.configureStepButton = configureStepButton;
            this.onValueChanged = onValueChanged;
        }

        public void Initialize(float value, float min, float max, bool startInteractable, bool clearInput)
        {
            if (slider != null)
            {
                slider.wholeNumbers = false;
                slider.minValue = min;
                slider.maxValue = max;
                slider.onValueChanged.RemoveListener(OnSliderChanged);
                slider.SetValueWithoutNotify(Mathf.Clamp(value, min, max));
                slider.onValueChanged.AddListener(OnSliderChanged);
            }

            this.value = slider != null ? slider.value : value;

            if (input != null)
            {
                input.onValueChanged.RemoveListener(OnInputChanged);
                input.onEndEdit.RemoveListener(OnInputEndEdit);
                input.contentType = TMP_InputField.ContentType.DecimalNumber;
                input.onValidateInput = ValidateInputCharacter;
                input.SetTextWithoutNotify(clearInput ? string.Empty : FormatInputFromSliderValue(this.value));
                input.onValueChanged.AddListener(OnInputChanged);
                input.onEndEdit.AddListener(OnInputEndEdit);
            }

            configureStepButton?.Invoke(decreaseButton, OnDecreaseClicked);
            configureStepButton?.Invoke(increaseButton, OnIncreaseClicked);

            RefreshLabel();
            SetInteractable(startInteractable);
        }

        public void Dispose()
        {
            if (slider != null)
                slider.onValueChanged.RemoveListener(OnSliderChanged);

            if (input != null)
            {
                input.onValueChanged.RemoveListener(OnInputChanged);
                input.onEndEdit.RemoveListener(OnInputEndEdit);
            }

            ClearStepButton(decreaseButton);
            ClearStepButton(increaseButton);
        }

        public void Reset(bool clearInput)
        {
            if (slider != null)
            {
                slider.interactable = false;
                slider.onValueChanged.RemoveListener(OnSliderChanged);
            }

            if (input != null)
            {
                input.interactable = false;
                if (clearInput)
                    input.SetTextWithoutNotify(string.Empty);
            }

            SetButtonInteractable(decreaseButton, false);
            SetButtonInteractable(increaseButton, false);
        }

        public void SetInteractable(bool active)
        {
            bool interactable = active && (canEdit == null || canEdit());

            if (slider != null)
                slider.interactable = interactable;

            if (input != null)
                input.interactable = interactable;

            SetButtonInteractable(decreaseButton, interactable);
            SetButtonInteractable(increaseButton, interactable);
        }

        public void SetValueWithoutNotify(float nextValue, bool expandSliderRange = false)
        {
            if (slider != null)
            {
                // A spacecraft can have a valid setting outside the default UI range.
                // Restoring it must not clamp the displayed value or trigger an edit.
                if (expandSliderRange)
                {
                    suppressSync = true;
                    slider.minValue = Mathf.Min(slider.minValue, nextValue);
                    slider.maxValue = Mathf.Max(slider.maxValue, nextValue);
                    suppressSync = false;
                }
                slider.SetValueWithoutNotify(nextValue);
                value = slider.value;
            }
            else
            {
                value = nextValue;
            }

            SyncInput(force: false);
            RefreshLabel();
        }

        private void OnSliderChanged(float sliderValue)
        {
            if (suppressSync)
                return;

            SetCurrentValue(sliderValue, preserveTypedText: false, notify: true);
        }

        private void OnInputChanged(string text)
        {
            if (suppressSync || !CanRespondToInput(text, out float parsed))
                return;

            SetValueFromParsedInput(parsed, preserveTypedText: true);
        }

        private void OnInputEndEdit(string text)
        {
            if (!TryParseFloat(text, out float parsed))
            {
                SyncInput(force: true);
                return;
            }

            SetValueFromParsedInput(parsed, preserveTypedText: false);
        }

        private void OnDecreaseClicked()
        {
            Step(-1f);
        }

        private void OnIncreaseClicked()
        {
            Step(1f);
        }

        private void Step(float direction)
        {
            if (slider == null || (canEdit != null && !canEdit()))
                return;

            float step = stepProvider != null ? stepProvider() : 1f;
            float nextValue = Mathf.Clamp(
                slider.value + Mathf.Sign(direction) * step,
                slider.minValue,
                slider.maxValue
            );

            SetCurrentValue(nextValue, preserveTypedText: false, notify: true);
        }

        private bool CanRespondToInput(string text, out float parsed)
        {
            parsed = 0f;
            if (slider == null || (canEdit != null && !canEdit()))
                return false;

            return TryParseFloat(text, out parsed);
        }

        private void SetValueFromParsedInput(float parsedInputValue, bool preserveTypedText)
        {
            float inputValue = quantize != null ? quantize(parsedInputValue) : parsedInputValue;
            float sliderValue = inputToSlider != null ? inputToSlider(inputValue) : inputValue;

            if (slider != null)
                sliderValue = Mathf.Clamp(sliderValue, slider.minValue, slider.maxValue);

            SetCurrentValue(sliderValue, preserveTypedText, notify: true);
        }

        private void SetCurrentValue(float sliderValue, bool preserveTypedText, bool notify)
        {
            if (slider != null)
            {
                suppressSync = true;
                slider.SetValueWithoutNotify(sliderValue);
                suppressSync = false;
                value = slider.value;
            }
            else
            {
                value = sliderValue;
            }

            if (!preserveTypedText)
                SyncInput(force: true);

            RefreshLabel();

            if (notify)
                onValueChanged?.Invoke(value);
        }

        private void SyncInput(bool force)
        {
            if (input == null)
                return;

            if (!force && input.isFocused)
                return;

            // TMP can emit onValueChanged from SetTextWithoutNotify in Edit Mode.
            bool wasSuppressing = suppressSync;
            suppressSync = true;
            try
            {
                input.SetTextWithoutNotify(FormatInputFromSliderValue(value));
            }
            finally
            {
                suppressSync = wasSuppressing;
            }
        }

        private void RefreshLabel()
        {
            if (label != null)
                label.text = $"{FormatInputFromSliderValue(value)}{suffix}";
        }

        private string FormatInputFromSliderValue(float sliderValue)
        {
            float inputValue = sliderToInput != null ? sliderToInput(sliderValue) : sliderValue;
            return FormatFixedDecimals(inputValue, decimals);
        }

        private char ValidateInputCharacter(string text, int charIndex, char addedChar)
        {
            return ValidateDecimalCharacter(text, charIndex, addedChar, decimals);
        }

        private static void SetButtonInteractable(Button button, bool interactable)
        {
            if (button != null)
                button.interactable = interactable;
        }

        private static void ClearStepButton(Button button)
        {
            if (button == null)
                return;

            HoldRepeatButton repeatButton = button.GetComponent<HoldRepeatButton>();
            repeatButton?.Clear();
        }
    }
}
