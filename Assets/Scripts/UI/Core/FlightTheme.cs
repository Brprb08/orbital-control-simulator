using UnityEngine;
using UnityEngine.UI;

// Common finishes for serialized controls and the panels created on demand.
internal static class FlightTheme
{
    internal static readonly Color32 Canvas = new(6, 11, 19, 255);
    internal static readonly Color32 Surface = new(16, 25, 38, 244);
    internal static readonly Color32 Shelf = new(25, 38, 54, 255);
    internal static readonly Color32 Control = new(38, 55, 75, 255);
    internal static readonly Color32 Line = new(62, 84, 107, 255);
    internal static readonly Color32 Field = new(8, 16, 27, 255);
    internal static readonly Color32 Active = new(22, 75, 84, 255);
    internal static readonly Color32 Primary = new(9, 107, 112, 255);
    internal static readonly Color32 Ink = new(242, 247, 252, 255);
    internal static readonly Color32 Muted = new(173, 193, 214, 255);
    internal static readonly Color32 Glass = new(51, 73, 98, 216);
    internal static readonly Color32 GlassActive = new(36, 130, 135, 255);
    internal static readonly Color32 Accent = new(98, 238, 216, 255);
    internal static readonly Color32 Good = new(125, 238, 178, 255);
    internal static readonly Color32 Member = new(220, 169, 255, 255);
    internal static readonly Color32 Amber = new(255, 197, 112, 255);
    internal static readonly Color32 Danger = new(97, 44, 54, 255);
    internal static readonly Color32 Coral = new(255, 151, 141, 255);

    internal static readonly Color DisabledTint = new(.48f, .48f, .48f, .46f);

    // The same nine-slice artwork is assigned directly on the scene and prefab controls.
    private static Sprite controlSprite, panelSprite, glassSprite;

    internal static void Toolbar(Button button)
    {
        if (!glassSprite) glassSprite = Resources.Load<Sprite>("Flight glass");
        button.image.sprite = glassSprite;
        button.image.type = Image.Type.Sliced;
        button.image.color = Color.white;
        var colors = ColorBlock.defaultColorBlock;
        colors.normalColor = Glass;
        colors.highlightedColor = new Color32(78, 131, 156, 255);
        colors.pressedColor = new Color32(34, 103, 117, 255);
        colors.selectedColor = new Color32(67, 103, 130, 237);
        colors.disabledColor = new Color32(41, 56, 77, 189);
        colors.fadeDuration = .11f;
        button.colors = colors;
    }

    internal static void Finish(Image image, Color color, bool panel = false)
    {
        if (!image) return;
        ref Sprite sprite = ref (panel ? ref panelSprite : ref controlSprite);
        if (!sprite) sprite = Resources.Load<Sprite>(panel ? "Flight panel" : "Flight control");
        image.sprite = sprite;
        image.type = Image.Type.Sliced;
        image.color = color;
    }

    internal static void Panel(RectTransform rect) =>
        Finish(rect.gameObject.AddComponent<Image>(), Surface, panel: true);

    internal static void OverlayTint(Button target, bool visible)
    {
        if (!target) return;
        if (target.image) target.image.color = visible ? Active : Control;
        Feedback(target);
    }

    internal static void Feedback(Selectable control)
    {
        var colors = ColorBlock.defaultColorBlock;
        colors.colorMultiplier = 1.45f;
        colors.normalColor = Color.white / colors.colorMultiplier;
        colors.highlightedColor = new Color(.90f, .95f, 1f, .69f);
        colors.selectedColor = new Color(.76f, .83f, .9f, .69f);
        colors.pressedColor = new Color(.5f, .58f, .62f, .69f);
        colors.disabledColor = DisabledTint;
        colors.fadeDuration = .08f;
        control.transition = Selectable.Transition.ColorTint;
        control.colors = colors;
    }

    private static Image Plate(Transform parent, string name, Color32 color)
    {
        var image = new GameObject(name, typeof(RectTransform), typeof(Image)).GetComponent<Image>();
        image.transform.SetParent(parent, false);
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    internal static void Stretch(RectTransform r, float left = 0, float bottom = 0, float right = 0, float top = 0)
    {
        r.anchorMin = Vector2.zero;
        r.anchorMax = Vector2.one;
        r.offsetMin = new Vector2(left, bottom);
        r.offsetMax = new Vector2(-right, -top);
    }

    internal static void Rule(RectTransform parent, Color32 color, bool top = true, float height = 1.5f)
    {
        var r = Plate(parent, "Rule", color).rectTransform;
        float y = top ? 1 : 0;
        r.anchorMin = new Vector2(0, y);
        r.anchorMax = new Vector2(1, y);
        r.pivot = new Vector2(.5f, y);
        r.sizeDelta = new Vector2(0, height);
        r.anchoredPosition = Vector2.zero;
    }
}
