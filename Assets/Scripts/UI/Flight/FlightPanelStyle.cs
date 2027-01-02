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

    internal static RectTransform Background(Transform parent, string name)
    {
        if (!parent) return null;
        if (parent.Find(name) is RectTransform existing) return existing;
        var rect = (RectTransform)new GameObject(name, typeof(RectTransform), typeof(Image)).transform;
        rect.SetParent(parent, false);
        rect.SetAsFirstSibling();
        FlightTheme.Finish(rect.GetComponent<Image>(), Surface, panel: true);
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
            ? new Color32(140, 55, 65, 255) : primary ? new Color32(18, 132, 134, 255) : FlightTheme.Line;
        colors.pressedColor = destructive ? new Color32(88, 41, 49, 255) : new Color32(8, 94, 100, 255);
        colors.disabledColor = FlightTheme.Shelf;
        colors.fadeDuration = .08f;
        button.colors = colors;
        if (button.image)
        {
            FlightTheme.Finish(button.image, Color.white);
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

    internal static void Dropdown(TMP_Dropdown dropdown, TMP_FontAsset font = null)
    {
        if (!dropdown) return;
        FlightTheme.Feedback(dropdown);
        FlightTheme.Finish(dropdown.image, FlightTheme.Control);
        if (dropdown.template)
        {
            FlightTheme.Finish(dropdown.template.GetComponent<Image>(), FlightTheme.Shelf);
            var item = dropdown.template.GetComponentInChildren<Toggle>(true);
            if (item)
            {
                FlightTheme.Finish(item.image, FlightTheme.Control);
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
        label.overflowMode = TextOverflowModes.Truncate;
    }

    internal static void NumberField(TMP_InputField input, TMP_FontAsset font, string hint)
    {
        if (!input) return;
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
        FlightTheme.Finish(input.image, Color.white);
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
