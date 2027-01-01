using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

// Build two batches after camera movement, with no GameObjects per station or link.
[DefaultExecutionOrder(150)]
public sealed class GlobeComms : MonoBehaviour
{
    private enum Display { Links, Stations, Off }
    private Display display;
    internal int DisplayMode
    {
        get => (int)display;
        set { display = (Display)value; UpdateLabel(); }
    }
    private SimContext ctx;
    private GroundTrackMap map;
    private TMP_Text label;
    private Camera view;
    private Mesh mesh, cone;
    private Material beamTint, groupTint, rimTint;
    private Material stationMaterial, linkMaterial;
    private const int LinkLimit = 256;
    private readonly List<Vector3> vertices = new(4 * (LinkLimit + 64 * 5));
    private readonly List<int> indices = new(6 * (LinkLimit + 64 * 5));
    private readonly Vector3[] endpoints = new Vector3[SimulationLimits.MaxSatellites];
    private readonly Vector3[] normals = new Vector3[64];
    private bool limited;

    internal void Initialize(SimContext context, GroundTrackMap track, TMP_Text buttonLabel)
    {
        ctx = context;
        map = track;
        label = buttonLabel;
        UpdateLabel();
    }

    internal void Cycle()
    {
        ctx.Changes.Modified();
        display = display == Display.Links ? Display.Stations :
            display == Display.Stations ? Display.Off : Display.Links;
        limited = false;
        UpdateLabel();
    }

    private void UpdateLabel()
    {
        if (label) label.text = display switch
        {
            Display.Off => "3D globe   /   Off",
            Display.Stations => "3D globe   /   Stations only",
            _ => limited ? "3D globe   /   Links in focus" : "3D globe   /   Stations + links"
        };
    }

    // The 2D inspector can retain a different satellite after returning to Earth Cam.
    // Sample one camera-selected set of live render positions for both 3D overlays.
    internal System.ReadOnlySpan<Vector3> CollectEndpoints(Vector3 origin, bool includeGroup, out int primary)
    {
        var tracker = ctx.CameraController;
        var tracked = CameraVisibilityPolicy.SelectedBody(tracker);
        int count = 0, selectedIndex = -1;
        void Add(NBody body)
        {
            if (!body || !body.isActiveAndEnabled || body.isCentralBody || body.isReferenceOrbit ||
                count >= endpoints.Length) return;
            if (body == tracked) selectedIndex = count;
            endpoints[count++] = body.RenderPosition - origin;
        }

        if (includeGroup && CameraVisibilityPolicy.TryGetSelectedConstellation(tracker, ctx.ConstellationRegistry,
                     out var constellation, out _))
        {
            // Match the member markers visible in Track Cam across all planes.
            var planes = constellation.Planes;
            for (int i = 0; i < planes.Count; i++)
            {
                var members = planes[i].Members;
                for (int j = 0; j < members.Count; j++) Add(members[j]);
            }
        }
        else Add(tracked);
        primary = selectedIndex;
        return new System.ReadOnlySpan<Vector3>(endpoints, 0, count);
    }

