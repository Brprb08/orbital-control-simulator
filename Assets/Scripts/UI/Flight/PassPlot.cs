using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UI;

// Local projection at closest approach. The miss vector is vertical, the
// horizontal axis follows relative motion. Equal time spans on both tracks.
[RequireComponent(typeof(CanvasRenderer))]
public sealed class PassPlot : MaskableGraphic
{
    private Vector2 a, b, va, vb;
    private bool valid;

    internal void Show(ConjunctionSweep.Pass? pass, bool reverse)
    {
        valid = pass.HasValue;
        SetVerticesDirty();
        if (!valid) return;
        var p = pass.Value;
        var up = math.normalizesafe(p.Offset, new double3(0, 1, 0));
        var along = p.VelocityA - p.VelocityB;
        var right = math.normalizesafe(along - up * math.dot(up, along), new double3(1, 0, 0));
        Vector2 Project(double3 v) => new((float)math.dot(v, right), (float)math.dot(v, up));
        va = Project(reverse ? p.VelocityB : p.VelocityA);
        vb = Project(reverse ? p.VelocityA : p.VelocityB);
        // Fit the time span to the separation so near misses do not look like impacts.
        float scale = 143 / Mathf.Max(.000001f, Mathf.Abs(va.x), Mathf.Abs(vb.x),
            Mathf.Abs(va.y) * 4.5f, Mathf.Abs(vb.y) * 4.5f);
        va *= scale;
        vb *= scale;
        a = Vector2.up * (p.Meters < .01 ? 0 : 21);
        b = -a;
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        if (!valid) return;
        void Line(Vector2 p, Vector2 q, Color32 color, float width)
        {
            var v = Vector2.Perpendicular((q - p).normalized) * width * .5f;
            int i = mesh.currentVertCount;
            mesh.AddVert(p - v, color, Vector2.zero);
            mesh.AddVert(p + v, color, Vector2.zero);
            mesh.AddVert(q + v, color, Vector2.zero);
            mesh.AddVert(q - v, color, Vector2.zero);
            mesh.AddTriangle(i, i+1, i+2);
            mesh.AddTriangle(i, i+2, i+3);
        }
        void Path(Vector2 p, Vector2 v, Color32 color)
        {
            Line(p - v, p + v, color, 2);
            var tip = p + v;
            var arrow = 10 * v.normalized;
            var side = Vector2.Perpendicular(arrow) * .48f;
            Line(tip - arrow + side, tip, color, 2);
            Line(tip - arrow - side, tip, color, 2);
            Line(p - Vector2.up * 5, p + Vector2.up * 5, color, 10);
        }
        Line(a, b, FlightTheme.Muted, 1);
        Path(a, va, FlightTheme.Accent);
        Path(b, vb, FlightTheme.Amber);
    }
}
