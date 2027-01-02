using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Mark = RelativeTrace.Mark;
using Sample = TrajectoryMatchedPredictor.EncounterSample;
using Timeline = TrajectoryMatchedPredictor.EncounterTimeline;
using Window = RelativeTrace.Window;

// One batched target-frame plot, independent of the camera projection.
// Radial and Normal share a true square grid. Range is a time series.
[RequireComponent(typeof(CanvasRenderer))]
public sealed class RelativePlot : MaskableGraphic, IPointerEnterHandler, IPointerMoveHandler,
    IPointerExitHandler, IDragHandler
{
    [SerializeField] private Button radial, normal, range, window;
    [SerializeField] private TMP_Text scaleText, legend, windowLabel, duration;

    private enum View { Radial, Normal, Range }
    private View view;
    private Window span;
    private readonly RelativeTrace trace = new();
    private Vector2[] pixels;
    private Vector2 origin;
    private float spacing, contactSize;
    private string key;
    private Vector2 cursor;
    private bool inspecting;
    private int selected = -1;
    internal int Projection => (int)view;
    internal int WindowIndex => (int)span;

    internal void Restore(int projection, int interval)
    {
        view = projection >= 0 && projection <= (int)View.Range ? (View)projection : View.Radial;
        span = interval >= 0 && interval <= (int)Window.Minute ? (Window)interval : Window.Auto;
        Refresh();
    }

    internal double Duration => fresh ? trace.Span : 0;
    internal RelativeMotion LastPoint => trace.Points[trace.Count - 1].Motion;
    private Sample live;
    private Timeline path;
    private double period, eventTime, contactMeters;
    private bool arrival, fresh;

    internal void Bind(ButtonBindings buttons)
    {
        buttons.Bind(radial, () => SetView(View.Radial));
        buttons.Bind(normal, () => SetView(View.Normal));
        buttons.Bind(range, () => SetView(View.Range));
        buttons.Bind(window, () =>
        {
            span = span == Window.Minute ? Window.Auto : span + 1;
            Refresh();
        });
        pixels = new Vector2[trace.Points.Length];
    }

    internal void ResetView()
    {
        span = Window.Auto;
        view = View.Radial;
        fresh = false;
        path = null;
        inspecting = false;
        selected = -1;
    }

    internal void Show(Sample pair, Timeline timeline, double eventSeconds, bool transfer,
        double orbitSeconds, double contact)
    {
        if (fresh && path == timeline && live.Time == pair.Time && eventTime == eventSeconds &&
            live.A.Equals(pair.A) && live.B.Equals(pair.B) && live.VA.Equals(pair.VA) &&
            live.VB.Equals(pair.VB) && contactMeters == contact && arrival == transfer) return;
        fresh = true;
        live = pair;
        path = timeline;
        period = orbitSeconds > 1 && double.IsFinite(orbitSeconds) ? orbitSeconds : 5400;
        eventTime = eventSeconds;
        arrival = transfer;
        contactMeters = contact;
        Refresh();
    }

    private void SetView(View next)
    {
        view = next;
        Refresh();
    }

    private void Refresh()
    {
        if (!fresh) return;
        trace.Fill(live, path, eventTime, period, arrival, span);
        void Select(Button button, View tab)
        {
            var colors = button.colors;
            Color background = tab == view ? FlightTheme.Primary : FlightTheme.Control;
            if (colors.normalColor == background) return;
            colors.normalColor = background;
            button.colors = colors;
        }
        Select(radial, View.Radial);
        Select(normal, View.Normal);
        Select(range, View.Range);
        windowLabel.text = span switch
        {
            Window.Full => "Span   /   Full path",
            Window.Orbit => "Span   /   One orbit",
            Window.TenMinutes => "Span   /   10 min",
            Window.Minute => "Span   /   1 min",
            _ => "Span   /   Auto"
        };
        duration.text = trace.Count <= 1 ? "Live only" :
            UIHelpers.FormatCountdown(UIHelpers.BurnCountdown(trace.Span));
        Project();
        SelectPoint();
        SetVerticesDirty();
    }

    private static double Division(double raw)
    {
        double unit = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double fraction = raw / unit;
        return unit * (fraction <= 1 ? 1 : fraction <= 2 ? 2 : fraction <= 5 ? 5 : 10);
    }

    private void Project()
    {
        var rect = rectTransform.rect;
        bool graph = view == View.Range;
        double top = graph ? 0 : contactMeters, low = graph ? double.MaxValue : -contactMeters;
        double left = -contactMeters, right = contactMeters;
        double Vertical(RelativeMotion m) => graph ? m.Range : view == View.Radial ? m.Radial : m.Normal;
        bool burns = false;
        for (int i = 0; i < trace.Count; i++)
        {
            var sample = trace.Points[i];
            left = Math.Min(left, sample.Motion.Along);
            right = Math.Max(right, sample.Motion.Along);
            low = Math.Min(low, Vertical(sample.Motion));
            top = Math.Max(top, Vertical(sample.Motion));
            burns |= sample.Event is Mark.Burn or Mark.TargetBurn;
        }
        const int pad = 22;
        double height = Math.Max(rect.height - 2 * pad, 1);
        double width = Math.Max(rect.width - 2 * pad, 1);
        double metersPerPixel = Math.Max(.1, top - low) / height;
        if (!graph) metersPerPixel = Math.Max(metersPerPixel, (right - left) / width);
        double division = Division(30 * metersPerPixel);
        spacing = (float)(division / metersPerPixel);
        double midY = (top + low) * .5;
        double midX = (left + right) * .5;
        origin = graph ? rect.center : rect.center - new Vector2((float)(midX / metersPerPixel), (float)(midY / metersPerPixel));
        contactSize = (float)(contactMeters / metersPerPixel);
        for (int i = 0; i < trace.Count; i++)
        {
            var point = trace.Points[i];
            double x = graph ? ((point.Time - live.Time) / Math.Max(.00001, trace.Span) - .5) * width :
                (point.Motion.Along - midX) / metersPerPixel;
            pixels[i] = rect.center + new Vector2((float)x, (float)((Vertical(point.Motion) - midY) / metersPerPixel));
        }

        string y = view == View.Radial ? "Radial out ↑" : "Normal ↑";
        scaleText.text = graph
            ? $"Range<pos=29%>{Distance(low)}   –   {Distance(top)}"
            : $"{y}<pos=55%>{Distance(division)} / div";
        key = graph ? "Now<pos=62%>Time →" :
            "<color=#62EED8>You</color>    <color=#FFC570>Target</color>" +
            (burns ? "    <color=#FF978D>Burn</color>" : "") + "<pos=75%>Ahead →";
    }

    private void SelectPoint()
    {
        selected = -1;
        if (inspecting && trace.Count > 1)
        {
            float best = view == View.Range ? float.MaxValue : 28 * 28;
            for (int i = 0; i < trace.Count; i++)
            {
                Vector2 d = cursor - pixels[i];
                float distance = view == View.Range ? d.x * d.x : d.sqrMagnitude;
                if (distance < best) { selected = i; best = distance; }
            }
        }
        if (selected < 0) { legend.text = key; return; }
        var point = trace.Points[selected];
        string time = UIHelpers.FormatCountdown(Math.Round(point.Time - live.Time));
        legend.text = $"<color=#FFFFFF>+{time}</color><pos=34%>{Distance(point.Motion.Range)}" +
            $"<pos=68%>{RendezvousPanelUIController.FormatSpeed(point.Motion.Speed)}";
    }

    private static string Distance(double meters) => meters >= 1000
        ? (meters / 1000).ToString("#,0.##", System.Globalization.CultureInfo.InvariantCulture) + " km"
        : RendezvousPanelUIController.FormatDistance(meters);

    private void Inspect(PointerEventData e)
    {
        if (!fresh || !RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, e.position,
            e.enterEventCamera, out cursor)) return;
        int previous = selected;
        inspecting = rectTransform.rect.Contains(cursor);
        SelectPoint();
        if (previous != selected) SetVerticesDirty();
    }

    public void OnPointerEnter(PointerEventData e) => Inspect(e);
    public void OnPointerMove(PointerEventData e) => Inspect(e);
    public void OnDrag(PointerEventData e) => Inspect(e);
    public void OnPointerExit(PointerEventData e)
    {
        inspecting = false;
        if (!fresh) return;
        SelectPoint();
        SetVerticesDirty();
    }

    protected override void OnDisable()
    {
        inspecting = false;
        fresh = false;
        path = null;
        base.OnDisable();
    }

    private void ShowDirection(VertexHelper mesh)
    {
        // Space arrows along the projected path, even at changing speeds.
        float travel = 0;
        for (int i = 1; i < trace.Count; i++)
        {
            Vector2 delta = pixels[i] - pixels[i - 1];
            travel += delta.magnitude;
            if (travel < 95 || delta.sqrMagnitude < .0001f ||
                (pixels[i] - origin).sqrMagnitude < 20 * 20 ||
                (pixels[i] - pixels[0]).sqrMagnitude < 18 * 18) continue;
            var tangent = delta.normalized;
            var edge = pixels[i] - tangent * 6;
            var side = Vector2.Perpendicular(tangent) * 5;
            var tip = pixels[i] + tangent * 5;
            PlotMesh.Quad(mesh, tip, edge + side, pixels[i] - tangent * 3, edge - side, FlightTheme.Accent);
            travel = 0;
        }
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        var rect = rectTransform.rect;
        PlotMesh.Quad(mesh, rect.min, new(rect.xMin, rect.yMax), rect.max, new(rect.xMax, rect.yMin), FlightTheme.Field);
        if (!fresh || trace.Count == 0 || !(spacing > 0)) return;
        float pixel = canvas && canvas.scaleFactor > .01f ? 1 / canvas.scaleFactor : 1;
        void Line(Vector2 a, Vector2 b, Color32 tint, float thickness = 1.3f) =>
            PlotMesh.Line(mesh, a, b, tint, Mathf.Max(thickness, pixel));
        void Ring(Vector2 center, float radius, Color32 tint, float thickness, int parts = 24) =>
            PlotMesh.Ring(mesh, center, radius, tint, thickness, pixel, parts);

        bool graph = view == View.Range;
        var grid = new Color32(29, 47, 66, 255);
        float gridX = graph ? Mathf.Max(1, rect.width / 6) : spacing;
        for (float i = origin.x - Mathf.Floor((origin.x - rect.xMin) / gridX) * gridX; i < rect.xMax; i += gridX)
            Line(new(i, rect.yMin), new(i, rect.yMax), grid);
        for (float i = origin.y - Mathf.Floor((origin.y - rect.yMin) / spacing) * spacing; i < rect.yMax; i += spacing)
            Line(new(rect.xMin, i), new(rect.xMax, i), grid);
        if (!graph)
        {
            Line(new(origin.x, rect.yMin), new(origin.x, rect.yMax), FlightTheme.Line, 2);
            Line(new(rect.xMin, origin.y), new(rect.xMax, origin.y), FlightTheme.Line, 2);
            if (contactSize > 9 && rect.Contains(origin + Vector2.one * (contactSize + 1)) &&
                rect.Contains(origin - Vector2.one * (contactSize + 1)))
                Ring(origin, contactSize, new Color32(152, 75, 71, 255), 1.7f, 48);
        }
        if (graph)
        {
            var baseline = rect.yMin + 2;
            var fill = new Color32(49, 133, 173, 35);
            for (int i = 1; i < trace.Count; i++)
            {
                var a = pixels[i - 1];
                var b = pixels[i];
                PlotMesh.Quad(mesh, a, b, new(b.x, baseline), new(a.x, baseline), fill);
            }
        }
        PlotMesh.Trace(mesh, pixels, trace.Count, FlightTheme.Accent, new Color32(74, 142, 183, 255), 2.85f, pixel);
        if (!graph) ShowDirection(mesh);
        for (int i = 1; i < trace.Count; i++)
        {
            var p = pixels[i];
            switch (trace.Points[i].Event)
            {
                case Mark.Burn:
                case Mark.TargetBurn:
                    if (graph) Line(new(p.x, rect.yMin), new(p.x, rect.yMax), FlightTheme.Coral);
                    Ring(p, 6.5f, FlightTheme.Coral, 3, 4);
                    break;
                case Mark.Pass:
                    if (Vector2.Distance(pixels[0], p) > 14) Ring(p, 6, FlightTheme.Ink, 2.5f);
                    break;
            }
        }
        if (!graph)
        {
            Line(origin - Vector2.right * 11, origin + Vector2.right * 11, FlightTheme.Amber, 2.5f);
            Line(origin - Vector2.up * 11, origin + Vector2.up * 11, FlightTheme.Amber, 2.5f);
            Ring(origin, 6, FlightTheme.Amber, 2.5f);
        }
        Ring(pixels[0], 8, FlightTheme.Field, 3);
        Ring(pixels[0], 3.5f, FlightTheme.Accent, 7);
        if (selected < 0) return;
        Vector2 hover = pixels[selected];
        if (graph) Line(new(hover.x, rect.yMin), new(hover.x, rect.yMax), FlightTheme.Muted);
        Ring(hover, 8.5f, FlightTheme.Ink, 2.8f);
    }
}
