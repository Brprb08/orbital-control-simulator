using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// The two strips share the source order in UIRoot.BindWorkspace.
public sealed class TelemetryTooltip : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    private static readonly string[] Help =
    {
        "Height above the WGS84 ellipsoid. Earth flattens toward the poles, so this can change even in a circular orbit.",
        "Current orbital speed relative to Earth's center.",
        "Closest approach to Earth's center. The value subtracts Earth's equatorial radius (6,378.137 km), so it can differ from WGS84 altitude.",
        "Farthest point from Earth's center. The value subtracts Earth's equatorial radius (6,378.137 km), so it can differ from WGS84 altitude.",
        "Angle between the orbital plane and Earth's equator. Above 90°, the orbit is retrograde.",
        "Estimated time to complete one orbit.",
        "Estimated time until the next closest approach to Earth's center.",
        "Estimated time until the next farthest point from Earth's center.",
        "Half the long axis of the orbital ellipse. For a circular orbit this is the radius measured from Earth's center.",
        "How far the orbit departs from a circle. Zero is circular, and values between zero and one describe ellipses.",
        "Right ascension of the ascending node. The angle along the equator from the inertial reference direction to the northbound crossing.",
        "Orbital phase measured from perigee using a uniform angular rate. It reaches 180° at apogee."
    };

    private TextMeshProUGUI popup;
    private RectTransform anchor;
    private string message;

    internal static void Bind(GameObject strip, TMP_Text[] values)
    {
        var panel = new GameObject("Telemetry help", typeof(RectTransform), typeof(Image));
        var rect = (RectTransform)panel.transform;
        rect.SetParent(strip.transform, false);
        rect.anchorMin = rect.anchorMax = new Vector2(.5f, 1);
        rect.pivot = new Vector2(.5f, 0);
        var background = panel.GetComponent<Image>();
        background.color = new Color32(5, 20, 34, 249);
        background.raycastTarget = false;
        var text = new GameObject("Definition", typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
        text.transform.SetParent(rect, false);
        text.rectTransform.anchorMin = Vector2.zero;
        text.rectTransform.anchorMax = Vector2.one;
        text.rectTransform.offsetMin = new Vector2(16, 12);
        text.rectTransform.offsetMax = new Vector2(-16, -12);
        text.fontSize = 17;
        text.color = new Color32(225, 237, 246, 255);
        text.raycastTarget = false;
        panel.SetActive(false);

        for (int i = 0; i < values.Length && i < Help.Length; i++)
        {
            var value = values[i];
            if (!value) continue;
            var label = strip.transform.Find(value.name.Replace(" value", " label"))?.GetComponent<TMP_Text>();
            if (!label) continue;
            string copy = $"<color=#78DDF4><b>{label.text}</b></color>\n{Help[i]}";
            Attach(label);
            Attach(value);

            void Attach(TMP_Text target)
            {
                target.raycastTarget = true;
                var hover = target.gameObject.AddComponent<TelemetryTooltip>();
                hover.popup = text;
                hover.anchor = value.rectTransform;
                hover.message = copy;
            }
        }
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        var rect = (RectTransform)popup.transform.parent;
        var strip = (RectTransform)rect.parent;
        float width = Mathf.Min(360, strip.rect.width);
        float limit = (strip.rect.width - width) * .5f;
        rect.anchoredPosition = new Vector2(Mathf.Clamp(anchor.anchoredPosition.x, -limit, limit), 10);
        popup.font = anchor.GetComponent<TMP_Text>().font;
        popup.text = message;
        rect.sizeDelta = new Vector2(width, Mathf.Ceil(popup.GetPreferredValues(message, width - 32, Mathf.Infinity).y) + 26);
        rect.gameObject.SetActive(true);
    }

    public void OnPointerExit(PointerEventData eventData) => Hide();
    private void OnDisable() => Hide();

    private void Hide()
    {
        if (popup && popup.text == message) popup.transform.parent.gameObject.SetActive(false);
    }
}
