using UnityEngine;
using TMPro;
using UnityEngine.UI;

public class ManeuverNodeIndicator : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private Canvas _canvas;
    [SerializeField] private Camera _mainCamera;
    [SerializeField] private RectTransform _iconRect;
    [SerializeField] private Graphic _iconGraphic;
    [SerializeField] private TMP_Text _label;
    [SerializeField] private ManeuverNodeManager _nodeManager;
    [SerializeField] private BodyService _bodyService;

    [Header("Behavior")]
    [Tooltip("Optional extra offset above the node in world space.")]
    [SerializeField] private Vector3 _worldOffset = Vector3.zero;

    [Tooltip("Padding in pixels from the screen edges.")]
    [SerializeField] private float _screenEdgePadding = 0f;

    [SerializeField] private bool _hideWhenOccludedByCentralBody = true;

    [Header("Viewport Rules")]
    [SerializeField, Range(0f, 0.2f)] private float _innerViewportMargin = 0.02f;

    [Header("Label Layout")]
    [Tooltip("Offset of the label relative to the indicator icon.")]
    [SerializeField] private Vector2 _labelOffset = new(0f, 38f);
    [SerializeField] private RectTransform[] _labelObstacles;

    [Header("State Colors")]
    [SerializeField] private Color _previewColor = new(0.3f, 1f, 0.7f, 1f);
    [SerializeField] private Color _finalizedColor = new(1f, 0.2f, 0.18f, 1f);

    private RectTransform _labelRect;
    private (BurnType type, bool vector, bool queued, int count, double seconds)? lastLabel;

    private void Awake()
    {
        if (_mainCamera == null)
            _mainCamera = Camera.main;

        if (_canvas == null && _iconRect != null)
            _canvas = _iconRect.GetComponentInParent<Canvas>();

        if (_label != null)
            _labelRect = _label.rectTransform;

        if (_iconGraphic == null && _iconRect != null)
            _iconGraphic = _iconRect.GetComponent<Graphic>();

        if (_iconGraphic) _iconGraphic.raycastTarget = false;
        if (_iconRect != null)
            _iconRect.gameObject.SetActive(false);
    }

    private void Update()
    {
        if (_iconRect == null || _canvas == null || _nodeManager == null)
            return;

        if (_mainCamera == null)
            _mainCamera = Camera.main;

        if (_mainCamera == null)
        {
            SetIndicatorVisible(false);
            return;
        }

        ManeuverNode node = GetCurrentNode();
        if (node == null || node.marker == null)
        {
            SetIndicatorVisible(false);
            return;
        }

        Transform target = node.marker.transform;
        Vector3 targetPos = target.position + _worldOffset;
        Vector3 camPos = _mainCamera.transform.position;

        if (_hideWhenOccludedByCentralBody && _bodyService != null)
        {
            var earth = _bodyService.CentralBody;
            if (earth != null && CameraVisibilityPolicy.IsOccludedByCentralBody(camPos, targetPos, earth))
            {
                SetIndicatorVisible(false);
                return;
            }
        }

        Vector3 viewportPos = _mainCamera.WorldToViewportPoint(targetPos);

        if (!CameraVisibilityPolicy.IsInsideViewport(viewportPos, _innerViewportMargin))
        {
            SetIndicatorVisible(false);
            return;
        }

        Vector2 screenPos = UIHelpers.IndicatorPosition(_mainCamera.pixelRect, viewportPos, _screenEdgePadding);

        RectTransform canvasRect = _canvas.transform as RectTransform;
        Camera uiCam = _canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _mainCamera;

        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(
        canvasRect, screenPos, uiCam, out var localPoint))
        {
            _iconRect.anchoredPosition = localPoint;

            if (_label != null)
            {
                // A scheduled burn already has a countdown in the open plan.
                bool inPlan = node.isFinalized && _nodeManager.uiController && _nodeManager.uiController.TimelineVisible;
                bool show = !inPlan && PositionLabel(canvasRect, localPoint);
                UIHelpers.SetActive(_label.gameObject, show);
                if (show) RefreshLabel(node);
            }

            ApplyNodeColor(node);
            SetIndicatorVisible(true);
        }
        else
        {
            SetIndicatorVisible(false);
        }
    }

    private bool PositionLabel(RectTransform canvas, Vector2 marker)
    {
        // The HUD is axis aligned. Restrict the label to the free interval
        // containing its marker, including after a window resize or Fit orbit.
        float dy = marker.y >= 0 ? -_labelOffset.y : _labelOffset.y;
        return TryPlaceLabel(canvas, marker, marker.y + dy) || TryPlaceLabel(canvas, marker, marker.y - dy);
    }

    private bool TryPlaceLabel(RectTransform canvas, Vector2 marker, float y)
    {
        float left = canvas.rect.xMin, right = canvas.rect.xMax;
        var half = _labelRect.rect.size * .5f;
        if (y - half.y < canvas.rect.yMin + 88 || y + half.y > canvas.rect.yMax - 76) return false;
        if (_labelObstacles != null)
        {
            foreach (var obstacle in _labelObstacles)
            {
                if (!obstacle || !obstacle.gameObject.activeInHierarchy) continue;
                var min = canvas.InverseTransformPoint(obstacle.TransformPoint(obstacle.rect.min));
                var max = canvas.InverseTransformPoint(obstacle.TransformPoint(obstacle.rect.max));
                if (y + half.y < min.y || y - half.y > max.y) continue;
                if (marker.x >= max.x) left = Mathf.Max(left, max.x);
                else if (marker.x <= min.x) right = Mathf.Min(right, min.x);
                else return false;
            }
        }
        float inset = half.x + 8;
        if (right - left < 2 * inset) return false;
        float x = Mathf.Clamp(marker.x + _labelOffset.x, left + inset, right - inset);
        _labelRect.anchoredPosition = new Vector2(x, y) - marker;
        return true;
    }

    private ManeuverNode GetCurrentNode()
    {
        if (_nodeManager == null || !_nodeManager.HasNode)
            return null;

        return _nodeManager.EditingNode;
    }

    private void RefreshLabel(ManeuverNode node)
    {
        if (_nodeManager.bodyRuntimeCoordinator == null)
        {
            lastLabel = null;
            _label.text = "Node";
            return;
        }

        double now = _nodeManager.bodyRuntimeCoordinator.SimulationTimeSeconds;
        double ignition = ManeuverNodeTiming.IgnitionTime(node, _bodyService, now);
        double elapsed = -UIHelpers.BurnCountdown(ignition - now);
        int count = _nodeManager.ManualNodeCount;
        var key = (node.burnType, node.usesVectorDirection, node.isFinalized, count, elapsed);
        if (lastLabel == key) return;
        lastLabel = key;
        string burnName = node.usesVectorDirection ? "Vector" : node.burnType.ToDisplayName();
        string sign = elapsed < 0 ? "T−" : "T+";
        int selected = !node.isFinalized ? count : 1;
        string sequence = count > 1 ? $" [{selected}/{count}]" : string.Empty;
        _label.text = $"{burnName}{sequence}   {sign}{System.Math.Abs(elapsed):0} s";
    }

    private void ApplyNodeColor(ManeuverNode node)
    {
        if (_iconGraphic == null || node == null)
            return;

        _iconGraphic.color = node.isFinalized ? _finalizedColor : _previewColor;
    }



    private void SetIndicatorVisible(bool visible)
    {
        if (_iconRect != null && _iconRect.gameObject.activeSelf != visible)
            _iconRect.gameObject.SetActive(visible);
    }

    public bool IsIndicatorVisible()
    {
        return _iconRect != null && _iconRect.gameObject.activeSelf;
    }

    public bool IsPointerOverIndicator(Vector2 screenPoint, float extraPaddingPixels = 0f)
    {
        if (!IsIndicatorVisible() || _iconRect == null)
            return false;

        Camera uiCam = (_canvas != null && _canvas.renderMode == RenderMode.ScreenSpaceOverlay)
            ? null
            : _mainCamera;

        return RectTransformUtility.RectangleContainsScreenPoint(_iconRect, screenPoint, uiCam) ||
               IsScreenPointNearIndicator(screenPoint, extraPaddingPixels, uiCam);
    }

    private readonly Vector3[] corners = new Vector3[4];

    private bool IsScreenPointNearIndicator(Vector2 screenPoint, float padding, Camera uiCam)
    {
        _iconRect.GetWorldCorners(corners);

        Vector2 min = RectTransformUtility.WorldToScreenPoint(uiCam, corners[0]);
        Vector2 max = min;

        for (int i = 1; i < 4; i++)
        {
            Vector2 p = RectTransformUtility.WorldToScreenPoint(uiCam, corners[i]);
            min = Vector2.Min(min, p);
            max = Vector2.Max(max, p);
        }

        min -= Vector2.one * padding;
        max += Vector2.one * padding;

        return screenPoint.x >= min.x && screenPoint.x <= max.x &&
               screenPoint.y >= min.y && screenPoint.y <= max.y;
    }
}
