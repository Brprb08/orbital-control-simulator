using UnityEngine;
using UnityEngine.UI;

/// <summary>Schematic, with altitude exaggerated to distinguish the launch and target orbits.</summary>
[RequireComponent(typeof(CanvasRenderer))]
public sealed class MissionDiagram : MaskableGraphic
{
    private MissionDefinition mission;
    public void Show(MissionDefinition definition)
    {
        mission = definition;
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        if (mission == null) return;
        ColorUtility.TryParseHtmlString(mission.Elliptical ? MissionGuidance.OuterColor : MissionGuidance.SingleColor, out var outerColor);
        ColorUtility.TryParseHtmlString(MissionGuidance.InnerColor, out var innerColor);
        var pathColor = new Color32(94, 150, 255, 255);
        Vector2 center = new(8, 0);
        const int count = 96;
        float scale = 33f / Mathf.Max(mission.Apogee, mission.Target);
        float target = 24 + mission.Target * scale;
        float inner = 24 + mission.LowTarget * scale;
        float low = 24 + mission.Perigee * scale, high = 24 + mission.Apogee * scale;
        float a = (low + high) / 2, b = Mathf.Sqrt(low * high);
        Vector2 Point(float angle, float x, float y) => center + new Vector2(Mathf.Cos(angle) * x, Mathf.Sin(angle) * y);
        Vector2 Orbit(float angle) => Point(angle, a, b) + Vector2.right * (low - a);

        if (mission.IsEncounter)
        {
            for (int sign = -1; sign <= 1; sign += 2)
            {
                Color color = sign < 0 ? FlightTheme.Amber : FlightTheme.Accent;
                var dir = new Vector2(60, sign * 44);
                Stroke(center - dir, center + dir, color, 2);
                Disc(center - dir * .45f, 6, color);
            }
            return;
        }
        if (mission.IsCoverage)
        {
            Disc(center, 31, new Color32(30, 89, 129, 255));
            for (int plane = -1; plane <= 1; plane++)
            {
                Vector2 Slot(float angle) => center + (Vector2)(Quaternion.Euler(0, 0, 55 * plane) *
                    new Vector3(64 * Mathf.Cos(angle), 24 * Mathf.Sin(angle)));
                for (int i = 0; i < count; i++)
                    Stroke(Slot(i * Mathf.PI / 48), Slot((i + 1) * Mathf.PI / 48), pathColor, 1.5f);
                for (int i = 0; i < 3; i++) Disc(Slot(2 * Mathf.PI * i / 3 + plane * .35f), 4, outerColor);
            }
            return;
        }

        for (int i = 0; i < count; i++)
        {
            float angle = 2 * Mathf.PI * i / count, next = 2 * Mathf.PI * (i + 1) / count;
            Stroke(Orbit(angle), Orbit(next), pathColor, 2);
            if ((mission.AltitudeGoal || (mission.IsRendezvous && mission.Target != mission.Perigee)) && i % 4 < 3) Stroke(Point(angle, target, target), Point(next, target, target), outerColor, 1.6f);
            if (mission.Elliptical && i % 4 < 3) Stroke(Point(angle, inner, inner), Point(next, inner, inner), innerColor, 1.6f);
        }
        Disc(center, 23, new Color32(23, 69, 102, 255));
        Disc(center + new Vector2(-3, 3), 18, new Color32(30, 89, 129, 255));
        if (mission.IsRendezvous)
        {
            // Exaggerate the angular gap so both spacecraft remain legible.
            float offset = Mathf.Sign((float)mission.PhaseDegrees) * Mathf.Max(18, Mathf.Abs((float)mission.PhaseDegrees)) * Mathf.Deg2Rad;
            Disc(Point(offset, target, target), 4, outerColor);
        }
        Disc(Orbit((float)mission.StartAnomaly), 5, Color.white);
        if (mission.AltitudeGoal) Disc(Point(mission.CheckPerigee && !mission.Elliptical ? 0 : Mathf.PI, target, target), 4, outerColor);

        if (mission.Elliptical) Disc(Point(0, inner, inner), 4, innerColor);

        void Stroke(Vector2 from, Vector2 to, Color32 tint, float width)
        {
            int n = mesh.currentVertCount;
            var delta = Vector2.Perpendicular(to - from).normalized * (width / 2);
            mesh.AddVert(from - delta, tint, Vector2.zero);
            mesh.AddVert(from + delta, tint, Vector2.zero);
            mesh.AddVert(to + delta, tint, Vector2.zero);
            mesh.AddVert(to - delta, tint, Vector2.zero);
            mesh.AddTriangle(n, n + 1, n + 2);
            mesh.AddTriangle(n, n + 2, n + 3);
        }

        void Disc(Vector2 at, float radius, Color32 tint)
        {
            int n = mesh.currentVertCount;
            mesh.AddVert(at, tint, Vector2.zero);
            for (int i = 0; i <= 32; i++)
            {
                float angle = i * Mathf.PI / 16;
                mesh.AddVert(at + radius * new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)), tint, Vector2.zero);
                if (i > 0) mesh.AddTriangle(n, n + i + 1, n + i);
            }
        }
    }
}
