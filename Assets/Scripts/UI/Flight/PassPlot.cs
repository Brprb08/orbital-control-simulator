using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UI;

// A local, target-relative view. Put the miss vector up and relative motion to
// the right in each frame. Coast and maneuver share one physical distance scale.
[RequireComponent(typeof(CanvasRenderer))]
public sealed class PassPlot : MaskableGraphic
{
    private const int ArcSections = 48;
    private readonly Vector2[] arc = new Vector2[ArcSections + 1];
    private bool valid, tangent;
    private float limit, gap;

    internal void Show(ConjunctionSweep.Pass? pass, double thresholdMeters, double spanMeters)
    {
        valid = pass.HasValue;
        SetVerticesDirty();
        if (!valid) return;

        var p = pass.Value;
        gap = (float)(p.Meters / spanMeters);
        limit = (float)(thresholdMeters / spanMeters);
        // A minimum at cutoff or the end of the forecast can still be closing
        // or receding. Only draw a flyby tangent at a true closest approach.
        var motion = p.VelocityA - p.VelocityB;
        tangent = !p.ClosingAtEnd && math.lengthsq(motion) > 0 &&
            math.abs(math.dot(math.normalizesafe(motion), math.normalizesafe(p.Offset))) < .001;
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        if (!valid) return;
        float pixel = 1 / Mathf.Max(.01f, canvas ? canvas.scaleFactor : 1);
        Rect bounds = rectTransform.rect;
        float height = Mathf.Min(bounds.height - 30, bounds.width / 2 - 10);
        if (height <= 0) return;
        var origin = new Vector2(bounds.center.x, bounds.yMin + 14);
        var ship = origin + Vector2.up * (height * gap);
        float radius = height * limit;
        var shade = FlightTheme.Amber;
        shade.a = 20;
        for (int i = 0; i <= ArcSections; i++)
        {
            float angle = Mathf.PI * i / ArcSections;
            arc[i] = origin + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
            if (i > 0)
                PlotMesh.Quad(mesh, arc[i - 1], arc[i], new Vector2(arc[i].x, origin.y),
                    new Vector2(arc[i - 1].x, origin.y), shade);
        }

        void Line(Vector2 p, Vector2 q, Color32 color, float width) => PlotMesh.SoftLine(mesh, p, q, color, width, pixel);
        var edge = FlightTheme.Amber;
        edge.a = 175;
        PlotMesh.Trace(mesh, arc, arc.Length, edge, edge, 1.5f, pixel);
        var reach = Vector2.right * (bounds.width / 2 - 12);
        Line(origin - reach, origin + reach, FlightTheme.Line, 1.5f);
        Line(origin, ship, FlightTheme.Muted, 1.5f);
        if (tangent)
        {
            var tip = ship + reach;
            Line(ship - reach, tip, FlightTheme.Accent, 2);
            Line(tip + new Vector2(-12, 6), tip, FlightTheme.Accent, 2);
            Line(tip + new Vector2(-12, -6), tip, FlightTheme.Accent, 2);
        }
        // A ring and a central dot remain distinguishable even on impact.
        PlotMesh.Ring(mesh, origin, 8, FlightTheme.Amber, 2.5f, pixel, 32);
        PlotMesh.Ring(mesh, ship, 2.5f, FlightTheme.Accent, 5, pixel, 24);
    }
}
