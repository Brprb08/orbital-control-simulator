using UnityEngine;
using System.Collections.Generic;

[RequireComponent(typeof(Collider))]
public class NodeDragHandle : MonoBehaviour
{
    [Header("Optional")]
    [SerializeField] private ManeuverNodeIndicator indicator;
    [SerializeField] private float indicatorPickupPaddingPixels = 24f;

    [Header("Drag Performance")]
    [SerializeField, Min(8)] private int localSegmentSearchRadius = 96;
    [SerializeField, Min(16)] private int fallbackSegmentSearchRadius = 320;
    [SerializeField, Min(1f)] private float maxIndexJumpPerFrame = 32f;

    ManeuverNodeManager mgr;
    Camera cam;
    bool dragging;
    int lastBestSegment = -1;
    float lastDraggedFloatIndex = -1f;

    ManeuverNode CurrentNode =>
        (mgr != null && mgr.HasNode) ? mgr.EditingNode : null;

    List<Vector3> Traj =>
        CurrentNode != null ? CurrentNode.trajectorySnapshot : null;

    public void Init(ManeuverNodeManager manager)
    {
        mgr = manager;
        cam = Camera.main;

        if (indicator == null)
            indicator = FindFirstObjectByType<ManeuverNodeIndicator>();
    }

    void OnMouseDown()
    {
        if (mgr == null) return;
        var node = CurrentNode;
        if (node == null || node.isFinalized) return;

        BeginDrag();
    }

    void OnMouseUp()
    {
        EndDrag();
    }

    void Update()
    {
        if (mgr == null) return;

        var node = CurrentNode;
        var traj = Traj;
        if (node == null || node.isFinalized || traj == null || traj.Count < 2)
        {
            dragging = false;
            lastBestSegment = -1;
            lastDraggedFloatIndex = -1f;
            return;
        }

        if (cam == null) cam = Camera.main;
        if (cam == null) return;

        // The screen-space indicator is also a drag target.
        if (!dragging && Input.GetMouseButtonDown(0))
        {
            if (indicator != null &&
                indicator.IsIndicatorVisible() &&
                indicator.IsPointerOverIndicator(Input.mousePosition, indicatorPickupPaddingPixels))
            {
                BeginDrag();
            }
        }

        if (!dragging)
            return;

        if (!Input.GetMouseButton(0))
        {
            EndDrag();
            return;
        }

        if (!mgr.TryGetCurrentNodeIndex(out float currentFloatIndex))
            return;

        float referenceFloatIndex = lastDraggedFloatIndex >= 0f
            ? lastDraggedFloatIndex
            : currentFloatIndex;

        Ray ray = cam.ScreenPointToRay(Input.mousePosition);

        int count = traj.Count;
        int bestSeg = -1;
        float bestSegT = 0f;
        float bestScore = float.PositiveInfinity;

        int searchAnchor = lastBestSegment >= 0
            ? lastBestSegment
            : Mathf.Clamp(Mathf.RoundToInt(referenceFloatIndex), 0, count - 2);

        EvaluateSegmentRange(
            ray,
            traj,
            referenceFloatIndex,
            Mathf.Max(0, searchAnchor - localSegmentSearchRadius),
            Mathf.Min(count - 2, searchAnchor + localSegmentSearchRadius),
            ref bestSeg,
            ref bestSegT,
            ref bestScore
        );

        if (bestSeg < 0 && lastBestSegment < 0)
        {
            int fallbackAnchor = Mathf.Clamp(Mathf.RoundToInt(referenceFloatIndex), 0, count - 2);
            EvaluateSegmentRange(
                ray,
                traj,
                referenceFloatIndex,
                Mathf.Max(0, fallbackAnchor - fallbackSegmentSearchRadius),
                Mathf.Min(count - 2, fallbackAnchor + fallbackSegmentSearchRadius),
                ref bestSeg,
                ref bestSegT,
                ref bestScore
            );
        }

        if (bestSeg < 0 && lastBestSegment < 0)
        {
            EvaluateSegmentRange(
                ray,
                traj,
                referenceFloatIndex,
                0,
                count - 2,
                ref bestSeg,
                ref bestSegT,
                ref bestScore
            );
        }

        if (bestSeg < 0)
            return;

        lastBestSegment = bestSeg;

        float newFloatIndex = bestSeg + bestSegT;
        newFloatIndex = Mathf.MoveTowards(referenceFloatIndex, newFloatIndex, maxIndexJumpPerFrame);
        lastDraggedFloatIndex = newFloatIndex;

        // Move node along trajectory -> updates burnTime + position
        mgr.DragNodeToFloatIndex(newFloatIndex);
    }