    private void LateUpdate()
    {
        if (map == null || ctx.UIRoot.FlightViewCovered || ctx.UIRoot.HideCurrentOrbit) return;
        var earth = ctx.BodyService.CentralBody;
        if (!view) view = Camera.main;
        if (!earth || !view) return;

        if (!mesh)
        {
            var shader = Shader.Find("Custom/ConstellationIndicator") ?? Shader.Find("Sprites/Default");
            if (!shader) return;
            mesh = new Mesh { name = "Ground station overlay" };
            mesh.MarkDynamic();
            stationMaterial = Tint(shader, new Color(.35f, 1f, .73f, 1f));
            linkMaterial = Tint(shader, new Color(.21f, 1f, .72f, .78f));
        }

        var origin = earth.RenderPosition;
        // DrawMesh captures its matrix before the render pipeline moves the globe.
        var globeOrigin = ctx.CameraMovement ? ctx.CameraMovement.CloseUp.Relative(earth.RenderPositionDouble) : origin;
        bool links = display == Display.Links && map.Stations.Count > 0;
        int count = 0;
        if (map.ConeEnabled || links)
        {
            count = CollectEndpoints(origin, links || map.ConstellationCones, out int primary).Length;
            if (map.ConeEnabled)
            {
                var mask = map.FootprintMask;
                for (int i = 0; i < count; i++)
                    if (i == primary || map.ConstellationCones)
                        DrawCone(endpoints[i], globeOrigin, earth.radius, i != primary, mask);
            }
        }
        if (display == Display.Off || map.Stations.Count == 0) return;
        var rotation = earth.transform.rotation;
        var eye = view.transform.position - origin;
        var forward = view.transform.forward;
        var right = view.transform.right;
        var up = view.transform.up;
        float pixel = 2 * Mathf.Tan(view.fieldOfView * Mathf.Deg2Rad * .5f) / Mathf.Max(1, view.pixelHeight);
        float radius = earth.radius;
        int sites = map.Stations.Count;
        for (int i = 0; i < sites; i++) normals[i] = rotation * map.Stations[i];

        if (links)
        {
            // Give the selected station priority. If the network is too dense,
            // show only that station rather than dropping arbitrary other sites.
            int focus = Mathf.Max(0, map.FocusStation);
            int focusedCount = 0;
            bool dense = false;
            for (int k = 0; k < sites && !dense; k++)
            {
                int i = (focus + k) % sites;
                var normal = normals[i];
                var stationUp = normal.ToDouble3();
                var surface = Wgs84.Surface(stationUp, radius);
                var start = surface.ToVector3();
                for (int j = 0; j < count; j++)
                {
                    var end = endpoints[j];
                    if (!map.StationRuleAt(i).Linked(end.ToDouble3(), stationUp, surface)) continue;
                    if (vertices.Count >= 4 * LinkLimit) { dense = true; break; }
                    var side = Vector3.Cross(end - start, eye - start).normalized * pixel;
                    float a = Vector3.Dot(start - eye, forward);
                    float b = Vector3.Dot(end - eye, forward);
                    if (Mathf.Max(a, b) <= view.nearClipPlane) continue;
                    var s = side * Mathf.Max(.01f, a);
                    var t = side * Mathf.Max(.01f, b);
                    Quad(start - s, start + s, end + t, end - t);
                }
                if (k == 0) focusedCount = vertices.Count;
            }
            if (dense && focusedCount < vertices.Count)
            {
                vertices.RemoveRange(focusedCount, vertices.Count - focusedCount);
                int keep = focusedCount / 4 * 6;
                indices.RemoveRange(keep, indices.Count - keep);
            }
            if (limited != dense) { limited = dense; UpdateLabel(); }
        }
        int split = indices.Count;
        for (int i = 0; i < sites; i++)
        {
            var normal = normals[i];
            var center = Wgs84.Site(normal, radius);
            if (Vector3.Dot(normal, eye - center) <= 0) continue;
            float depth = Vector3.Dot(center - eye, forward);
            if (depth <= view.nearClipPlane) continue;
            float size = depth * pixel * (i == map.FocusStation ? 14 : 10);
            // Pull the billboard toward the eye so the globe cannot cut its edges.
            center += (eye - center).normalized * Mathf.Min(size * 2, depth * .25f);
            Vector3 x = right * size, y = up * size;
            Quad(center - x, center + y, center + y * .6f, center - x * .6f);
            Quad(center + y, center + x, center + x * .6f, center + y * .6f);
            Quad(center + x, center - y, center - y * .6f, center + x * .6f);
            Quad(center - y, center - x, center - x * .6f, center - y * .6f);
            Quad(center - x * .24f, center + y * .24f, center + x * .24f, center - y * .24f);
        }
        if (vertices.Count == 0) return;
        mesh.Clear();
        mesh.SetVertices(vertices);
        mesh.subMeshCount = 2;
        mesh.SetTriangles(indices, 0, split, 0, false);
        mesh.SetTriangles(indices, split, indices.Count - split, 1, false);
        mesh.RecalculateBounds();
        var matrix = Matrix4x4.Translate(globeOrigin);
        if (split > 0) Graphics.DrawMesh(mesh, matrix, linkMaterial, 0, view, 0, null, ShadowCastingMode.Off, false);
        if (indices.Count > split) Graphics.DrawMesh(mesh, matrix, stationMaterial, 0, view, 1, null, ShadowCastingMode.Off, false);
        vertices.Clear();
        indices.Clear();
    }

