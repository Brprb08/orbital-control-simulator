using UnityEngine;
using UnityEngine.UI;

// Common finishes for serialized controls and the panels created on demand.
internal static class FlightTheme
{
    internal static readonly Color32 Canvas = new(9, 15, 24, 255);
    internal static readonly Color32 Surface = new(18, 28, 41, 255);
    internal static readonly Color32 Shelf = new(24, 37, 52, 255);
    internal static readonly Color32 Control = new(36, 53, 72, 255);
    internal static readonly Color32 Line = new(52, 73, 94, 255);
    internal static readonly Color32 Field = new(11, 20, 32, 255);
    internal static readonly Color32 Active = new(24, 79, 102, 255);
    internal static readonly Color32 Primary = new(16, 104, 135, 255);
    internal static readonly Color32 Ink = new(237, 244, 250, 255);
    internal static readonly Color32 Muted = new(166, 187, 207, 255);
    internal static readonly Color32 Accent = new(103, 213, 240, 255);
    internal static readonly Color32 Good = new(119, 230, 174, 255);
    internal static readonly Color32 Member = new(220, 169, 255, 255);
    internal static readonly Color32 Amber = new(255, 193, 102, 255);
    internal static readonly Color32 Danger = new(97, 44, 54, 255);
    internal static readonly Color32 Coral = new(255, 151, 141, 255);

    internal static readonly Color DisabledTint = new(.46f, .46f, .46f, .42f);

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

    internal static void Flat(Image image, Color32 color)
    {
        if (!image) return;
        image.sprite = null;
        image.type = Image.Type.Simple;
        image.color = color;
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
