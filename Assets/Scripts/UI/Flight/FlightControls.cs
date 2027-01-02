using TMPro;
using UnityEngine;
using UnityEngine.UI;

// The map and fleet screens share editable templates. The caller supplies the live data.
internal static class FlightControls
{
    internal const string Cyan = "<color=#62EED8>";
    private static TMP_Text labelTemplate;
    private static Button buttonTemplate;

    internal static RectTransform OperationsScreen(Transform parent, string title)
    {
        var sky = Object.Instantiate(Resources.Load<RawImage>("Operations backdrop"), parent, false);
        sky.name = title;
        return sky.rectTransform;
    }

    internal static RectTransform OperationsLayer(Transform parent, string title, float y, float w, float h)
    {
        var layer = OperationsScreen(parent, title);
        layer.anchorMin = layer.anchorMax = new Vector2(.5f, .5f);
        FlightPanelStyle.Place(layer, 0, y, w, h);
        return layer;
    }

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
        if (!labelTemplate) labelTemplate = Resources.Load<TMP_Text>("Operations label");
        var label = Object.Instantiate(labelTemplate, parent, false);
        label.name = "Label";
        FlightPanelStyle.Place(label, x, y, width, size * 2.7f);
        label.alignment = alignment;
        label.fontSizeMax = size;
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
        if (!buttonTemplate) buttonTemplate = Resources.Load<Button>("Operations button");
        var button = Object.Instantiate(buttonTemplate, parent, false);
        button.name = caption.Length > 0 ? caption : "Coverage";
        FlightPanelStyle.Place(button, x, y, width, 52);
        button.onClick.AddListener(click);
        var label = Caption(button);
        label.rectTransform.sizeDelta = new Vector2(width - 12, 54);
        label.text = caption;
        return label;
    }

    internal static TMP_InputField CreateInput(RectTransform field, RectTransform viewport, Image background, TMP_Text label)
    {
        // TMP creates the caret in OnEnable only when its text component is already assigned.
        field.gameObject.SetActive(false);
        FlightTheme.Finish(background, background.color);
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
