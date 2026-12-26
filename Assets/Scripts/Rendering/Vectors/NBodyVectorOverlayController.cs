using UnityEngine;

/// <summary>Projects the tracked body's orbital frame after camera movement and interpolation.</summary>
[DefaultExecutionOrder(100)]
public class NBodyVectorOverlayController : MonoBehaviour
{
    private const float PixelsPerLengthUnit = 83f;
    private const float MaxWorldLength = 50f;
    private const float EPS = 1e-8f;
    private const float H_MIN = 1e-5f;
    private CameraController _cameraController;
    private BodyService _bodyService;
    private Camera _mainCamera;
    private VectorOverlayMesh _overlay;
    private bool _drawing;

    [Header("Appearance")]
    [Tooltip("Length multiplier. The default gives a 166 px arrow at 1080p before foreshortening.")]
    [Min(0.01f)]
    [SerializeField] private float vectorLength = 2f;
    [SerializeField] private Color velocityColor = new(0x00 / 255f, 0xE5 / 255f, 0xFF / 255f, 1f);
    [SerializeField] private Color radialColor = new(0xFF / 255f, 0xD1 / 255f, 0x00 / 255f, 1f);
    [SerializeField] private Color normalColor = new(0xFF / 255f, 0x4F / 255f, 0xA8 / 255f, 1f);

    [Header("Toggles")]
    [SerializeField] public bool showVectors = false;
    [SerializeField] private bool showVelocity = true;
    [SerializeField] private bool showRadial = true;
    [SerializeField] private bool showNormal = false;

    [Header("Vector Labels")]
    [SerializeField] private VectorLabel3D velocityLabel3D;
    [SerializeField] private VectorLabel3D radialLabel3D;
    [SerializeField] private VectorLabel3D normalLabel3D;

    [Tooltip("Zoom range over which names fade out together, in simulation distance units.")]
    [SerializeField] private Vector2 labelFadeRange = new(120, 200);

    private readonly Rect[] _plates = new Rect[3];
    private int _plateCount;

    public void Initialize(SimContext ctx)
    {
        _cameraController = ctx.CameraController;
        _bodyService = ctx.BodyService;
        _mainCamera = Camera.main;
        ClearAll();
    }

    private void PrepareOverlay()
    {
        _overlay = new VectorOverlayMesh(transform);
        velocityLabel3D?.Initialize(_overlay.Frame, velocityColor);
        radialLabel3D?.Initialize(_overlay.Frame, radialColor);
        normalLabel3D?.Initialize(_overlay.Frame, normalColor);
    }

    private void OnDisable() => ClearAll();
    private void OnDestroy() => _overlay?.Dispose();

    // Cache the rigid model in body space. Exhaust, trails and trajectory renderers
    // must not push the HUD away when they appear or change length.
    private readonly System.Collections.Generic.List<MeshFilter> _filters = new();
    private NBody _modelBody;
    private Bounds _modelBounds;

    private static Vector3 Corner(Bounds bounds, int i)
    {
        Vector3 min = bounds.min, max = bounds.max;
        return new Vector3((i & 1) == 0 ? min.x : max.x,
                           (i & 2) == 0 ? min.y : max.y,
                           (i & 4) == 0 ? min.z : max.z);
    }

    private void CacheModel(NBody body)
    {
        _modelBody = body;
        _modelBounds = default;
        if (!body.CompareTag("Satellite")) return;

        body.GetComponentsInChildren(false, _filters);
        var toBody = body.transform.worldToLocalMatrix;
        foreach (var filter in _filters)
        {
            if (!filter.sharedMesh || filter.TryGetComponent<ProceduralLineRenderer>(out _) ||
                !filter.TryGetComponent<MeshRenderer>(out var renderer) || !renderer.enabled) continue;
            var local = toBody * filter.transform.localToWorldMatrix;
            var bounds = filter.sharedMesh.bounds;
            for (int i = 0; i < 8; i++)
                _modelBounds.Encapsulate(local.MultiplyPoint3x4(Corner(bounds, i)));
        }
        _filters.Clear();
    }

