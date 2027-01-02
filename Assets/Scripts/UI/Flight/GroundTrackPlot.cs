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
    internal CoverageSurvey Survey;
    internal int SurveyHour;
    internal SurveyRegion? Region;
    internal SurfaceSurvey LiveSurvey;
    internal int SurveyCell = -1;
    internal Action<double, double> SurveyClicked;
    internal float Radius, BeamLimit;
    internal CoverageMask Mask;
    internal Func<int, StationRule> RuleAt;
    internal readonly List<Vector3> Caps = new();

    internal void ResetPositions(CoverageMask mask, float radius)
    {
        foreach (var row in linkRows) row.Samples = -1;
        Mask = mask;
        Radius = radius;
        Positions.Clear();
        Caps.Clear();
        Limits.Clear();
    }

    internal void AddPosition(Vector3 position)
    {
        Positions.Add(position);
        var cap = Wgs84.CoverageVector(position.ToDouble3(), Radius).ToVector3();
        Caps.Add(cap);
        Limits.Add(Mask.Limit(cap.magnitude, Radius));
    }
    internal bool ShowBeam;
    internal readonly List<float> Limits = new();
    internal Vector3 Sun;
    internal readonly List<Vector3> Sites = new();

    // One row per station. Counts, map lines and analysis share one snapshot.
    private sealed class LinkRow
    {
        internal Vector3 Up;
        internal float Radius;
        internal Unity.Mathematics.double3 Surface;
        internal bool[] Visible = Array.Empty<bool>();
        internal int Count;
        internal int Samples = -1;
    }

    private readonly List<LinkRow> linkRows = new();

    private LinkRow LinksAt(int index)
    {
        while (linkRows.Count <= index) linkRows.Add(new LinkRow());
        var row = linkRows[index];
        var up = Sites[index];
        if (!row.Up.Equals(up) || row.Radius != Radius)
        {
            row.Up = up;
            row.Radius = Radius;
            row.Surface = Wgs84.Surface(up.ToDouble3(), Radius);
            row.Samples = -1;
        }
        if (row.Samples == Positions.Count) return row;
        if (row.Visible.Length < Positions.Count)
            row.Visible = new bool[Mathf.NextPowerOfTwo(Positions.Count)];
        var normal = up.ToDouble3();
        StationRule? rule=RuleAt?.Invoke(index);
        row.Count = 0;
        for (int j = 0; j < Positions.Count; j++)
        {
            bool visible = (rule?.Online() ?? true) && (rule?.Mask ?? Mask).Linked(Positions[j].ToDouble3(), normal, row.Surface);
            row.Visible[j] = visible;
            if (visible) row.Count++;
        }
        row.Samples = Positions.Count;
        return row;
    }

    internal int LinkCount(int station) => LinksAt(station).Count;
    internal bool IsLinked(int station, int satellite) => LinksAt(station).Visible[satellite];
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
    internal static Vector2 ProjectSatellite(Vector3 p) => Project(Wgs84.Normal(p.ToDouble3()).ToVector3());

    internal static Vector2 Project(Vector3 p)
    {
        return new Vector2(
            Mathf.Atan2(-p.z, -p.x) * (Width / (2 * Mathf.PI)),
            Mathf.Atan2(p.y, Mathf.Sqrt(p.x * p.x + p.z * p.z)) * (Height / Mathf.PI));
    }

    internal static Vector3 Direction(Vector2 point)
    {
        float lon = point.x * (2 * Mathf.PI / Width), lat = point.y * (Mathf.PI / Height);
        return Wgs84.SurfaceNormalRadians(lon, lat);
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
        if (SurveyClicked != null)
        {
            if (data.button == PointerEventData.InputButton.Left)
                SurveyClicked(p.y * 180 / Height, p.x * 360 / Width);
            return;
        }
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
            var delta = Project(Caps[i]) - p;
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
            float threshold = Limits[i] - Caps[i].y * sin;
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
        foreach (var pos in Caps)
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
                var visible = LinksAt(i).Visible;
                for (int j = 0; j < Positions.Count; j++)
                {
                    if (!visible[j]) continue;
                    bool tracked = j == Selected;
                    var tint = tracked ? Gold : new Color32(137, 255, 211, active ? (byte)245 : (byte)155);
                    float width = tracked ? 4 : active ? 2.8f : 2;
                    var end = Project(Caps[j]);
                    Segment(mesh, start, end, width + 2, new Color32(1, 15, 32, 165));
                    Segment(mesh, start, end, width, tint);
                }
            }
    }

    private GroundTrackPlot liveLayer, source;
    private const int columns = 96, rows = 48;
    private static readonly Vector3[] twilightDirections = BuildTwilightDirections();

    private static Vector3[] BuildTwilightDirections()
    {
        var directions = new Vector3[(columns + 1) * (rows + 1)];
        for (int y = 0; y <= rows; y++)
            for (int x = 0; x <= columns; x++)
                directions[y * (columns + 1) + x] = Direction(GridPoint(x, y));
        return directions;
    }

    private static Vector2 GridPoint(int x, int y) =>
        new(Width * (x / (float)columns - .5f), Height * (y / (float)rows - .5f));

    internal void AttachLiveLayer(GroundTrackPlot layer)
    {
        liveLayer = layer;
        layer.source = this;
        layer.raycastTarget = false;
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        if (source)
        {
            source.DrawLive(mesh);
            return;
        }
        if (Positions.Count == 0) return;
        // Soft twilight band, sampled in Earth-fixed space.
        bool lit = Sun != Vector3.zero;
        for (int y = 0; y <= rows; y++)
        {
            for (int x = 0; x <= columns; x++)
            {
                var p = GridPoint(x, y);
                float night = lit ? Mathf.Clamp01(.5f - Vector3.Dot(Sun, twilightDirections[mesh.currentVertCount]) * 5) : 0;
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

        if (Survey != null || Region.HasValue) DrawSurvey(mesh);
        float pixel = LocalPixelWidth();
        for (int i = 1; i < OriginalTrack.Count; i += 2)
            Segment(mesh, OriginalTrack[i-1], OriginalTrack[i], 3, new Color32(255, 203, 128, 190), pixel);
        for (int i = 1; i < Track.Count; i++)
        {
            if (i <= Now && i % 5 >= 3) continue;
            Segment(mesh, Track[i-1], Track[i], i <= Now ? 2.5f : 3.5f,
                i <= Now ? new Color32(228, 240, 255, 220) : Aqua, pixel);
        }
        for (int i = Now + Samples / 8; i < Track.Count; i += Samples / 4)
        {
            var p = Track[i];
            var step = p - Track[i - 1];
            if (step.sqrMagnitude < .05f || step.sqrMagnitude > 1600) continue;
            var t = step.normalized;
            var side = new Vector2(-t.y, t.x) * 7;
            var tip = p + t * 7;
            PlotMesh.SoftLine(mesh, p - t * 7 + side, tip, Aqua, 4, pixel);
            PlotMesh.SoftLine(mesh, p - t * 7 - side, tip, Aqua, 4, pixel);
        }
        // Orbit editor previews still use a single graphic.
        if (!liveLayer) DrawLive(mesh);
    }

    private void DrawSurvey(VertexHelper mesh)
    {
        var region = Region ?? SurveyRegion.Atlantic;
        const float dx = (float)SurveyRegion.Width * Width / (360 * SurveyRegion.Columns);
        for (int row = 0; row < SurveyRegion.Rows; row++)
        {
            float bottom = (float)region.RowLatitude(row) * Height / 180;
            float top = (float)region.RowLatitude(row + 1) * Height / 180;
            for (int x = 0; x < SurveyRegion.Columns; x++)
            {
                float left = (float)region.ColumnLongitude(x) * Width / 360;
                int cell = row * SurveyRegion.Columns + x;
                DrawCell(mesh, cell, left, bottom, left + dx, top);
                if (left + dx > Width / 2)
                    DrawCell(mesh, cell, left - Width, bottom, left + dx - Width, top);
            }
        }
    }

    private void DrawCell(VertexHelper mesh, int cell, float x, float bottom, float right, float top)
    {
        Color32 tint;
        if (Survey != null) tint = Survey.Seen(SurveyHour, cell)
            ? new Color32(41, 222, 178, 183) : new Color32(255, 120, 83, 220);
        else if (LiveSurvey == null) tint = new Color32(100, 211, 239, 133);
        else if (LiveSurvey.GroundAge(cell) < LiveSurvey.Window) tint = new Color32(48, 216, 168, 193);
        else if (LiveSurvey.BestAge(cell) < LiveSurvey.Window) tint = new Color32(255, 180, 69, 219);
        else tint = new Color32(115, 144, 175, 168);

        void Fill(float inset, Color32 color) => PlotMesh.Quad(mesh, new Vector2(x + inset, bottom + inset),
            new Vector2(x + inset, top - inset), new Vector2(right - inset, top - inset),
            new Vector2(right - inset, bottom + inset), color);
        if (cell == SurveyCell) Fill(0, Color.white);
        Fill(cell == SurveyCell ? 3 : 1, tint);
    }

    private void DrawLive(VertexHelper mesh)
    {
        if (Positions.Count == 0) return;
        if (Coverage == 2 && Positions.Count <= FleetLimit)
        {
            // Stay below Unity's UI mesh limit even for a 1000-satellite fleet.
            int count = Mathf.Max(1, Positions.Count - 1);
            int resolution = Mathf.Min(64, 7700 / count);
            for (int i = 0; i < Positions.Count; i++)
                if (i != Selected) Footprint(mesh, Caps[i], Limits[i], resolution, new Color32(195, 147, 255, 98), 1.5f);
        }
        if (Coverage == 1 || Coverage == 2)
        {
            if (ShowBeam && BeamLimit < Limits[Selected])
                Footprint(mesh, Caps[Selected], BeamLimit, 144, new Color32(93, 221, 255, 220), 2, true);
            Footprint(mesh, Caps[Selected], Limits[Selected], 144, new Color32(255, 211, 109, 230), 2);
        }

        DrawLinks(mesh);
        for (int i = 0; i < Positions.Count; i++)
        {
            if (i == Selected) continue;
            var point = Project(Caps[i]);
            Diamond(mesh, point, 8, Ink);
            Diamond(mesh, point, 5, FlightTheme.Member);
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
        var center = Project(Caps[Selected]);
        Diamond(mesh, center, 19, Ink);
        Diamond(mesh, center, 15, Gold);
        Diamond(mesh, center, 8, Ink);
        Diamond(mesh, center, 5, Color.white);
    }

    // A camera canvas uses world units for its transform. Convert through
    // the root so the antialiasing fringe stays one pixel at any map scale.
    private float LocalPixelWidth()
    {
        if (!canvas) return 1;
        var root = canvas.rootCanvas;
        var unit = root.transform.InverseTransformVector(transform.TransformVector(Vector3.right));
        return 1 / Mathf.Max(.05f, unit.magnitude * root.scaleFactor);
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
        // Keep dense fleet footprints on the cheaper four-vertex path.
        float pixel = steps > 64 ? LocalPixelWidth() : 0;
        for (int i = 1; i <= steps; i++)
        {
            float t = i * 2 * Mathf.PI / steps;
            var next = Project(outward * cos + (u * Mathf.Cos(t) + v * Mathf.Sin(t)) * sin);
            if (!dashed || i % 2 == 0) Segment(mesh, last, next, width, tint, pixel);
            last = next;
        }
    }

    // At a pole, longitude is undefined. Consecutive samples can be
    // almost a hemisphere apart on paper but metres apart on the ground.
    internal static bool CrossesPole(Vector2 a, Vector2 b)
    {
        if (a.y * b.y < 0) return false;
        float toEdge = Height / 2 - Mathf.Max(Mathf.Abs(a.y), Mathf.Abs(b.y));
        if (toEdge < .01f) return true;
        float dx = Mathf.Abs(b.x - a.x);
        return toEdge < 6 && Mathf.Min(dx, Width - dx) > Width * .46f;
    }

    private static void Segment(VertexHelper mesh, Vector2 a, Vector2 b, float width, Color32 tint, float pixel = 0)
    {
        void Draw(Vector2 start, Vector2 end)
        {
            if (pixel > 0) PlotMesh.SoftLine(mesh, start, end, tint, width, pixel);
            else PlotMesh.Line(mesh, start, end, tint, width);
        }
        if (pixel > 0 && CrossesPole(a, b))
        {
            float edge = Mathf.Sign(a.y + b.y) * Height * .5f;
            Draw(a, new Vector2(a.x, edge));
            Draw(new Vector2(b.x, edge), b);
            return;
        }
        if (Mathf.Abs(b.x - a.x) > Width / 2)
        {
            // Draw the same short segment on both clipped edges of the date line.
            var offset = Vector2.right * (a.x < b.x ? Width : -Width);
            Draw(a + offset, b);
            b -= offset;
        }
        Draw(a, b);
    }

    private static void Line(VertexHelper mesh, Vector2 a, Vector2 b, float width, Color32 tint)
        => PlotMesh.Line(mesh, a, b, tint, width);

    private static void Diamond(VertexHelper mesh, Vector2 p, float r, Color32 tint) =>
        PlotMesh.Quad(mesh, p + Vector2.up * r, p + Vector2.right * r, p - Vector2.up * r, p - Vector2.right * r, tint);
}
