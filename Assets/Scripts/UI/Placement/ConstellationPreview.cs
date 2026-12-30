using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Layout = PlacementSpawnBuilder.ConstellationSpawnData;

// One draggable view for the sandbox form and mission designer. No preview
// objects enter BodyService, and rotating this view never moves the flight camera.
[RequireComponent(typeof(CanvasRenderer))]
internal sealed class ConstellationPreview : MaskableGraphic, IDragHandler, IPointerClickHandler
{
    private PreviewEarth earth;
    private Layout layout;
    private Vector3[] sites = Array.Empty<Vector3>();
    private Quaternion planet, view;
    private float yaw = 23, pitch = -53;
    private float scale, radius;
    private int selected;
    internal Action<int> Picked;
    internal int Count => layout.Members?.Count ?? 0;

    internal static ConstellationPreview Create(RectTransform panel, NBody central)
    {
        RectTransform Layer(string name)
        {
            var child = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            child.SetParent(panel, false);
            child.anchorMin = Vector2.zero;
            child.anchorMax = Vector2.one;
            child.offsetMin = child.offsetMax = Vector2.zero;
            return child;
        }
        var globe = Layer("Earth").gameObject.AddComponent<PreviewEarth>();
        globe.raycastTarget = false;
        if (central.TryGetComponent<MeshRenderer>(out var renderer) && renderer.sharedMaterial)
            globe.texture = renderer.sharedMaterial.mainTexture;
        var preview = Layer("Launch positions").gameObject.AddComponent<ConstellationPreview>();
        preview.earth = globe;
        preview.radius = central.radius;
        return preview;
    }

    internal void Show(Layout data, Quaternion rotation, Vector3[] stations = null)
    {
        layout = data;
        planet = rotation;
        sites = stations ?? Array.Empty<Vector3>();
        selected = Mathf.Clamp(selected, 0, Count - 1);
        float extent = (float)(data.Definition.SemiMajorAxisMeters * (1 + data.Definition.Eccentricity) /
            SimulationUnits.MetersPerUnit);
        scale = (.5f * Mathf.Min(rectTransform.rect.width, rectTransform.rect.height) - 17) / extent;
        Rotate();
    }

    private void Rotate()
    {
        view = Quaternion.AngleAxis(pitch, Vector3.right) * Quaternion.AngleAxis(yaw, Vector3.up);
        earth.SetView(view * planet, radius * scale);
        SetVerticesDirty();
    }

    public void OnDrag(PointerEventData data)
    {
        yaw -= data.delta.x * .45f;
        pitch = Mathf.Clamp(pitch + data.delta.y * .45f, -89, 89);
        Rotate();
    }

    public void OnPointerClick(PointerEventData data)
    {
        if (data.dragging || !RectTransformUtility.ScreenPointToLocalPointInRectangle(
            rectTransform, data.position, data.pressEventCamera, out var point)) return;
        int hit = -1;
        float best = 18 * 18;
        for (int i = 0; i < Count; i++)
        {
            float distance = ((Vector2)Position(i) - point).sqrMagnitude;
            if (distance < best) { best = distance; hit = i; }
        }
        if (hit < 0) return;
        Select(hit);
        Picked?.Invoke(hit);
    }

    internal void Select(int index)
    {
        selected = index;
        SetVerticesDirty();
    }

    private Vector3 Position(int i) => view * layout.Members[i].Spawn.Position * scale;

    private bool Hidden(Vector3 p) => p.z > 0 && p.x * p.x + p.y * p.y < radius * radius * scale * scale;

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        if (Count == 0) return;
        var d = layout.Definition;
        int focus = layout.Members[selected].PlaneIndex;
        // Keep the graphic below the canvas vertex limit even for a large sandbox fleet.
        int stride = Mathf.CeilToInt(d.Planes / 48f);
        for (int i = 0; i < d.Planes; i += stride)
            if (i != focus) Orbit(mesh, i, false);
        Orbit(mesh, focus, true);
        foreach (var normal in sites)
        {
            var p = view * (planet * normal) * (scale * radius);
            if (p.z > 0) continue;
            var mint = new Color32(111, 255, 192, 255);
            Diamond(mesh, p, 10, FlightTheme.Canvas);
            Line(mesh, p - Vector3.right * 7, p + Vector3.right * 7, 3, mint);
            Line(mesh, p - Vector3.up * 7, p + Vector3.up * 7, 3, mint);
        }
        for (int i = 0; i < Count; i++)
            if (i != selected) Marker(mesh, i);
        Marker(mesh, selected);
    }

    private void Orbit(VertexHelper mesh, int plane, bool focus)
    {
        var d = layout.Definition;
        double raan = d.RaanStartDeg + d.RaanSpreadDeg * plane / d.Planes;
        Vector3 Basis(double anomaly)
        {
            var (r, _) = KeplerUtils.FromElements(d.SemiMajorAxisMeters, d.Eccentricity, d.InclinationDeg,
                raan, d.ArgumentOfPerigeeDeg, anomaly, PhysicsConstants.EarthMuMeters);
            return view * FrameUtils.EciToSimulation(r, SimulationUnits.MetersPerUnit).ToVector3().normalized;
        }
        float a = (float)(d.SemiMajorAxisMeters / SimulationUnits.MetersPerUnit) * scale;
        float e = (float)d.Eccentricity;
        var x = Basis(0) * a;
        var y = Basis(90) * (a * Mathf.Sqrt(1 - e * e));
        var previous = x * (1 - e);
        var tint = focus ? FlightTheme.Amber : new Color32(91, 208, 255, 195);
        for (int k = 1; k <= 128; k++)
        {
            float t = k * (2 * Mathf.PI / 128);
            var p = x * (Mathf.Cos(t) - e) + y * Mathf.Sin(t);
            bool far = Hidden((p + previous) * .5f);
            if (!far || k % 3 == 0)
                Line(mesh, previous, p, focus ? 2.2f : 1.5f, far ? new Color32(tint.r, tint.g, tint.b, 100) : tint);
            previous = p;
        }
    }

    private void Marker(VertexHelper mesh, int i)
    {
        var p = Position(i);
        float size = i == selected ? 10 : Count <= 24 ? 7 : Count <= 100 ? 5 : 3;
        Diamond(mesh, p, size + 2, FlightTheme.Canvas);
        Diamond(mesh, p, size, i == selected ? FlightTheme.Amber : FlightTheme.Member);
        if (Hidden(p)) Diamond(mesh, p, size * .54f, FlightTheme.Canvas);
    }

    private static void Diamond(VertexHelper mesh, Vector2 p, float size, Color32 color) =>
        Quad(mesh, p + Vector2.up * size, p + Vector2.right * size, p - Vector2.up * size, p - Vector2.right * size, color);

    private static void Line(VertexHelper mesh, Vector2 a, Vector2 b, float width, Color32 tint)
    {
        var v = Vector2.Perpendicular((b - a).normalized) * (.5f * width);
        Quad(mesh, a - v, a + v, b + v, b - v, tint);
    }

    private static void Quad(VertexHelper mesh, Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color32 tint)
    {
        int n = mesh.currentVertCount;
        mesh.AddVert(a, tint, Vector2.zero);
        mesh.AddVert(b, tint, Vector2.zero);
        mesh.AddVert(c, tint, Vector2.zero);
        mesh.AddVert(d, tint, Vector2.zero);
        mesh.AddTriangle(n, n+1, n+2);
        mesh.AddTriangle(n, n+2, n+3);
    }
}
