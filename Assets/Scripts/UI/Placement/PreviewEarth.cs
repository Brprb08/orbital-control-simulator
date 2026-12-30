using UnityEngine;
using UnityEngine.UI;

// A textured hemisphere for the orthographic placement view. The map and globe
// use the same Earth UVs (Greenwich on local -X, east toward -Z).
internal sealed class PreviewEarth : RawImage
{
    private const int Columns = 96, Rows = 48;
    private static readonly Vector3[] normals = BuildNormals();
    private Quaternion rotation;
    private float radius;

    private static Vector3[] BuildNormals()
    {
        var result = new Vector3[(Columns + 1) * (Rows + 1)];
        for (int y = 0; y <= Rows; y++)
        for (int x = 0; x <= Columns; x++)
            result[y * (Columns + 1) + x] = Wgs84.SurfaceNormalRadians(
                (x / (float)Columns - .5f) * 2 * Mathf.PI, (y / (float)Rows - .5f) * Mathf.PI);
        return result;
    }

    internal void SetView(Quaternion view, float size)
    {
        rotation = view;
        radius = size;
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        for (int y = 0; y <= Rows; y++)
        for (int x = 0; x <= Columns; x++)
        {
            int i = y * (Columns + 1) + x;
            var p = rotation * normals[i];
            float light = Mathf.Clamp01(.35f - .48f * p.z + .19f * p.y - .13f * p.x);
            var tint = new Color(.82f * light, .95f * light, light, 1);
            mesh.AddVert(new Vector3(p.x, p.y) * radius, tint, new Vector2(x / (float)Columns, y / (float)Rows));
            if (x == 0 || y == 0 || p.z > .15f) continue;
            int prev = i - Columns - 1;
            if ((rotation * (normals[i] + normals[prev-1])).z > 0) continue;
            mesh.AddTriangle(prev - 1, i - 1, i);
            mesh.AddTriangle(i, prev, prev - 1);
        }
    }
}
