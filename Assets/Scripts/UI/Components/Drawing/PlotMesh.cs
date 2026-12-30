using UnityEngine;
using UnityEngine.UI;

// All flight plots use the same untextured geometry in canvas coordinates.
internal static class PlotMesh
{
    internal static void Quad(VertexHelper mesh, Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color32 tint)
    {
        int n = mesh.currentVertCount;
        mesh.AddVert(a, tint, Vector2.zero);
        mesh.AddVert(b, tint, Vector2.zero);
        mesh.AddVert(c, tint, Vector2.zero);
        mesh.AddVert(d, tint, Vector2.zero);
        mesh.AddTriangle(n, n + 1, n + 2);
        mesh.AddTriangle(n, n + 2, n + 3);
    }

    internal static void Line(VertexHelper mesh, Vector2 a, Vector2 b, Color32 tint, float width)
    {
        var side = Vector2.Perpendicular(b - a).normalized * (width * .5f);
        Quad(mesh, a - side, a + side, b + side, b - side, tint);
    }

    internal static void SoftLine(VertexHelper mesh, Vector2 a, Vector2 b, Color32 tint, float width, float pixel)
    {
        var normal = Vector2.Perpendicular(b - a).normalized;
        Section(mesh, a, normal, width, pixel, tint, false);
        Section(mesh, b, normal, width, pixel, tint, true);
    }

    // A continuous strip avoids cracks and double-bright joins when hundreds
    // of samples project to a few pixels. Fade the outside edge over one pixel.
    internal static void Trace(VertexHelper mesh, Vector2[] points, int count,
        Color32 start, Color32 end, float width, float pixel)
    {
        if (count < 2) return;
        Vector2 previous = points[0];
        for (int i = 0; i < count; i++)
        {
            var next = points[Mathf.Min(i + 1, count - 1)];
            var tangent = next - previous;
            if (tangent.sqrMagnitude < 1e-8f) tangent = points[i] - previous;
            var normal = Vector2.Perpendicular(tangent).normalized;
            Section(mesh, points[i], normal, width, pixel,
                Color32.Lerp(start, end, (float)i / (count - 1)), i != 0);
            previous = points[i];
        }
    }

    internal static void Ring(VertexHelper mesh, Vector2 center, float radius, Color32 tint, float width,
        float pixel, int parts)
    {
        for (int i = 0; i <= parts; i++)
        {
            float angle = 2 * Mathf.PI * i / parts;
            var normal = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            Section(mesh, center + normal * radius, normal, width, pixel, tint, i != 0, radius);
        }
    }

    private static void Section(VertexHelper mesh, Vector2 position, Vector2 normal, float width,
        float pixel, Color32 tint, bool join, float radius = float.PositiveInfinity)
    {
        var clear = tint;
        clear.a = 0;
        int n = mesh.currentVertCount;
        float core = Mathf.Max(0, (width - pixel) * .5f);
        float edge = core + pixel;
        mesh.AddVert(position - normal * Mathf.Min(edge, radius), radius <= .5f * width ? tint : clear, Vector2.zero);
        mesh.AddVert(position - normal * Mathf.Min(core, radius), tint, Vector2.zero);
        mesh.AddVert(position + normal * core, tint, Vector2.zero);
        mesh.AddVert(position + normal * edge, clear, Vector2.zero);
        if (!join) return;
        for (int i = n; i < n + 3; i++)
        {
            mesh.AddTriangle(i - 4, i - 3, i);
            mesh.AddTriangle(i - 3, i + 1, i);
        }
    }
}
