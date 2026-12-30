using UnityEngine;
using UnityEngine.Events;

public class TimeUI
{
    private readonly UIReferences.TimeControls refs;

    private FlightGlyph pauseIcon;
    private UnityAction<float> onSliderChanged;
    private UnityAction onPauseClicked;
    private float selectedWarp = 1f;
    private float ceiling = TimeController.MaxWarp;

    // Equal slider distances select progressively larger increments. Keeping
    // discrete stops also makes keyboard navigation land on exact warp values.
    internal static float SliderPosition(float warp)
    {
        if (warp <= 30) return warp;
        if (warp <= 100) return 30 + (warp - 30) / 5;
        if (warp <= 500) return 44 + (warp - 100) / 10;
        if (warp <= 1000) return 84 + (warp - 500) / 25;
        return 104 + (warp - 1000) / 50;
    }

    internal static float WarpAt(float position)
    {
        if (position <= 30) return position;
        if (position <= 44) return 30 + (position - 30) * 5;
        if (position <= 84) return 100 + (position - 44) * 10;
        if (position <= 104) return 500 + (position - 84) * 25;
        return 1000 + (position - 104) * 50;
    }

    public TimeUI(UIReferences.TimeControls refs)
    {
        this.refs = refs;
    }

    public void Initialize(UnityAction<float> onTimeScaleChanged, UnityAction onPausePressed)
    {
        Dispose();
        onSliderChanged = position => onTimeScaleChanged(Mathf.Min(ceiling, WarpAt(position)));
        onPauseClicked = onPausePressed;

        if (refs.timeSlider != null)
        {
            refs.timeSlider.wholeNumbers = true;
            refs.timeSlider.minValue = 1f;
            SetSliderValue(1f);
            SetMaxTimeScale(TimeController.MaxWarp);
            refs.timeSlider.onValueChanged.AddListener(onSliderChanged);
        }

        if (refs.pauseButton != null)
        {
            pauseIcon = refs.pauseButton.GetComponentInChildren<FlightGlyph>(true);
            refs.pauseButton.onClick.AddListener(onPauseClicked);
        }

        SetSliderInteractable(true);
        SetTimeScaleText(1f);
        SetPauseButtonText(false);
    }

    public void Dispose()
    {
        if (refs.timeSlider != null && onSliderChanged != null)
            refs.timeSlider.onValueChanged.RemoveListener(onSliderChanged);

        if (refs.pauseButton != null && onPauseClicked != null)
            refs.pauseButton.onClick.RemoveListener(onPauseClicked);
        onSliderChanged = null;
        onPauseClicked = null;
    }

    public void SetSliderInteractable(bool interactable)
    {
        if (refs.timeSlider != null)
            refs.timeSlider.interactable = interactable;
    }

    public void SetPauseButtonInteractable(bool interactable)
    {
        if (refs.pauseButton != null)
            refs.pauseButton.interactable = interactable;
    }

    public void SetSliderValue(float value)
    {
        selectedWarp = value;
        if (refs.timeSlider != null)
            refs.timeSlider.SetValueWithoutNotify(SliderPosition(value));
    }

    public void SetMaxTimeScale(float maxScale)
    {
        if (ceiling == maxScale && refs.timeSlider != null &&
            refs.timeSlider.maxValue == Mathf.Ceil(SliderPosition(maxScale))) return;
        ceiling = maxScale;
        if (refs.timeSlider == null) return;
        // Changing maxValue may otherwise dispatch a spurious user edit.
        refs.timeSlider.SetValueWithoutNotify(1f);
        refs.timeSlider.maxValue = Mathf.Ceil(SliderPosition(maxScale));
        SetSliderValue(selectedWarp);
    }

    public void SetThrustLimitVisible(bool visible)
    {
        if (refs.timeScaleTitle)
            refs.timeScaleTitle.text = visible ? "Thrust limit" : "Time scale";
    }

    public void SetTimeScaleText(float scale)
    {
        if (refs.timeScaleText != null)
            refs.timeScaleText.text = $"{scale:0.#}x";
    }

    public void SetPausedLabel()
    {
        if (refs.timeScaleText != null)
            refs.timeScaleText.text = "Paused";
    }

    internal void SetEventWarpLabel()
    {
        if (refs.timeScaleText) refs.timeScaleText.text = "Warp";
    }

    public void SetPauseButtonText(bool paused)
    {
        if (pauseIcon) pauseIcon.SetSymbol(paused ? FlightGlyph.Symbol.Play : FlightGlyph.Symbol.Pause);
        if (refs.pauseButtonText != null)
            refs.pauseButtonText.text = paused ? "Resume" : "Pause";
    }
}