    private void DrawCone(Vector3 offset, Vector3 origin, float radius, bool secondary, CoverageMask mask)
    {
        offset.y /= (float)Wgs84.AxisRatio;
        var globe = Matrix4x4.TRS(origin, Quaternion.identity, new Vector3(1, (float)Wgs84.AxisRatio, 1));
        float distance = offset.magnitude;
        if (distance <= radius) return;
        if (!cone)
        {
            // Reuse one unit cone and a thin rim. Only their transforms change in flight.
            const int sides = 128;
            var points = new Vector3[1 + 2 * sides];
            var surface = new int[3 * sides];
            var ring = new int[6 * sides];
            for (int i = 0; i < sides; i++)
            {
                float angle = i * 2 * Mathf.PI / sides;
                int a = 1 + i, b = 1 + (i + 1) % sides;
                points[a] = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 1);
                points[a + sides] = new Vector3(points[a].x * .97f, points[a].y * .97f, 0);
                surface[i * 3 + 1] = a;
                surface[i * 3 + 2] = b;
                int k = 6 * i;
                ring[k] = ring[k + 3] = a;
                ring[k + 1] = b;
                ring[k + 2] = ring[k + 4] = b + sides;
                ring[k + 5] = a + sides;
            }
            cone = new Mesh { name = "Nadir coverage", vertices = points, subMeshCount = 2 };
            cone.SetTriangles(surface, 0);
            cone.SetTriangles(ring, 1);
            beamTint = Tint(linkMaterial.shader, new Color(.18f, .79f, 1, .13f));
            groupTint = Tint(linkMaterial.shader, new Color(.18f, .79f, 1, .055f));
            rimTint = Tint(linkMaterial.shader, new Color(1, .79f, .33f, .95f));
        }
        var axis = offset / distance;
        float c = mask.Beam(distance, radius) / distance;
        float width = radius * Mathf.Sqrt(Mathf.Max(0, 1 - c * c));
        var matrix = globe * Matrix4x4.TRS(offset, Quaternion.LookRotation(-axis),
            new Vector3(width, width, distance - radius * c));
        Graphics.DrawMesh(cone, matrix, secondary ? groupTint : beamTint, 0, view, 0, null, ShadowCastingMode.Off, false);
        c = mask.Limit(distance, radius) / distance;
        width = radius * Mathf.Sqrt(Mathf.Max(0, 1 - c * c));
        if (width <= 0) return;
        // Fit both edges to the sphere and lift the strip just above the surface.
        float outer = radius * c;
        float inner = Mathf.Sqrt(radius * radius - .97f * .97f * width * width);
        float lift = Mathf.Min(radius * .002f, (distance - radius) * .1f);
        matrix = globe * Matrix4x4.TRS(axis * (inner + lift), Quaternion.LookRotation(-axis),
            new Vector3(width, width, inner - outer));
        Graphics.DrawMesh(cone, matrix, rimTint, 0, view, 1, null, ShadowCastingMode.Off, false);
    }

    private void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        int n = vertices.Count;
        vertices.Add(a); vertices.Add(b); vertices.Add(c); vertices.Add(d);
        indices.Add(n); indices.Add(n + 1); indices.Add(n + 2);
        indices.Add(n); indices.Add(n + 2); indices.Add(n + 3);
    }

    private static Material Tint(Shader shader, Color color)
    {
        var material = new Material(shader) { renderQueue = (int)RenderQueue.Transparent + 3 };
        material.SetColor(material.HasProperty("_BaseColor") ? "_BaseColor" : "_Color", color);
        return material;
    }

    private void OnDestroy()
    {
        if (cone) Destroy(cone);
        if (beamTint) Destroy(beamTint);
        if (groupTint) Destroy(groupTint);
        if (rimTint) Destroy(rimTint);
        if (mesh) Destroy(mesh);
        if (stationMaterial) Destroy(stationMaterial);
        if (linkMaterial) Destroy(linkMaterial);
    }
}
