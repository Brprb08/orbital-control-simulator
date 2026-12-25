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
        private float fullMin, fullMax, fineSpan, fineStep;
        private bool fine;
        private Button precision;
        private TMP_Text precisionLabel;

        // Keep the inspector's row positions. In the compact flight panel, give each
        // step button its own target instead of layering tiny arrows over the input.
        public void LayoutRow(TMP_Text caption, float span, float smallStep)
        {
            if (!slider || !input || !decreaseButton || !increaseButton || !caption || precision) return;
            var track=(RectTransform)slider.transform;
            var field=(RectTransform)input.transform;
            if (track.parent!=field.parent || track.rect.width<400) return;
            fineSpan=span;
            fineStep=smallStep;
            float x=track.anchoredPosition.x, y=field.anchoredPosition.y;
            var ink=new Color32(211,231,245,255);
            void Place(RectTransform rect,float offset,float width)
            {
                rect.anchoredPosition=new Vector2(x+offset,y);
                rect.sizeDelta=new Vector2(width,40);
            }
            Place(caption.rectTransform,-144,124);
            caption.alignment=TextAlignmentOptions.MidlineLeft;
            caption.color=ink;
            caption.enableAutoSizing=true;
            caption.fontSizeMax=19;
            caption.fontSizeMin=15;
            Place(field,10,100);
            field.localScale=Vector3.one;
            input.colors=ColorBlock.defaultColorBlock;
            if (input.image) { input.image.sprite=null; input.image.color=new Color32(20,60,82,255); }
            if (input.textViewport)
            {
                input.textViewport.sizeDelta=new Vector2(-8,-4);
                input.textViewport.anchoredPosition=Vector2.zero;
            }
            if (input.textComponent)
            {
                input.textComponent.alignment=TextAlignmentOptions.Center;
                input.textComponent.color=ink;
                input.textComponent.fontSize=18;
            }
            if (slider.handleRect && slider.handleRect.TryGetComponent<Image>(out var grip))
            {
                slider.colors=ColorBlock.defaultColorBlock;
                grip.sprite=null;
                grip.color=new Color32(93,217,244,255);
                slider.handleRect.sizeDelta=new Vector2(14,6);
            }
            if (slider.fillRect && slider.fillRect.TryGetComponent<Image>(out var fill))
                fill.color=new Color32(42,139,168,255);
            if (track.Find("Background") is RectTransform bg && bg.TryGetComponent<Image>(out var rail))
                rail.color=new Color32(29,71,93,255);

            void StepButton(Button button,float offset,string symbol)
            {
                Place((RectTransform)button.transform,offset,40);
                if (button.image) { button.image.sprite=null; button.image.color=new Color32(26,65,88,255); }
                if (button.GetComponentInChildren<TMP_Text>(true) is TMP_Text text)
                {
                    text.rectTransform.anchoredPosition=Vector2.zero;
                    text.rectTransform.localRotation=Quaternion.identity;
                    text.font=caption.font;
                    text.alignment=TextAlignmentOptions.Center;
                    text.color=ink;
                    text.enableAutoSizing=false;
                    text.fontSize=22;
                    text.text=symbol;
                }
            }
            StepButton(decreaseButton,-68,"-");
            StepButton(increaseButton,88,"+");
            var toggle=new GameObject(slider.name+" precision",typeof(RectTransform),typeof(Image),typeof(Button));
            toggle.transform.SetParent(field.parent,false);
            Place((RectTransform)toggle.transform,161,90);
            precision=toggle.GetComponent<Button>();
            precision.targetGraphic=toggle.GetComponent<Image>();
            precision.navigation=new Navigation {mode=Navigation.Mode.None};
            precisionLabel=new GameObject("Caption",typeof(RectTransform),typeof(TextMeshProUGUI)).GetComponent<TMP_Text>();
            precisionLabel.transform.SetParent(toggle.transform,false);
            precisionLabel.rectTransform.sizeDelta=new Vector2(88,38);
            precisionLabel.font=caption.font;
            precisionLabel.fontSize=16;
            precisionLabel.color=ink;
            precisionLabel.alignment=TextAlignmentOptions.Center;
            precisionLabel.raycastTarget=false;
            precision.onClick.AddListener(()=>{ fine=!fine; SetWindow(value); });
            precision.interactable=slider.interactable;
            SetWindow(value);
        }

        private void SetWindow(float center)
        {
            if (!slider) return;
            float span=fine ? Mathf.Min(fullMax-fullMin,inputToSlider?.Invoke(fineSpan) ?? fineSpan) : fullMax-fullMin;
            float start=fine ? Mathf.Clamp(center-span/2,fullMin,Mathf.Max(fullMin,fullMax-span)) : fullMin;
            suppressSync=true;
            slider.minValue=start;
            slider.maxValue=fine ? Mathf.Min(fullMax,start+span) : fullMax;
            slider.SetValueWithoutNotify(center);
            suppressSync=false;
            if (!precision) return;
            precision.image.color=fine ? new Color32(10,107,132,255) : new Color32(26,65,88,255);
            precisionLabel.text=fine ? "Full range" : "Fine";
        }

        private void OnSubmit(string _)
        {
            if (input && input.isActiveAndEnabled && input.interactable) input.ActivateInputField();
        }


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
                slider.onValueChanged.RemoveListener(OnSliderChanged);
                slider.wholeNumbers = false;
                fullMin = min;
                fullMax = max;
                fine = false;
                SetWindow(Mathf.Clamp(value, min, max));
                slider.onValueChanged.AddListener(OnSliderChanged);
            }

            this.value = slider != null ? slider.value : value;

            if (input != null)
            {
                input.onValueChanged.RemoveListener(OnInputChanged);
                input.onEndEdit.RemoveListener(OnInputEndEdit);
                input.onSubmit.RemoveListener(OnSubmit);
                input.contentType = TMP_InputField.ContentType.DecimalNumber;
                input.onValidateInput = ValidateInputCharacter;
                input.SetTextWithoutNotify(clearInput ? string.Empty : FormatInputFromSliderValue(this.value));
                input.onValueChanged.AddListener(OnInputChanged);
                input.onEndEdit.AddListener(OnInputEndEdit);
                input.onFocusSelectAll = true;
                input.onSubmit.AddListener(OnSubmit);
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
                input.onSubmit.RemoveListener(OnSubmit);
            }

            if (precision) precision.onClick.RemoveAllListeners();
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

            SetButtonInteractable(precision, false);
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

            SetButtonInteractable(precision, interactable);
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
                    fullMin = Mathf.Min(fullMin, nextValue);
                    fullMax = Mathf.Max(fullMax, nextValue);
                }
                nextValue = Mathf.Clamp(nextValue, fullMin, fullMax);
                if (nextValue < slider.minValue || nextValue > slider.maxValue) SetWindow(nextValue);
                else slider.SetValueWithoutNotify(nextValue);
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
            if (suppressSync || !input.interactable || text == FormatInputFromSliderValue(value)) return;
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
            if (slider == null || !slider.interactable || (canEdit != null && !canEdit()))
                return;

            float step = fine ? inputToSlider?.Invoke(fineStep) ?? fineStep : stepProvider?.Invoke() ?? 1f;
            float nextValue = Mathf.Clamp(
                slider.value + Mathf.Sign(direction) * step,
                fullMin,
                fullMax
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
            float sliderValue = inputToSlider != null ? inputToSlider(parsedInputValue) : parsedInputValue;

            if (slider != null)
                sliderValue = Mathf.Clamp(sliderValue, fullMin, fullMax);

            SetCurrentValue(sliderValue, preserveTypedText, notify: true);
        }

        private void SetCurrentValue(float sliderValue, bool preserveTypedText, bool notify)
        {
            if (quantize != null) sliderValue = quantize(sliderValue);
            if (slider != null)
            {
                if (sliderValue < slider.minValue || sliderValue > slider.maxValue) SetWindow(sliderValue);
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
