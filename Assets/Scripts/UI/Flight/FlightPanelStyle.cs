using TMPro;
using UnityEngine;
using UnityEngine.UI;

// The flight panels share the same left edge, 24 px inset and control colours.
internal static class FlightPanelStyle
{
    private static readonly Color32 Surface = FlightTheme.Surface;
    internal static readonly Color32 Ink = FlightTheme.Ink;
    private static readonly Color32 Accent = FlightTheme.Accent;
    internal static readonly Color32 Primary = FlightTheme.Primary;
    internal static readonly Color32 Secondary = FlightTheme.Control;

    internal static void Place(Component control, float x, float y, float width, float height)
    {
        if (!control || !(control.transform is RectTransform rect)) return;
        rect.anchoredPosition = new Vector2(x, y);
        rect.sizeDelta = new Vector2(width, height);
    }

    private static void Panel(RectTransform rect, float y, float height)
    {
        Place(rect, -676, y, 488, height);
        if (!rect.TryGetComponent<Image>(out var image)) image = rect.gameObject.AddComponent<Image>();
        image.sprite = null;
        image.color = Surface;
    }

    private static void ToggleStyle(Toggle toggle)
    {
        if (!toggle || !toggle.image) return;
        toggle.image.sprite = null;
        // The scene's checkmark sprite has a dark tick baked into it.
        toggle.image.color = new Color32(162, 211, 228, 255);
        if (toggle.graphic) toggle.graphic.color = Color.white;
    }

    internal static RectTransform Background(Transform parent, string name)
    {
        if (!parent) return null;
        if (parent.Find(name) is RectTransform existing) return existing;
        var rect = (RectTransform)new GameObject(name, typeof(RectTransform), typeof(Image)).transform;
        rect.SetParent(parent, false);
        rect.SetAsFirstSibling();
        rect.GetComponent<Image>().color = Surface;
        return rect;
    }

