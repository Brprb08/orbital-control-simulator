using UnityEngine;
using UnityEngine.UI;

// Line drawings in a 24 unit square. Rebuilt by the canvas only when the graphic is dirty.
[RequireComponent(typeof(CanvasRenderer))]
internal sealed class FlightGlyph : MaskableGraphic
{
    // Serialized by the flight canvas and its prefabs. Append new entries at the end.
    internal enum Symbol
    {
        Orbit, Book, Flag, Globe, Data, Fit, Fleet, Camera, Radio, Layers, Trash, Arrow, Chart,
        Up, Down, Pause, Play, Hide
    }
    [SerializeField] private Symbol symbol;

    internal void SetSymbol(Symbol value)
    {
        if (symbol == value) return;
        symbol = value;
        SetVerticesDirty();
    }

    internal static void Add(Transform parent, Symbol symbol, float x, float size, Color32 color, float y = 0)
    {
        var glyph = new GameObject(symbol.ToString(), typeof(RectTransform), typeof(FlightGlyph)).GetComponent<FlightGlyph>();
        glyph.symbol = symbol;
        glyph.color = color;
        glyph.raycastTarget = false;
        var r = glyph.rectTransform;
        r.SetParent(parent, false);
        r.anchorMin = r.anchorMax = new Vector2(x > 0 ? 0 : 1, .5f);
        r.anchoredPosition = new Vector2(x, y);
        r.sizeDelta = Vector2.one * size;
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        Color ink = color;
        float scale = rectTransform.rect.width / 24;
        if (scale <= 0) return;
        // At small window sizes a full pixel of feathering can swallow the stroke.
        float feather = Mathf.Min(1.35f, 1 / (scale * (canvas ? canvas.scaleFactor : 1)));

        void Line(Vector2 a, Vector2 b, float width = 1.8f)
        {
            Vector2 tangent = (b - a).normalized;
            Vector2 normal = new(-tangent.y, tangent.x);
            float extension = symbol == Symbol.Chart ? .002f : .22f;
            a -= tangent * extension;
            b += tangent * extension;
            int start = mesh.currentVertCount;
            float half = Mathf.Max(.001f, (width - feather) * .5f);
            for (int i = 0; i < 4; i++)
            {
                bool edge = i == 0 || i == 3;
                Vector2 d = normal * ((i < 2 ? -1 : 1) * (half + (edge ? feather : 0)));
                Color c = ink;
                c.a *= edge ? 0 : Mathf.Min(1, width / feather);
                mesh.AddVert((a + d) * scale, c, Vector2.zero);
                mesh.AddVert((b + d) * scale, c, Vector2.zero);
                if (i == 0) continue;
                int k = start + i * 2;
                mesh.AddTriangle(k-2, k, k-1);
                mesh.AddTriangle(k-1, k, k+1);
            }
        }

        void Path(params float[] p)
        {
            for (int i = 2; i < p.Length; i += 2)
                Line(new Vector2(p[i-2], p[i-1]), new Vector2(p[i], p[i+1]));
        }

        void Ring(float rx, float ry, float angle = 0, float from = 0, float to = 360, float width = 1.7f)
        {
            var rotation = Quaternion.Euler(0, 0, angle);
            int count = Mathf.CeilToInt((to - from) / (symbol == Symbol.Chart ? 2 : 14));
            Vector2 last = default;
            for (int i = 0; i <= count; i++)
            {
                float a = Mathf.Lerp(from, to, i / (float)count) * Mathf.Deg2Rad;
                Vector2 point = rotation * new Vector2(rx * Mathf.Cos(a), ry * Mathf.Sin(a));
                if (i > 0) Line(last, point, width);
                last = point;
            }
        }

        switch (symbol)
        {
            case Symbol.Orbit:
                Ring(6, 6);
                Ring(11.7f, 3.4f, 34, 145, 395, 1.55f);
                break;
            case Symbol.Book:
                Path(0,-8, -4,-6, -10,-6, -10,8, -4,8, 0,6, 4,8, 10,8, 10,-6, 4,-6, 0,-8, 0,6);
                break;
            case Symbol.Flag:
                Path(-7,-10, -7,9, 2,9, 2,6, 9,6, 9,-3, 0,-3, 0,0, -7,0);
                break;
            case Symbol.Globe:
                Ring(9.5f, 9.5f);
                Ring(4.4f, 9.5f);
                Path(-9,0, 9,0);
                break;
            case Symbol.Data:
                Path(-10,0, -5,0, -2,8, 2,-8, 5,0, 10,0);
                break;
            case Symbol.Fit:
                for (int i = -1; i <= 1; i += 2)
                for (int j = -1; j <= 1; j += 2) Path(4*i,9*j, 9*i,9*j, 9*i,4*j);
                Ring(3, 3);
                break;
            case Symbol.Fleet:
                Path(-10,-7, -5,3, 0,-7, -5,-5, -10,-7);
                Path(0,-7, 5,3, 10,-7, 5,-5, 0,-7);
                Path(-4,3, 0,11, 4,3, 0,5, -4,3);
                break;
            case Symbol.Camera:
                Path(-10,-7, -10,6, -5,6, -3,9, 3,9, 5,6, 10,6, 10,-7, -10,-7);
                Ring(3.6f, 3.6f);
                break;
            case Symbol.Radio:
                Ring(1.8f, 1.8f);
                for (int i = 0; i < 360; i += 180)
                {
                    Ring(6, 6, i, -47, 47);
                    Ring(10, 10, i, -47, 47);
                }
                Path(0,-2, 0,-10);
                break;
            case Symbol.Layers:
                Path(-10,4, 0,9, 10,4, 0,-1, -10,4);
                Path(-10,0, 0,-5, 10,0);
                Path(-10,-4, 0,-9, 10,-4);
                break;
            case Symbol.Trash:
                Path(-9,6, 9,6);
                Path(-6,6, -5,-9, 5,-9, 6,6);
                Path(-3,6, -3,9, 3,9, 3,6);
                break;
            case Symbol.Arrow:
                Path(-9,0, 9,0);
                Path(2,7, 9,0, 2,-7);
                break;
            case Symbol.Up:
            case Symbol.Down:
                float tip = symbol == Symbol.Up ? 4 : -4;
                Line(new Vector2(-8, -tip), new Vector2(0, tip), 2.3f);
                Line(new Vector2(0, tip), new Vector2(8, -tip), 2.3f);
                break;
            case Symbol.Pause:
                Line(new Vector2(-4, -7.5f), new Vector2(-4, 7.5f), 3.5f);
                Line(new Vector2(4, -7.5f), new Vector2(4, 7.5f), 3.5f);
                break;
            case Symbol.Play:
                Path(-5,-8, -5,8, 8,0, -5,-8);
                break;
            case Symbol.Hide:
                Path(-10,0, -6,5, -3,6, 0,6.5f, 3,6, 6,5, 10,0, 6,-5, 3,-6, 0,-6.5f, -3,-6, -6,-5, -10,0);
                Ring(3, 3);
                Path(-9,9, 9,-9);
                break;
            case Symbol.Chart:
                // Graticule and flight paths on the title screen, same axis as the globe.
                ink = FlightTheme.Line;
                Ring(9.1f, 9.1f, width:.032f);
                Ring(6.65f, 6.65f, width:.032f);
                for (int i = 0; i < 120; i++)
                {
                    float a = i * Mathf.PI / 60;
                    Vector2 v = new(Mathf.Cos(a), Mathf.Sin(a));
                    Line(v * 9.1f, v * (i % 10 == 0 ? 9.52f : 9.25f), .035f);
                }
                ink = new Color32(112, 173, 208, 74);
                for (int i = -3; i <= 3; i++)
                {
                    float y = 6.35f * Mathf.Sin(i * Mathf.PI / 8);
                    float x = Mathf.Sqrt(6.35f * 6.35f - y * y);
                    Line(new Vector2(-x, y), new Vector2(x, y), .024f);
                    if (i > 0) Ring(x, 6.35f, width:.024f);
                }
                Line(new Vector2(0,-6.35f), new Vector2(0,6.35f), .024f);
                ink = new Color32(133, 176, 204, 155);
                Ring(9.9f, 4.8f, -58, 299, 601, .045f);
                ink = FlightTheme.Accent;
                Ring(11.8f, 3.6f, 31, 118, 307, .055f);
                ink = FlightTheme.Ink;
                Ring(11.8f, 3.6f, 31, 307, 422, .055f);
                Vector2 node = Quaternion.Euler(0,0,31) * new Vector2(11.8f,0);
                ink = FlightTheme.Amber;
                for (int j = 0; j < 32; j++)
                {
                    float angle = j * Mathf.PI / 16;
                    Vector2 ray = new(Mathf.Cos(angle), Mathf.Sin(angle));
                    Line(node, node + ray * .18f, .045f);
                    Line(node + ray * .35f, node + ray * .35f + new Vector2(-ray.y, ray.x) * .07f, .035f);
                }
                break;
        }
    }
}
