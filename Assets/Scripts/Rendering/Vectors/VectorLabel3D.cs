using TMPro;
using UnityEngine;

/// <summary>Existing scene text, anchored in the tracked body's camera-facing pixel frame.</summary>
public class VectorLabel3D : MonoBehaviour
{
    [SerializeField] private TextMeshPro label;
    [SerializeField] private string labelText = "Label";
    private Transform anchor;
    private float textWidth;
    private float lastScale;

    internal void Initialize(Transform frame, Color color)
    {
        if (!label) return;
        anchor = transform;
        anchor.SetParent(frame, false);
        anchor.localRotation = Quaternion.identity;
        label.text = labelText;
        label.fontSize = 10; // One world unit per em for 3D TMP.
        label.alignment = TextAlignmentOptions.Center;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.color = Color.Lerp(color, Color.white, .48f);
        label.renderer.sortingOrder = VectorOverlayMesh.SortOrder + 1;
        textWidth = label.GetPreferredValues(labelText).x;
        lastScale = 0;
        HideImmediate();
    }

    internal float Width(float scale) => (Mathf.Ceil(textWidth * 18) + 22) * scale;

    internal void Show(Vector2 center, float scale, float opacity)
    {
        if (!label) return;
        anchor.localPosition = center;
        if (lastScale != scale)
        {
            anchor.localScale = Vector3.one * (18 * scale);
            lastScale = scale;
        }
        if (label.alpha != opacity) label.alpha = opacity;
        if (!label.gameObject.activeSelf) label.gameObject.SetActive(true);
    }

    public void HideImmediate()
    {
        if (label && label.gameObject.activeSelf) label.gameObject.SetActive(false);
    }
}