    private void BeginDrag()
    {
        dragging = true;
        lastBestSegment = -1;

        if (mgr != null && mgr.TryGetCurrentNodeIndex(out float currentFloatIndex))
            lastDraggedFloatIndex = currentFloatIndex;
        else
            lastDraggedFloatIndex = -1f;
    }

    private void EndDrag()
    {
        dragging = false;
        lastBestSegment = -1;
        lastDraggedFloatIndex = -1f;
    }

    private static void EvaluateSegmentRange(
        Ray ray,
        List<Vector3> traj,
        float currentFloatIndex,
        int startSeg,
        int endSeg,
        ref int bestSeg,
        ref float bestSegT,
        ref float bestScore)
    {
        const float indexWeight = 0.1f;

        for (int i = startSeg; i <= endSeg; i++)
        {
            Vector3 a = traj[i];
            Vector3 b = traj[i + 1];

            ClosestPointsRaySegment(ray, a, b, out float segT, out float sqrDist);
            segT = Mathf.Clamp01(segT);

            float candidateIndex = i + segT;
            float deltaIndex = Mathf.Abs(candidateIndex - currentFloatIndex);
            // Prefer nearby trajectory indices when projected orbit segments overlap.
            float score = sqrDist + (deltaIndex * indexWeight);

            if (score < bestScore)
            {
                bestScore = score;
                bestSeg = i;
                bestSegT = segT;
            }
        }
    }

    /// <summary>
    /// Finds the segment fraction and squared distance used to score a drag candidate.
    /// </summary>
    static void ClosestPointsRaySegment(
        Ray ray,
        Vector3 segmentStart,
        Vector3 segmentEnd,
        out float segmentFraction,
        out float squaredDistance)
    {
        Vector3 rayDirection = ray.direction.normalized;
        Vector3 segmentDirection = segmentEnd - segmentStart;
        Vector3 originOffset = ray.origin - segmentStart;

        float rayLengthSquared = Vector3.Dot(rayDirection, rayDirection);
        float segmentLengthSquared = Vector3.Dot(segmentDirection, segmentDirection);
        float directionDot = Vector3.Dot(rayDirection, segmentDirection);
        float rayOffsetDot = Vector3.Dot(rayDirection, originOffset);
        float segmentOffsetDot = Vector3.Dot(segmentDirection, originOffset);
        float denominator = rayLengthSquared * segmentLengthSquared - directionDot * directionDot;

        // Near-parallel or zero-length segments need a projection fallback.
        float fraction = denominator < 1e-6f || segmentLengthSquared < 1e-8f
            ? (segmentLengthSquared > 1e-8f ? -segmentOffsetDot / segmentLengthSquared : 0f)
            : (directionDot * rayOffsetDot - rayLengthSquared * segmentOffsetDot) / denominator;
        segmentFraction = Mathf.Clamp01(fraction);
        Vector3 segmentPoint = segmentStart + segmentDirection * segmentFraction;

        // Project the selected segment point onto the forward half of the mouse ray.
        Vector3 offsetToSegment = segmentPoint - ray.origin;
        float rayDistance = Vector3.Dot(offsetToSegment, rayDirection) / Mathf.Max(1e-6f, rayLengthSquared);
        Vector3 rayPoint = ray.origin + rayDirection * Mathf.Max(rayDistance, 0f);
        squaredDistance = (segmentPoint - rayPoint).sqrMagnitude;
    }
}
