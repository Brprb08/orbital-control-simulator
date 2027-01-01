using TMPro;
using UnityEngine;
using UnityEngine.UI;

// Shared construction of runtime controls. The caller owns the parent and the action.
internal static class FlightControls
{
    internal const string Cyan = "<color=#72E7FF>";

    internal static RectTransform Box(Transform parent, string name, float x, float y, float w, float h)
    {
        var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
        rect.SetParent(parent, false);
        rect.anchoredPosition = new Vector2(x, y);
        rect.sizeDelta = new Vector2(w, h);
        return rect;
    }

    internal static TMP_Text Text(Transform parent, string value, float x, float y, float width, float size,
        TextAlignmentOptions alignment = TextAlignmentOptions.Center)
    {
        var label = Box(parent, "Label", x, y, width, size * 2.7f).gameObject.AddComponent<TextMeshProUGUI>();
        label.color = FlightTheme.Ink;
        label.alignment = alignment;
        label.raycastTarget = false;
        label.enableAutoSizing = true;
        label.fontSizeMax = size;
        label.fontSizeMin = 13;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.overflowMode = TextOverflowModes.Truncate;
        label.text = value;
        return label;
    }

    internal static TMP_Text LeftLabel(string value, float left, float y, float width, float size, Transform parent)
    {
        var t = Text(parent,value,left+width/2,y,width,size,TextAlignmentOptions.MidlineLeft);
        t.richText = false;
        return t;
    }

    internal static TMP_Text Caption(Button b) => b.GetComponentInChildren<TMP_Text>(true);

    internal static Image Strip(Transform parent,float x,float y,float w,float h,Color32 color)
    {
        var image=Box(parent,"Line",x,y,w,h).gameObject.AddComponent<Image>();
        image.color=color;
        image.raycastTarget=false;
        return image;
    }

    internal static void MarkDropdown(TMP_Text label)
    {
        var box=(RectTransform)label.transform.parent;
        label.alignment=TextAlignmentOptions.MidlineLeft;
        label.rectTransform.sizeDelta=new Vector2(box.sizeDelta.x-46,42);
        label.rectTransform.anchoredPosition=new Vector2(-10,0);
        FlightGlyph.Add(box, FlightGlyph.Symbol.Down, -20, 22, FlightTheme.Accent);
    }

    internal static TMP_Text MakeButton(string caption, float x, float y, float width, UnityEngine.Events.UnityAction click, Transform parent)
    {
        var rect = Box(parent, caption.Length > 0 ? caption : "Coverage", x, y, width, 52);
        var image = rect.gameObject.AddComponent<Image>();
        image.color = FlightTheme.Control;
        var button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        // Tint on top of the current fill so active filters keep their own colors.
        FlightTheme.Feedback(button);
        button.onClick.AddListener(click);
        return Text(rect, caption, 0, 0, width - 12, 20);
    }

    internal static TMP_InputField CreateInput(RectTransform field, RectTransform viewport, Image background, TMP_Text label)
    {
        // TMP creates the caret in OnEnable only when its text component is already assigned.
        field.gameObject.SetActive(false);
        var input = field.gameObject.AddComponent<TMP_InputField>();
        input.targetGraphic = background;
        input.textViewport = viewport;
        input.textComponent = label;
        input.richText = false;
        input.onFocusSelectAll = false;
        input.customCaretColor = true;
        input.caretColor = FlightTheme.Accent;
        input.caretWidth = 3;
        input.selectionColor = new Color32(44, 171, 230, 112);
        field.gameObject.SetActive(true);
        return input;
    }
}
