using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// A single batched graphic for either the station strip or the two pass curves.
[RequireComponent(typeof(CanvasRenderer))]
public sealed class PassGraphic : MaskableGraphic, IPointerMoveHandler, IPointerEnterHandler,
    IPointerExitHandler, IPointerClickHandler, IDragHandler
{
    internal int[] Serving;
    internal StationPass Pass;
    internal Action<float, bool> Inspect;
    internal Action Leave;
    private static readonly Color32 Green = new(53, 222, 193, 255);
    private static readonly Color32 Coral = new(239, 123, 92, 255);
    private static readonly Color32 Gold = new(255, 202, 93, 255);
    private static readonly Color32 Blue = new(99, 220, 255, 255);

    private void Point(PointerEventData e, bool pin)
    {
        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, e.position,
            e.enterEventCamera, out var local))
            Inspect?.Invoke(Mathf.InverseLerp(rectTransform.rect.xMin, rectTransform.rect.xMax, local.x), pin);
    }
    public void OnPointerEnter(PointerEventData e) => Point(e, false);
    public void OnPointerMove(PointerEventData e) => Point(e, false);
    public void OnPointerExit(PointerEventData e) => Leave?.Invoke();
    public void OnPointerClick(PointerEventData e) => Point(e, true);
    public void OnDrag(PointerEventData e) => Point(e, true);

    private static void Quad(VertexHelper mesh, Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color32 tint)
    {
        int n = mesh.currentVertCount;
        mesh.AddVert(a, tint, Vector2.zero);
        mesh.AddVert(b, tint, Vector2.zero);
        mesh.AddVert(c, tint, Vector2.zero);
        mesh.AddVert(d, tint, Vector2.zero);
        mesh.AddTriangle(n, n + 1, n + 2);
        mesh.AddTriangle(n, n + 2, n + 3);
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        var r = rectTransform.rect;
        if (Serving != null)
        {
            for (int i = 0; i < Serving.Length;)
            {
                int j = i + 1;
                while (j < Serving.Length && (Serving[j] == 0) == (Serving[i] == 0)) j++;
                float a = r.xMin + r.width * i / Serving.Length;
                float b = r.xMin + r.width * j / Serving.Length;
                Quad(mesh, new(a, r.yMin), new(a, r.yMax), new(b, r.yMax), new(b, r.yMin), Serving[i] == 0 ? Coral : Green);
                i = j;
            }
            return;
        }
        if (Pass == null) return;
        for (int k = 0; k < 2; k++)
        {
            float y = r.yMax - 80 - k * 110;
            Quad(mesh, new(r.xMin, y), new(r.xMin, y+70), new(r.xMax, y+70), new(r.xMax, y), new Color32(14, 43, 62, 255));
            Vector2 last = default;
            for (int i = 0; i < Pass.Samples.Length; i++)
            {
                var p = Pass.Samples[i];
                double span = Pass.High - Pass.Low;
                double f = k == 0 ? p.Elevation / 90 : span < .01 ? .5 : (p.Altitude - Pass.Low) / span;
                var next = new Vector2(r.xMin + r.width * i / (Pass.Samples.Length - 1), y + (float)f * 70);
                if (i > 0)
                {
                    Vector2 side = Vector2.Perpendicular(next - last).normalized * 1.6f;
                    Quad(mesh, last - side, last + side, next + side, next - side, k == 0 ? Blue : Gold);
                }
                last = next;
            }
        }
    }
}
