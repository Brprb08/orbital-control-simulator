using System.Collections;
using UnityEngine;

/// <summary>
/// Owns quick and debounced long trajectory preview timing for manual placement.
/// </summary>
internal sealed class ManualVelocityPreviewController
{
    private readonly MonoBehaviour owner;
    private readonly TrajectoryRenderer trajectoryRenderer;
    private readonly BodyService bodyService;
    private readonly float minPreviewInterval;
    private readonly float directionAngleThresholdDeg;
    private readonly float speedThreshold;
    private readonly float longPreviewDelay;

    private Coroutine longPreviewCoroutine;
    private float lastPreviewTime = -999f;
    private Vector3 lastPreviewVelocity = new(float.NaN, float.NaN, float.NaN);
    private Vector3 lastPreviewDirection = new(float.NaN, float.NaN, float.NaN);

    public ManualVelocityPreviewController(
        MonoBehaviour owner,
        TrajectoryRenderer trajectoryRenderer,
        BodyService bodyService,
        float minPreviewInterval,
        float directionAngleThresholdDeg,
        float speedThreshold,
        float longPreviewDelay)
    {
        this.owner = owner;
        this.trajectoryRenderer = trajectoryRenderer;
        this.bodyService = bodyService;
        this.minPreviewInterval = minPreviewInterval;
        this.directionAngleThresholdDeg = directionAngleThresholdDeg;
        this.speedThreshold = speedThreshold;
        this.longPreviewDelay = longPreviewDelay;
    }

    public void ResetChangeTracking()
    {
        lastPreviewTime = -999f;
        lastPreviewDirection = new Vector3(float.NaN, float.NaN, float.NaN);
        lastPreviewVelocity = new Vector3(float.NaN, float.NaN, float.NaN);
    }

    public void RequestPreview(
        bool hasPendingPlacement,
        GameObject pendingBody,
        Vector3 velocity,
        Vector3 stagedDirection,
        float bodyMass)
    {
        TryQuickPreview(hasPendingPlacement, pendingBody, velocity, stagedDirection, bodyMass);
        ScheduleLongPreview(hasPendingPlacement, pendingBody, velocity, bodyMass);
    }

    public void CancelLongPreview()
    {
        if (longPreviewCoroutine != null && owner != null)
            owner.StopCoroutine(longPreviewCoroutine);

        longPreviewCoroutine = null;
    }

    private void TryQuickPreview(
        bool hasPendingPlacement,
        GameObject pendingBody,
        Vector3 velocity,
        Vector3 stagedDirection,
        float bodyMass)
    {
        if (!hasPendingPlacement || pendingBody == null || trajectoryRenderer == null)
            return;

        if (bodyService == null || bodyService.CentralBody == null)
            return;

        if ((Time.unscaledTime - lastPreviewTime) < minPreviewInterval)
            return;

        if (!ChangedEnough(velocity, stagedDirection))
            return;

        trajectoryRenderer.QuickPreviewFromState(pendingBody.transform.position, velocity, bodyMass);

        lastPreviewTime = Time.unscaledTime;
        lastPreviewDirection = stagedDirection;
        lastPreviewVelocity = velocity;
    }

    private bool ChangedEnough(Vector3 velocity, Vector3 stagedDirection)
    {
        if (stagedDirection == Vector3.zero)
            return false;

        bool hasNoPreviousDirection = float.IsNaN(lastPreviewDirection.x);
        bool hasNoPreviousVelocity = float.IsNaN(lastPreviewVelocity.x);
        if (hasNoPreviousDirection || hasNoPreviousVelocity)
            return true;

        bool directionChanged = Vector3.Angle(lastPreviewDirection, stagedDirection) > directionAngleThresholdDeg;
        bool speedChanged = Mathf.Abs(velocity.magnitude - lastPreviewVelocity.magnitude) > speedThreshold;

        return directionChanged || speedChanged;
    }

    private void ScheduleLongPreview(
        bool hasPendingPlacement,
        GameObject pendingBody,
        Vector3 velocity,
        float bodyMass)
    {
        if (owner == null)
            return;

        if (!hasPendingPlacement || pendingBody == null || trajectoryRenderer == null)
            return;

        CancelLongPreview();
        longPreviewCoroutine = owner.StartCoroutine(LongPreviewAfterIdle(pendingBody, velocity, bodyMass));
    }

    private IEnumerator LongPreviewAfterIdle(GameObject pendingBody, Vector3 velocity, float bodyMass)
    {
        float elapsedSeconds = 0f;
        while (elapsedSeconds < longPreviewDelay)
        {
            elapsedSeconds += Time.unscaledDeltaTime;
            yield return null;
        }

        if (trajectoryRenderer == null || pendingBody == null)
        {
            longPreviewCoroutine = null;
            yield break;
        }

        trajectoryRenderer.QuickPreviewOnceLong(
            pendingBody.transform.position,
            velocity,
            bodyMass,
            steps: 0,
            dt: 0f,
            singleOrbit: true,
            smoothClosedLoop: false
        );
        longPreviewCoroutine = null;
    }
}
