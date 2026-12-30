using UnityEngine;
using System.Collections.Generic;

// Consume node wheel input before CameraMovement.Update reads zoom.
[DefaultExecutionOrder(-100)]
[RequireComponent(typeof(Collider))]
public class NodeDragHandle : MonoBehaviour
{
    [Header("Optional")]
    [SerializeField] private ManeuverNodeIndicator indicator;
    [SerializeField] private float indicatorPickupPaddingPixels = 24f;

    private const float SamplesPerSecond = 1920f; // Former 32 samples/frame at 60 Hz.
    private static int wheelFrame = -1;
    public static bool ConsumedWheel => wheelFrame == Time.frameCount;

    private ManeuverNodeManager manager;
    private Camera cam;
    private bool dragging;
    private Vector2 lastPointer;
    private Vector2 dragPoint;
    private bool following;

    public void Init(ManeuverNodeManager owner)
    {
        manager = owner;
        cam = Camera.main;
        if (indicator == null)
            indicator = FindFirstObjectByType<ManeuverNodeIndicator>();
    }

    private void OnMouseDown()
    {
        if (manager != null && manager.timeController?.IsPlanningHeld != true &&
            manager.EditingNode?.marker == gameObject && !UIHelpers.PointerOverUI(Input.mousePosition))
            BeginDrag();
    }

    private void BeginDrag()
    {
        if (cam == null) cam = Camera.main;
        if (cam == null) return;
        dragging = true;
        following = false;
        lastPointer = Input.mousePosition;
        dragPoint = cam.WorldToScreenPoint(transform.position);
    }

    private void Update()
    {
        var node = manager != null && manager.timeController?.IsPlanningHeld != true ? manager.EditingNode : null;
        if (node == null || node.isFinalized || node.marker != gameObject ||
            node.trajectorySnapshot == null || node.trajectorySnapshot.Count < 2)
        {
            dragging = false;
            return;
        }

        if (cam == null) cam = Camera.main;
        if (cam == null) return;
        if (!Input.GetMouseButton(0)) dragging = false;

        Vector2 pointer = Input.mousePosition;
        float wheel = Input.mouseScrollDelta.y;
        if (!dragging && (wheel != 0 || Input.GetMouseButtonDown(0)))
        {
            Vector3 screen = cam.WorldToScreenPoint(transform.position);
            bool overNode = screen.z > 0 && (pointer - (Vector2)screen).sqrMagnitude <= 144f;
            if (!overNode && (indicator == null || !indicator.IsPointerOverIndicator(
                pointer, wheel != 0 ? 0f : indicatorPickupPaddingPixels))) return;
            if (UIHelpers.PointerOverUI(pointer)) return;
            if (wheel != 0)
            {
                wheelFrame = Time.frameCount;
                manager.NudgeNodeTime(wheel);
                return;
            }
            BeginDrag();
        }

        if (!dragging || !manager.TryGetCurrentNodeIndex(out float current)) return;

        // Scale motion, not distance to the cursor. Modifier changes never jump the marker.
        bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
        bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        Vector2 delta = pointer - lastPointer;
        lastPointer = pointer;
        if (delta == Vector2.zero && !following) return;

        dragPoint += delta * (ctrl ? 0.01f : shift ? 0.1f : 1f);
        float next = DragIndex(cam, node.trajectorySnapshot, dragPoint, current, Time.unscaledDeltaTime, out following);
        manager.SetNodeAtFloatIndex(next);
    }

    private static float DragIndex(Camera camera, List<Vector3> path, Vector2 pointer,
        float current, float elapsed, out bool following)
    {
        float travel = SamplesPerSecond * elapsed;
        float target = ClosestIndex(camera, path, pointer, current, travel);
        following = Mathf.Abs(current - target) > travel;
        return Mathf.MoveTowards(current, target, travel);
    }

    private static float ClosestIndex(Camera camera, List<Vector3> path, Vector2 pointer,
        float current, float travel)
    {
        // Search far enough to cover this frame even at low FPS. Stay on the nearby
        // branch when two sides of an edge-on orbit project onto the same pixel.
        int radius = Mathf.Max(96, Mathf.CeilToInt(travel) + 1);
        int first = Mathf.Max(0, Mathf.FloorToInt(current) - radius);
        int last = Mathf.Min(path.Count - 1, Mathf.CeilToInt(current) + radius);
        float best = current;
        float bestDistance = float.PositiveInfinity;
        Vector3 b = camera.WorldToScreenPoint(path[first]);
        for (int i = first; i < last; i++)
        {
            Vector3 a = b;
            b = camera.WorldToScreenPoint(path[i + 1]);
            if (a.z <= 0 || b.z <= 0) continue;

            Vector2 segment = b - a;
            if (segment.sqrMagnitude < 1e-10f) continue;
            Vector2 offset = pointer - (Vector2)a;
            float t = Mathf.Clamp01(Vector2.Dot(offset, segment) / segment.sqrMagnitude);
            float distance = (offset - segment * t).sqrMagnitude;
            if (!camera.orthographic)
                t = t * a.z / Mathf.Lerp(b.z, a.z, t);
            float candidate = i + t;
            if (distance < bestDistance || (distance == bestDistance &&
                Mathf.Abs(candidate - current) < Mathf.Abs(best - current)))
            {
                bestDistance = distance;
                best = candidate;
            }
        }
        return best;
    }
}
