using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

// The prefab stores the metric index on each label and value.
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
        "Orbital phase measured from perigee at a uniform rate. Compare it with true anomaly to see how the spacecraft speeds up near perigee.",
        "Argument of perigee. The angle from the ascending node to perigee, measured along the orbit. Undefined for circular or equatorial orbits.",
        "The angle from perigee to the spacecraft, measured in the direction of travel. Undefined for a circular orbit.",
        "Rate of change of distance from Earth's center. Positive means moving away from Earth. Negative means moving toward it."
    };

    [SerializeField] private TextMeshProUGUI popup;
    [SerializeField] private RectTransform anchor;
    [SerializeField] private TMP_Text caption;
    [SerializeField] private int metric;
    private string message;

    public void OnPointerEnter(PointerEventData eventData)
    {
        if (!popup || !anchor || !caption || (uint)metric >= Help.Length) return;
        message = $"<color=#67D5F0><b>{caption.text}</b></color>\n{Help[metric]}";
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
