using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

[RequireComponent(typeof(CanvasRenderer))]
public sealed class GroundTrackPlot : MaskableGraphic, IPointerClickHandler
{
    internal const int Samples = 360;
    internal const int FleetLimit = 600;
    internal readonly List<Vector3> Positions = new();
    internal readonly List<Vector2> Track = new(Samples * 3 + 1);
    internal readonly List<Vector2> OriginalTrack = new();
    internal int Selected, Now, Coverage;
    internal float Radius, BeamLimit;
    internal bool ShowBeam;
    internal readonly List<float> Limits = new();
    internal Vector3 Sun;
    internal readonly List<Vector3> Sites = new();
    internal int ActiveSite = -1;
    internal int Links;
    internal Action<int, bool> StationClicked;
    private const int Columns = 768, Rows = Columns / 2;
    private Texture2D heatmap;
    private Color32[] pixels;
    private readonly int[] changes = new int[Columns + 1];
    private readonly List<float> longitudes = new();
    private readonly List<float> horizontal = new();
    internal Action<int, Vector3> Picked;
    private const float Width = 1536, Height = Width / 2;
    private static readonly Color32 Gold = new(255, 198, 79, 255);
    private static readonly Color32 Aqua = new(50, 239, 255, 255);
    private static readonly Color32 Ink = new(2, 12, 29, 245);

    // HighPolyEarth UVs place Greenwich on local -X and 90 E on -Z.
    internal static Vector2 Project(Vector3 p) => new(
        Mathf.Atan2(-p.z, -p.x) * (Width / (2 * Mathf.PI)),
        Mathf.Atan2(p.y, Mathf.Sqrt(p.x * p.x + p.z * p.z)) * (Height / Mathf.PI));

    private static Vector3 Direction(Vector2 point)
    {
        float lon = point.x * (2 * Mathf.PI / Width), lat = point.y * (Mathf.PI / Height);
        return new Vector3(-Mathf.Cos(lon) * Mathf.Cos(lat), Mathf.Sin(lat), -Mathf.Sin(lon) * Mathf.Cos(lat));
    }

    internal static string Coordinates(Vector3 p)
    {
        Vector2 degrees = Project(p) * (360 / Width);
        return $"{Mathf.Abs(degrees.y):F2}°{(degrees.y < 0 ? "S" : "N")}    {Mathf.Abs(degrees.x):F2}°{(degrees.x < 0 ? "W" : "E")}";
    }