    private Bounds ProjectModel(NBody body, Vector3 pos, Vector3 origin)
    {
        if (_modelBody != body) CacheModel(body);
        var projected = new Bounds(Vector3.zero, Vector3.zero);
        if (_modelBounds.size == Vector3.zero) return projected;
        var rotationScale = body.transform.localToWorldMatrix;
        for (int i = 0; i < 8; i++)
        {
            Vector3 offset = rotationScale.MultiplyVector(Corner(_modelBounds, i));
            projected.Encapsulate(_mainCamera.WorldToScreenPoint(pos + offset) - origin);
        }
        return projected;
    }

    // Distance along a projected direction to the edge of a box enclosing the origin.
    private static float ExitDistance(Vector2 axis, Vector2 extent) =>
        Mathf.Min(extent.x / Mathf.Max(.001f, Mathf.Abs(axis.x)),
                  extent.y / Mathf.Max(.001f, Mathf.Abs(axis.y)));

    private void LateUpdate()
    {
        var body = showVectors && _cameraController ? _cameraController.CurrentBody : null;
        if (!body || body.isCentralBody)
        {
            if (_drawing) ClearAll();
            return;
        }

        if (!_mainCamera) _mainCamera = Camera.main;
        if (!_mainCamera) { ClearAll(); return; }

        Vector3 pos = body.RenderPosition;
        Vector3 origin = _mainCamera.WorldToScreenPoint(pos);
        if (origin.z <= _mainCamera.nearClipPlane)
        {
            if (_drawing) ClearAll();
            return;
        }

        if (_overlay == null) PrepareOverlay();
        var frame = _overlay.Frame;
        if (!_drawing) frame.gameObject.SetActive(true);
        _drawing = true;

        // A local pixel at the satellite's depth. Project the actual 3D endpoints
        // before styling the arrows so foreshortening and perspective are preserved.
        float height = _mainCamera.pixelHeight;
        float scale = Mathf.Clamp(height / 1080f, .85f, 2f);
        float unitsPerPixel = 2f * (_mainCamera.orthographic ? 1 : origin.z)
            / (Mathf.Max(height, 1) * _mainCamera.projectionMatrix.m11);
        // Pull the overlay just in front of the hull, on the same camera ray.
        // Compensate for perspective so the anchor and arrow lengths stay put.
        var hull = origin.z < 20 * body.cameraDistanceRadius ? ProjectModel(body, pos, origin) : default;
        float frameDepth = Mathf.Max(_mainCamera.nearClipPlane + .001f, origin.z + hull.min.z - .001f);
        float frameScale = unitsPerPixel;
        Vector3 anchor = pos;
        if (hull.min.z < 0)
        {
            anchor = _mainCamera.ScreenToWorldPoint(new Vector3(origin.x, origin.y, frameDepth));
            if (!_mainCamera.orthographic) frameScale *= frameDepth / origin.z;
        }
        frame.SetPositionAndRotation(anchor, _mainCamera.transform.rotation);
        frame.localScale = Vector3.one * frameScale;
        float length = Mathf.Min(MaxWorldLength, vectorLength * PixelsPerLengthUnit * scale * unitsPerPixel);
        float opacity = 1 - Mathf.InverseLerp(labelFadeRange.x, labelFadeRange.y, origin.z);
        _plateCount = 0;

        Vector3 vel = body.velocity;
        var central = _bodyService?.CentralBody;
        Vector3 r = central ? pos - central.RenderPosition : Vector3.zero;
        bool moving = vel.sqrMagnitude > EPS;
        Vector3 normal = Vector3.zero;
        if (showNormal && central && moving)
        {
            Vector3 h = Vector3.Cross(r, vel);
            // Preserve the simulator's handedness, including its degenerate fallback.
            if (h.sqrMagnitude > H_MIN * H_MIN) normal = -h.normalized;
            else BuildTangentFrame(SafeNorm(r, Vector3.up), out _, out normal);
        }

        Draw(showVelocity && moving ? vel.normalized : Vector3.zero, velocityColor, velocityLabel3D);
        Draw(showRadial && r.sqrMagnitude > EPS ? r.normalized : Vector3.zero, radialColor, radialLabel3D);
        Draw(normal, normalColor, normalLabel3D);
        _overlay.Upload();

        void Draw(Vector3 direction, Color color, VectorLabel3D label)
        {
            var end = _mainCamera.WorldToScreenPoint(pos + direction * length);
            Vector2 tip = end - origin;
            float pixels = tip.magnitude;
            if (end.z <= 0 || pixels < 2f)
            {
                if (label) label.HideImmediate();
                return;
            }
            var axis = tip / pixels;
            // Leave enough shaft beyond the model for a foreshortened arrowhead.
            var extent = new Vector2(axis.x < 0 ? -hull.min.x : hull.max.x,
                                     axis.y < 0 ? -hull.min.y : hull.max.y);
            float clearance = ExitDistance(axis, extent);
            tip = axis * Mathf.Max(pixels, clearance + Mathf.Min(pixels, 32 * scale));
            _overlay.Arrow(tip, axis, Mathf.Min(scale, pixels / 24), color);
            if (!label) return;
            // An end-on axis has no readable projected direction. Fade its name
            // before it covers the spacecraft, independent of the zoom fade.
            float alpha = opacity * Mathf.InverseLerp(16 * scale, 37 * scale, pixels);
            if (alpha < .04f)
            {
                label.HideImmediate();
                return;
            }
            var size = new Vector2(label.Width(scale), 30 * scale);
            var plate = LabelRect(tip, axis, extent, size, scale);
            _overlay.Plate(plate, scale, color, alpha);
            label.Show(plate.center + Vector2.right * scale, scale, alpha);
        }
    }