    internal static TMP_Text Heading(RectTransform panel, TMP_Text sample, string title)
    {
        if (!panel || !sample) return null;
        if (panel.GetComponentInChildren<TMP_Text>(true) is TMP_Text existing) return existing;
        var label = new GameObject(title, typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TMP_Text>();
        label.transform.SetParent(panel, false);
        label.font = sample.font;
        label.text = title;
        label.fontStyle = FontStyles.Bold;
        label.fontSize = 20;
        label.color = Accent;
        label.alignment = TextAlignmentOptions.MidlineLeft;
        label.raycastTarget = false;
        return label;
    }

    internal static void StyleButton(Button button, float x, float y, float width = 140,
        bool primary = false, bool destructive = false, TMP_FontAsset font = null)
    {
        if (!button) return;
        Place(button, x, y, width, 40);
        var colors = ColorBlock.defaultColorBlock;
        colors.normalColor = destructive ? FlightTheme.Danger : primary ? Primary : Secondary;
        colors.highlightedColor = colors.selectedColor = destructive
            ? new Color32(140, 55, 65, 255) : primary ? new Color32(25, 131, 163, 255) : FlightTheme.Line;
        colors.pressedColor = destructive ? new Color32(88, 41, 49, 255) : new Color32(10, 122, 146, 255);
        colors.disabledColor = FlightTheme.Shelf;
        colors.fadeDuration = .08f;
        button.colors = colors;
        if (button.image)
        {
            FlightTheme.Flat(button.image, Color.white);
        }
        var edge = button.transform.Find("Edge");
        if (edge) edge.gameObject.SetActive(false);
        var label = button.GetComponentInChildren<TMP_Text>(true);
        if (!label) return;
        if (font) label.font = font;
        label.alignment = TextAlignmentOptions.Midline;
        label.color = Ink;
        label.enableAutoSizing = true;
        label.fontSizeMax = 18;
        label.fontSizeMin = 15;
    }

    internal static void MarkDirection(Button button, bool selected)
    {
        var colors = button.colors;
        colors.disabledColor = selected ? Primary : FlightTheme.Shelf;
        button.colors = colors;
    }

    internal static TMP_Text Attitude(AttitudeUIController ui)
    {
        if (!ui.currentAttitudeLockText || !(ui.currentAttitudeLockText.transform.parent is RectTransform rect))
            return null;
        Panel(rect, -242, 232);
        var title = rect.Find("Txt_AttitudeTitle")?.GetComponent<TMP_Text>();
        if (title)
        {
            Place(title, -157, 80, 126, 36);
            title.text = "ATTITUDE";
            title.color = Accent;
            title.fontSizeMax = 20;
            title.alignment = TextAlignmentOptions.MidlineLeft;
        }
        Place(ui.currentAttitudeLockText, -12, 80, 154, 36);
        ui.currentAttitudeLockText.alignment = TextAlignmentOptions.MidlineLeft;
        ui.currentAttitudeLockText.color = Ink;
        StyleButton(ui.btnHold, 150, 80);
        StyleButton(ui.btnPrograde, -150, 25);
        StyleButton(ui.btnRetrograde, -150, -24);
        StyleButton(ui.btnNadir, 0, 25);
        StyleButton(ui.btnZenith, 0, -24);
        StyleButton(ui.btnNormal, 150, 25);
        StyleButton(ui.btnAntiNormal, 150, -24);

        var rate = rect.Find("Txt_slewSpeed")?.GetComponent<TMP_Text>();
        if (rate)
        {
            Place(rate, -146, -80, 148, 36);
            rate.font = ui.currentAttitudeLockText.font;
            rate.alignment = TextAlignmentOptions.MidlineLeft;
            rate.color = Ink;
        }
        var slider = ui.slewRate;
        if (slider)
        {
            Place(slider, 28, -80, 190, 22);
            StyleSlider(slider);
        }
        Place(ui.tSnap, 180, -80, 80, 30);
        ToggleStyle(ui.tSnap);
        var snap = ui.tSnap ? ui.tSnap.GetComponentInChildren<Text>(true) : null;
        if (snap)
        {
            snap.fontSize = 18;
            snap.color = Ink;
            snap.alignment = TextAnchor.MiddleLeft;
        }
        return rate;
    }

    internal static void StyleSlider(Slider slider)
    {
        slider.colors = ColorBlock.defaultColorBlock;
        if (slider.image && slider.handleRect)
        {
            slider.image.sprite = null;
            slider.image.color = Accent;
            slider.handleRect.sizeDelta = new Vector2(14, 6);
        }
        if (slider.fillRect && slider.fillRect.TryGetComponent<Image>(out var fill))
            fill.color = FlightTheme.Accent;
        var rail = slider.transform.Find("Background")?.GetComponent<Image>();
        if (rail) rail.color = FlightTheme.Line;
    }

    internal static void Dropdown(TMP_Dropdown dropdown, TMP_FontAsset font = null)
    {
        if (!dropdown) return;
        FlightTheme.Feedback(dropdown);
        FlightTheme.Flat(dropdown.image, FlightTheme.Control);
        if (dropdown.template)
        {
            FlightTheme.Flat(dropdown.template.GetComponent<Image>(), FlightTheme.Shelf);
            var item = dropdown.template.GetComponentInChildren<Toggle>(true);
            if (item)
            {
                FlightTheme.Flat(item.image, FlightTheme.Control);
                FlightTheme.Feedback(item);
                if (item.graphic && item.graphic != item.targetGraphic) item.graphic.color = Accent;
            }
            if (dropdown.itemText) dropdown.itemText.color = Ink;
        }
        var label = dropdown.captionText;
        if (!label) return;
        if (font) label.font = font;
        label.color = Ink;
        label.enableAutoSizing = true;
        label.fontSizeMax = 19;
        label.fontSizeMin = 14;
        label.alignment = TextAlignmentOptions.MidlineLeft;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.overflowMode = TextOverflowModes.Ellipsis;
    }

    internal static void NumberField(TMP_InputField input, TMP_FontAsset font, string hint)
    {
        if (!input) return;
        input.colors = ColorBlock.defaultColorBlock;
        Input(input);
        if (input.textViewport)
        {
            input.textViewport.sizeDelta = new Vector2(-8, -4);
            input.textViewport.anchoredPosition = Vector2.zero;
        }
        // Undo the scene's individual per-field offsets for both the number and the hint.
        void Center(TMP_Text text)
        {
            if (!text) return;
            text.rectTransform.anchoredPosition = Vector2.zero;
            if (font) text.font = font;
            text.alignment = TextAlignmentOptions.Center;
            text.fontStyle = FontStyles.Normal;
            text.enableAutoSizing = false;
            text.fontSize = 18;
        }
        Center(input.textComponent);
        if (input.placeholder is TMP_Text placeholder)
        {
            Center(placeholder);
            placeholder.text = hint;
        }
    }

    private static void Input(TMP_InputField input)
    {
        if (!input) return;
        FlightTheme.Flat(input.image, Color.white);
        var colors = ColorBlock.defaultColorBlock;
        colors.normalColor = FlightTheme.Field;
        colors.selectedColor = FlightTheme.Active;
        colors.highlightedColor = FlightTheme.Control;
        colors.pressedColor = FlightTheme.Shelf;
        colors.disabledColor = FlightTheme.Surface;
        input.colors = colors;
        input.customCaretColor = true;
        input.caretColor = Accent;
        input.selectionColor = new Color32(67, 163, 187, 150);
        if (input.placeholder is TMP_Text hint)
        {
            hint.color = FlightTheme.Muted;
            hint.fontStyle = FontStyles.Normal;
            hint.fontSize = 18;
        }
        if (!input.textComponent) return;
        input.textComponent.color = Ink;
        input.textComponent.fontStyle = FontStyles.Normal;
        input.textComponent.fontSize = 19;
    }
}
