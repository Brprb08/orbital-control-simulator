using UnityEngine;
using UnityEngine.UI;

[RequireComponent(typeof(CanvasRenderer))]
public class UICircle : Graphic
{
    [SerializeField, Range(8, 128)]
    private int _segments = 48;

    [SerializeField, Range(0.01f, 0.5f)]
    private float _radiusFactor = 0.075f; // 0.5 = touches edges of rect

    [SerializeField, Tooltip("An optional outer ring. Leave transparent for a plain dot.")]
    private Color _ringColor = Color.clear;

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();
        Rect rect = GetPixelAdjustedRect();
        float radius = Mathf.Min(rect.width, rect.height) * _radiusFactor;
        if (radius <= 0) return;
        float feather = Mathf.Min(radius * .12f, .6f / (canvas ? canvas.scaleFactor : 1));
        bool ring = _ringColor.a > 0;
        int stride = ring ? 6 : 2;
        Color edge = ring ? _ringColor : color;
        Color clear = edge;
        clear.a = 0;
        vh.AddVert(rect.center, color, Vector2.zero);

        for (int i = 0; i <= _segments; i++)
        {
            float angle = i * (Mathf.PI * 2 / _segments);
            Vector2 ray = new(Mathf.Cos(angle), Mathf.Sin(angle));
            int start = vh.currentVertCount;
            if (ring)
            {
                // A dark gap keeps the centre readable against both Earth and the orbit line.
                vh.AddVert(rect.center + ray * (.40f * radius - feather), color, Vector2.zero);
                vh.AddVert(rect.center + ray * (.40f * radius + feather), Color.black, Vector2.zero);
                vh.AddVert(rect.center + ray * (.78f * radius - feather), Color.black, Vector2.zero);
                vh.AddVert(rect.center + ray * (.78f * radius + feather), edge, Vector2.zero);
            }
            vh.AddVert(rect.center + ray * (radius - feather), edge, Vector2.zero);
            vh.AddVert(rect.center + ray * (radius + feather), clear, Vector2.zero);
            if (i == 0) continue;
            vh.AddTriangle(0, start - stride, start);
            for (int j = start; j < start + stride - 1; j++)
            {
                vh.AddTriangle(j - stride, j - stride + 1, j);
                vh.AddTriangle(j, j - stride + 1, j + 1);
            }
        }
    }
}