    public void OnPointerClick(PointerEventData data)
    {
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, data.position,
            data.pressEventCamera, out var p)) return;
        for (int i = 0; i < Sites.Count; i++)
        {
            if ((Project(Sites[i]) - p).sqrMagnitude > 16 * 16) continue;
            StationClicked?.Invoke(i, data.button == PointerEventData.InputButton.Right);
            return;
        }
        if (data.button != PointerEventData.InputButton.Left) return;
        int closest = -1;
        float limit = 16 * 16;
        for (int i = 0; i < Positions.Count; i++)
        {
            var delta = Project(Positions[i]) - p;
            if (delta.sqrMagnitude >= limit) continue;
            limit = delta.sqrMagnitude;
            closest = i;
        }
        Picked?.Invoke(closest, Direction(p));
    }

    // At a fixed latitude the horizon cuts out one interval of longitude.
    // Count starts and ends instead of checking every satellite at every pixel.
    private void HeatRow(float lat)
    {
        Array.Clear(changes, 0, changes.Length);
        float sin = Mathf.Sin(lat), cos = Mathf.Max(0, Mathf.Cos(lat));
        for (int i = 0; i < Positions.Count; i++)
        {
            float threshold = Limits[i] - Positions[i].y * sin;
            float scale = horizontal[i] * cos;
            if (threshold >= scale) continue;
            if (threshold < -scale || scale < 1e-6f)
            {
                changes[0]++;
                continue;
            }
            float half = Mathf.Acos(threshold / scale) * Columns / (2 * Mathf.PI);
            int start = Mathf.FloorToInt(longitudes[i] - half) + 1;
            int end = Mathf.CeilToInt(longitudes[i] + half);
            if (start >= end) continue;
            if (start < 0) { changes[start + Columns]++; start = 0; }
            if (end > Columns) { changes[0]++; changes[end - Columns]--; end = Columns; }
            changes[start]++;
            changes[end]--;
        }
    }

    internal Texture2D RefreshHeatmap()
    {
        if (!heatmap)
        {
            heatmap = new Texture2D(Columns, Rows, TextureFormat.RGBA32, false)
                { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            pixels = new Color32[Columns * Rows];
        }
        longitudes.Clear();
        horizontal.Clear();
        foreach (var pos in Positions)
        {
            // Pixel centers, not grid intersections.
            longitudes.Add((Project(pos).x / Width + .5f) * Columns - .5f);
            horizontal.Add(Mathf.Sqrt(pos.x * pos.x + pos.z * pos.z));
        }
        for (int y = 0; y < Rows; y++)
        {
            HeatRow(((y + .5f) / Rows - .5f) * Mathf.PI);
            int count = 0;
            for (int x = 0; x < Columns; x++)
            {
                count += changes[x];
                pixels[y * Columns + x] = Heat(count);
            }
        }
        heatmap.SetPixels32(pixels);
        heatmap.Apply(false);
        return heatmap;
    }

    protected override void OnDestroy()
    {
        if (heatmap) Destroy(heatmap);
        base.OnDestroy();
    }

    private static Color32 Heat(int count) => count switch
    {
        0 => new Color32(6, 11, 30, 174),
        1 => new Color32(39, 79, 200, 140),
        <= 3 => new Color32(15, 159, 233, 148),
        <= 5 => new Color32(11, 215, 167, 129),
        <= 8 => new Color32(251, 191, 58, 128),
        _ => new Color32(255, 88, 64, 172)
    };

    private void DrawLinks(VertexHelper mesh)
    {
        if (Links == 2) return;
        // Draw focused links last so they stay legible over other stations.
        for (int pass = 0; pass < 2; pass++)
            for (int i = 0; i < Sites.Count; i++)
            {
                bool active = i == ActiveSite;
                if (active != (pass == 1) || (!active && Links == 1)) continue;
                var start = Project(Sites[i]);
                for (int j = 0; j < Positions.Count; j++)
                {
                    if (Vector3.Dot(Positions[j], Sites[i]) <= Limits[j]) continue;
                    bool tracked = j == Selected;
                    var tint = tracked ? Gold : new Color32(137, 255, 211, active ? (byte)245 : (byte)155);
                    float width = tracked ? 4 : active ? 2.8f : 2;
                    var end = Project(Positions[j]);
                    Segment(mesh, start, end, width + 2, new Color32(1, 15, 32, 165));
                    Segment(mesh, start, end, width, tint);
                }
            }
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        if (Positions.Count == 0) return;
        // Soft twilight band, sampled in Earth-fixed space.
        const int columns = 96, rows = 48;
        for (int y = 0; y <= rows; y++)
        {
            for (int x = 0; x <= columns; x++)
            {
                var p = new Vector2(Width * (x / (float)columns - .5f), Height * (y / (float)rows - .5f));
                float night = Sun == Vector3.zero ? 0 : Mathf.Clamp01(.5f - Vector3.Dot(Sun, Direction(p)) * 5);
                var tint = new Color32(2, 14, 36, (byte)(40 + (Coverage == 3 ? 44 : 155) * night));
                int n = mesh.currentVertCount;
                mesh.AddVert(p, tint, Vector2.zero);
                if (x == 0 || y == 0) continue;
                mesh.AddTriangle(n - columns - 2, n - 1, n);
                mesh.AddTriangle(n, n - columns - 1, n - columns - 2);
            }
        }
        for (int x = -768; x <= 768; x += 128)
            Line(mesh, new Vector2(x,-384), new Vector2(x,384), 1, new Color32(176, 221, 247, 54));
        for (int y = -384; y <= 384; y += 128)
            Line(mesh, new Vector2(-768,y), new Vector2(768,y), y == 0 ? 2 : 1, new Color32(176, 221, 247, 72));

        if (Coverage == 2 && Positions.Count <= FleetLimit)
        {
            // Stay below Unity's UI mesh limit even for a 1000-satellite fleet.
            int count = Mathf.Max(1, Positions.Count - 1);
            int resolution = Mathf.Min(64, 7700 / count);
            for (int i = 0; i < Positions.Count; i++)
                if (i != Selected) Footprint(mesh, Positions[i], Limits[i], resolution, new Color32(195, 147, 255, 98), 1.5f);
        }
        if (Coverage == 1 || Coverage == 2)
        {
            if (ShowBeam && BeamLimit < Limits[Selected])
                Footprint(mesh, Positions[Selected], BeamLimit, 144, new Color32(93, 221, 255, 220), 2, true);
            Footprint(mesh, Positions[Selected], Limits[Selected], 144, new Color32(255, 211, 109, 230), 2);
        }

        DrawLinks(mesh);
        for (int i = 1; i < OriginalTrack.Count; i += 2)
            Segment(mesh, OriginalTrack[i-1], OriginalTrack[i], 3, new Color32(255, 203, 128, 190));
        for (int i = 1; i < Track.Count; i++)
        {
            if (i <= Now && i % 5 >= 3) continue;
            Segment(mesh, Track[i-1], Track[i], i <= Now ? 2.5f : 3.5f,
                i <= Now ? new Color32(228, 240, 255, 220) : Aqua);
        }
        for (int i = Now + Samples / 8; i < Track.Count; i += Samples / 4)
        {
            var p = Track[i];
            var step = p - Track[i - 1];
            if (step.sqrMagnitude < .05f || step.sqrMagnitude > 1600) continue;
            var t = step.normalized;
            var side = new Vector2(-t.y, t.x) * 7;
            var tip = p + t * 7;
            Line(mesh, p - t * 7 + side, tip, 4, Aqua);
            Line(mesh, p - t * 7 - side, tip, 4, Aqua);
        }
        for (int i = 0; i < Positions.Count; i++)
        {
            if (i == Selected) continue;
            var point = Project(Positions[i]);
            Diamond(mesh, point, 8, Ink);
            Diamond(mesh, point, 5, new Color32(220, 169, 255, 255));
        }
        for (int i = 0; i < Sites.Count; i++)
        {
            var p = Project(Sites[i]);
            if (i == ActiveSite) Diamond(mesh, p, 19, Color.white);
            var mint = new Color32(118, 255, 201, 255);
            Diamond(mesh, p, 12, Ink);
            Line(mesh, p - Vector2.right * 10, p + Vector2.right * 10, 4, mint);
            Line(mesh, p - Vector2.up * 10, p + Vector2.up * 10, 4, mint);
        }
        var center = Project(Positions[Selected]);
        Diamond(mesh, center, 19, Ink);
        Diamond(mesh, center, 15, Gold);
        Diamond(mesh, center, 8, Ink);
        Diamond(mesh, center, 5, Color.white);
    }

    private void Footprint(VertexHelper mesh, Vector3 satellite, float limit, int steps, Color32 tint, float width, bool dashed = false)
    {
        if (satellite.magnitude <= Radius) return;
        var outward = satellite.normalized;
        var u = Vector3.Cross(outward, Mathf.Abs(outward.y) < .9f ? Vector3.up : Vector3.right).normalized;
        var v = Vector3.Cross(outward, u);
        float cos = limit / satellite.magnitude;
        if (cos >= 1) return;
        float sin = Mathf.Sqrt(1 - cos * cos);
        var last = Project(outward * cos + u * sin);
        for (int i = 1; i <= steps; i++)
        {
            float t = i * 2 * Mathf.PI / steps;
            var next = Project(outward * cos + (u * Mathf.Cos(t) + v * Mathf.Sin(t)) * sin);
            if (!dashed || i % 2 == 0) Segment(mesh, last, next, width, tint);
            last = next;
        }
    }

    private static void Segment(VertexHelper mesh, Vector2 a, Vector2 b, float width, Color32 tint)
    {
        if (Mathf.Abs(b.x - a.x) > Width / 2)
        {
            // Draw the same short segment on both clipped edges of the date line.
            var offset = Vector2.right * (a.x < b.x ? Width : -Width);
            Line(mesh, a + offset, b, width, tint);
            b -= offset;
        }
        Line(mesh, a, b, width, tint);
    }

    private static void Line(VertexHelper mesh, Vector2 a, Vector2 b, float width, Color32 tint)
    {
        var direction = (b - a).normalized * (.5f * width);
        var side = new Vector2(-direction.y, direction.x);
        Quad(mesh, a - side, a + side, b + side, b - side, tint);
    }

    private static void Diamond(VertexHelper mesh, Vector2 p, float r, Color32 tint) =>
        Quad(mesh, p + Vector2.up * r, p + Vector2.right * r, p - Vector2.up * r, p - Vector2.right * r, tint);

    private static void Quad(VertexHelper mesh, Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color32 tint)
    {
        int i = mesh.currentVertCount;
        mesh.AddVert(a, tint, Vector2.zero);
        mesh.AddVert(b, tint, Vector2.zero);
        mesh.AddVert(c, tint, Vector2.zero);
        mesh.AddVert(d, tint, Vector2.zero);
        mesh.AddTriangle(i, i + 1, i + 2);
        mesh.AddTriangle(i + 2, i + 3, i);
    }
}
