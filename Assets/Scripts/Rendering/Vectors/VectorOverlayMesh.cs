using UnityEngine;
using UnityEngine.Rendering;

/// <summary>Three arrows and their nameplates share one camera-facing mesh and one material.</summary>
internal sealed class VectorOverlayMesh
{
    internal const int SortOrder = 3;
    private const int MaxQuads = 3 * 10;
    private readonly Vector3[] vertices = new Vector3[MaxQuads * 4];
    private readonly Color32[] colors = new Color32[MaxQuads * 4];
    private readonly Mesh mesh;
    private readonly Material material;
    internal readonly Transform Frame;
    private int count, previousCount;
    private readonly Color32 ink, background;
    private readonly bool linear;

    internal VectorOverlayMesh(Transform parent)
    {
        var go = new GameObject("Orbital vectors", typeof(MeshFilter), typeof(MeshRenderer));
        go.layer = parent.gameObject.layer;
        Frame = go.transform;
        Frame.SetParent(parent, false);
        linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
        ink = Tint(new Color32(3, 14, 23, 208));
        background = Tint(new Color32(4, 21, 34, 238));
        material = new Material(Shader.Find("Sprites/Default"));
        var renderer = go.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
        renderer.sortingOrder = SortOrder;
        mesh = new Mesh { name = "Orbital vectors" };
        mesh.MarkDynamic();
        mesh.vertices = vertices;
        var indices = new int[MaxQuads * 6];
        for (int i = 0, j = 0; i < vertices.Length; i += 4)
        {
            indices[j++] = i;
            indices[j++] = i + 1;
            indices[j++] = i + 2;
            indices[j++] = i;
            indices[j++] = i + 2;
            indices[j++] = i + 3;
        }
        mesh.triangles = indices;
        go.GetComponent<MeshFilter>().sharedMesh = mesh;
    }

    internal void Dispose()
    {
        Object.Destroy(mesh);
        Object.Destroy(material);
    }

    private Color32 Tint(Color color) => linear ? color.linear : color;

    private void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color32 inside, Color32 outside)
    {
        vertices[count] = a;
        vertices[count + 1] = b;
        vertices[count + 2] = c;
        vertices[count + 3] = d;
        colors[count] = colors[count + 1] = inside;
        colors[count + 2] = colors[count + 3] = outside;
        count += 4;
    }

    internal void Arrow(Vector2 tip, Vector2 direction, float scale, Color color)
    {
        Color32 tint = Tint(color);
        Vector2 side = new Vector2(-direction.y, direction.x) * scale;
        Vector2 along = direction * scale;
        var neck = tip - along * 11;
        var wing = tip - along * 16;

        // A fine dark edge keeps the shaft legible against sunlit terrain.
        Quad(-side * 2.5f, neck - side * 2.5f, neck + side * 2.5f, side * 2.5f, ink, ink);
        Quad(-side, neck - side, neck + side, side, tint, tint);
        var clear = tint;
        clear.a = 0;
        for (int sign = -1; sign <= 1; sign += 2)
        {
            Vector2 s = side * sign;
            Quad(s, neck + s, neck + 2 * s, 2 * s, tint, clear);
            Quad(tip + 2 * along, wing + 7.5f * s - 2 * along, neck - along, tip, ink, ink);
        }
        Quad(tip, wing + 6 * side, neck, wing - 6 * side, tint, tint);
    }

    internal void Plate(Rect rect, float scale, Color color, float opacity)
    {
        Color32 fill = background;
        fill.a = (byte)(fill.a * opacity);
        Color32 accent = Tint(color);
        accent.a = (byte)(255 * opacity);
        Vector2 left = new Vector2(rect.xMin, rect.yMax);
        Vector2 right = new Vector2(rect.xMax, rect.yMin);
        Quad(rect.min, left, rect.max, right, fill, fill);
        var stripe = new Vector2(3 * scale, 0);
        Quad(rect.min, left, left + stripe, rect.min + stripe, accent, accent);
    }

    internal void Upload()
    {
        // The index buffer never changes. Collapse unused quads when labels or axes disappear.
        if (count < previousCount) System.Array.Clear(vertices, count, previousCount - count);
        mesh.SetVertices(vertices);
        mesh.SetColors(colors);
        previousCount = count;
        count = 0;
    }
}