    private Rect LabelRect(Vector2 tip, Vector2 axis, Vector2 extent, Vector2 size, float scale)
    {
        // Clear the hull with the whole nameplate, including on diagonal axes.
        float inset = ExitDistance(axis, size * .5f);
        float distance = Mathf.Max(tip.magnitude + inset, ExitDistance(axis, extent + size * .5f));
        Vector2 center = axis * (distance + 8 * scale);
        var rect = new Rect(center - size * .5f, size);
        // Push only the label, never the arrow. A move past the second name
        // can intersect the first, so recheck after each move.
        for (int pass = 0; pass < _plateCount; pass++)
        {
            bool moved = false;
            for (int i = 0; i < _plateCount; i++)
            {
                if (!rect.Overlaps(_plates[i])) continue;
                rect.y = axis.y >= 0 ? _plates[i].yMax + 4 * scale : _plates[i].yMin - size.y - 4 * scale;
                moved = true;
            }
            if (!moved) break;
        }
        _plates[_plateCount++] = rect;
        return rect;
    }

    public void ToggleFromUI() => ToggleAllVectors();

    public void ToggleAllVectors()
    {
        showVectors = !showVectors;
        if (!showVectors) ClearAll();
    }

    public void ClearAll()
    {
        _drawing = false;
        if (_overlay != null && _overlay.Frame) _overlay.Frame.gameObject.SetActive(false);
        else
        {
            velocityLabel3D?.HideImmediate();
            radialLabel3D?.HideImmediate();
            normalLabel3D?.HideImmediate();
        }
    }

    private static Vector3 SafeNorm(Vector3 v, Vector3 fallback)
    {
        float m = v.magnitude;
        if (m > EPS) return v / m;
        return (fallback.sqrMagnitude > 0f) ? fallback.normalized : Vector3.forward;
    }

    private static void BuildTangentFrame(Vector3 rHat, out Vector3 tHat, out Vector3 nFallback)
    {
        Vector3 refUp = Mathf.Abs(Vector3.Dot(rHat, Vector3.up)) < 0.9f
            ? Vector3.up
            : Vector3.forward;

        tHat = Vector3.Cross(refUp, rHat);
        if (tHat.sqrMagnitude < EPS)
        {
            refUp = Vector3.right;
            tHat = Vector3.Cross(refUp, rHat);
        }
        tHat.Normalize();

        nFallback = Vector3.Cross(rHat, tHat);
        nFallback.Normalize();
    }
}
