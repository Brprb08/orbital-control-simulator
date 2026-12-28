using UnityEngine;
using UnityEngine.UI;

// Orthographic hemisphere using the same equirectangular Earth texture as Ground Track.
// No second camera, render target, animation or change to the simulation clock.
internal sealed class MenuGlobe : RawImage
{
    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        const int steps = 88;
        float radius = rectTransform.rect.width * .5f;
        var light = new Vector3(-.66f, .73f, .18f).normalized;
        for (int y = 0; y <= steps; y++)
        {
            float v = y / (float)steps;
            float lat = (v - .5f) * Mathf.PI;
            for (int x = 0; x <= steps; x++)
            {
                float u = x / (float)steps;
                float lon = (u - .5f) * Mathf.PI;
                Vector3 normal = new(Mathf.Sin(lon) * Mathf.Cos(lat), Mathf.Sin(lat), Mathf.Cos(lon) * Mathf.Cos(lat));
                float sun = Mathf.SmoothStep(.08f, 1, Vector3.Dot(normal, light) + .24f);
                var tint = Color.Lerp(new Color(.12f,.24f,.42f), new Color(.72f,.89f,1), sun);
                mesh.AddVert((Vector2)normal * radius, tint, new Vector2(.25f + u * .5f, v));
                if (x == 0 || y == 0) continue;
                int i = mesh.currentVertCount - 1;
                mesh.AddTriangle(i - steps - 2, i - 1, i);
                mesh.AddTriangle(i - steps - 2, i, i - steps - 1);
            }
        }
    }
}
