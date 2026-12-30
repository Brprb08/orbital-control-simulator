using Unity.Mathematics;
using UnityEngine;

public class AttitudeController : MonoBehaviour
{
    public enum PointingMode
    {
        Velocity,
        Retrograde,
        Nadir,
        Zenith,
        Normal,
        AntiNormal,
        Inertial,
        Manual,
        HoldCurrent
    }

    [Header("Mode")]
    public PointingMode mode = PointingMode.Velocity;
    public Vector3 inertialDirection = Vector3.right;
    public bool snapAttitude = false;

    [Header("Slew")]
    [Tooltip("Max body pointing slew rate (deg/s) for smooth mode.")]
    public float maxSlewRateDegPerSec = 60f;
    [Tooltip("Roll hold weight (0..1) toward the 'upHint' vector.")]
    [Range(0f, 1f)] public float rollHold = 1.0f;

    [Header("Debug")]
    public Vector3 primaryWorld;
    public Vector3 upHintWorld;

    private Vector3 vCache = Vector3.right;
    private Vector3 hCache = Vector3.up;

    private const float EPS = 1e-8f;
    private const float CROSS_EPS2 = 1e-10f;

    private NBody nbody;
    private SimContext ctx;
    private ICameraTracker tracker;
    private bool initialAlignment = true;
    private bool holdValid;
    internal PointingMode ResumeMode { get; private set; }
    private Vector3 holdX, holdY;

    public void Initialize(SimContext ctx)
    {
        UnbindTrackingEvents();
        this.ctx = ctx;
        nbody = GetComponent<NBody>();
        tracker = ctx.CameraTracker;
        if (tracker != null)
        {
            tracker.OnTrackedBodyChanged += OnSelection;
            tracker.OnModeChanged += OnCameraMode;
        }
        OnSelection(tracker?.CurrentBody);

        // A paused launch can be saved or locked before the first physics
        // tick. Give the model and the predictor the same initial direction.
        if (initialAlignment && nbody && mode == PointingMode.Velocity)
        {
            var position = nbody.state.position.ToVector3();
            var velocity = nbody.state.velocity.ToVector3();
            if (position == Vector3.zero)
            {
                // Scene spacecraft populate their double-precision state in Start.
                position = transform.position;
                velocity = nbody.velocity;
            }
            var earth = ctx.BodyService?.CentralBody;
            var r = earth ? position - earth.transform.position : position;
            if (r.sqrMagnitude > EPS && velocity.sqrMagnitude > EPS)
                ApplyOrientation(0, r, velocity, velocity);
        }
    }

    // Keep the component's enabled state for view bindings. It no longer owns a
    // FixedUpdate, so enabling it cannot reset or accelerate the physical slew.
    private void OnSelection(NBody selected) => enabled = nbody && !nbody.isCentralBody &&
        (tracker == null || selected == nbody);
    private void OnCameraMode(CameraMode _) => OnSelection(tracker?.CurrentBody);
    private void OnDestroy() => UnbindTrackingEvents();

    internal void UnbindTrackingEvents()
    {
        if (tracker == null) return;
        tracker.OnTrackedBodyChanged -= OnSelection;
        tracker.OnModeChanged -= OnCameraMode;
        tracker = null;
    }

    // A freshly spawned spacecraft defaults to prograde even if a plan is
    // entered while paused, before its first physics step.
    internal double3 InitialForward(double3 velocity) =>
        math.normalizesafe(initialAlignment && mode == PointingMode.Velocity ? velocity : transform.forward.ToDouble3(),
            new double3(0, 0, 1));

    // The physics driver advances every registered spacecraft, independent of view.
    internal void Advance(float stepDt, Vector3 r, Vector3 v, Vector3? nozzle = null)
    {
        if (!nbody || !nbody.isActiveAndEnabled || !(stepDt > 0)) return;
        ApplyOrientation(stepDt, r, v, nozzle);
    }

    private void ApplyOrientation(float stepDt, Vector3 r, Vector3 v, Vector3? nozzle)
    {
        Vector3 xTarget, yUpHint;

        if (mode == PointingMode.HoldCurrent)
        {
            if (!holdValid) CaptureHoldFromCurrent();
            xTarget = holdX;
            yUpHint = holdY;
        }
        else
        {
            ComputeTargetAxes(r, v, out xTarget, out yUpHint);
            holdValid = false;
        }

        primaryWorld = xTarget;
        upHintWorld = yUpHint;

        bool doSnap = snapAttitude || initialAlignment;
        initialAlignment = false;
        float maxStep = Mathf.Max(0, maxSlewRateDegPerSec) * stepDt;
        Vector3 x = (nozzle ?? xTarget).normalized;
        // Give the thrust axis priority. A simultaneous change in the roll
        // reference must not cost an arbitrary fraction of a commanded slew.
        if (!doSnap && !nozzle.HasValue && maxStep < 180)
        {
            var axis = BurnAxis.Capture(this, v.ToDouble3());
            axis.Prepare(x.ToDouble3(), stepDt);
            x = axis.Direction(x.ToDouble3()).ToVector3();
        }
        Vector3 z = Vector3.Cross(x, yUpHint);
        if (z.sqrMagnitude < CROSS_EPS2)
            z = Vector3.Cross(x, Mathf.Abs(x.y) < .99f ? Vector3.up : Vector3.right);
        z.Normalize();
        Vector3 y = Vector3.Cross(z, x);

        var target = Quaternion.LookRotation(x, y);
        if (doSnap || maxStep >= 360)
        {
            transform.rotation = target;
            return;
        }

        // Parallel transport the previous up axis, then use any remaining
        // rotation for roll. LookRotation keeps small nozzle changes exact
        // even when FromToRotation rounded the rotation to identity.
        var previous = transform.forward;
        float turn = Mathf.Atan2(Vector3.Cross(previous, x).magnitude, Vector3.Dot(previous, x)) * Mathf.Rad2Deg;
        var up = Quaternion.FromToRotation(previous, x) * transform.up;
        var current = Quaternion.LookRotation(x, up);
        transform.rotation = Quaternion.RotateTowards(current, target, Mathf.Max(0, maxStep - turn));
    }

    public void SetMode(PointingMode newMode)
    {
        initialAlignment = false; // Includes restoring a saved orientation mid-slew.
        if (mode != newMode) ctx?.Scenarios?.Modified();
        if (newMode == PointingMode.HoldCurrent)
        {
            if (mode != PointingMode.HoldCurrent) ResumeMode = mode;
            CaptureHoldFromCurrent();
        }
        else holdValid = false;

        mode = newMode;
    }

    public void FreezeCurrentAttitude() => SetMode(PointingMode.HoldCurrent);

    internal void ResumeTracking()
    {
        if (mode == PointingMode.HoldCurrent) SetMode(ResumeMode);
    }

    internal void RestoreMode(PointingMode saved, PointingMode prior)
    {
        SetMode(saved);
        if (saved == PointingMode.HoldCurrent) ResumeMode = prior;
    }

    private void CaptureHoldFromCurrent()
    {
        holdX = (transform.forward.sqrMagnitude > EPS) ? transform.forward : Vector3.forward;
        holdY = (transform.up.sqrMagnitude > EPS) ? transform.up : Vector3.up;
        holdValid = true;
    }

    public void SetInertialDirection(Vector3 worldDir)
    {
        if (worldDir.sqrMagnitude > EPS) inertialDirection = worldDir.normalized;
    }

    private void ComputeTargetAxes(Vector3 r, Vector3 v, out Vector3 xHat, out Vector3 yUp)
    {
        Vector3 center = Vector3.zero;
        Vector3 worldPos = center + r;

        OrbitalFrame frame = OrbitalFrameUtility.Build(
            worldPos,
            v,
            center,
            ref vCache,
            ref hCache
        );

        switch (mode)
        {
            case PointingMode.Velocity:
                xHat = frame.prograde;
                yUp = frame.radialOut;
                break;

            case PointingMode.Retrograde:
                xHat = frame.retrograde;
                yUp = frame.radialOut;
                break;

            case PointingMode.Nadir:
                xHat = frame.radialIn;
                yUp = frame.prograde;
                break;

            case PointingMode.Zenith:
                xHat = frame.radialOut;
                yUp = frame.prograde;
                break;

            case PointingMode.Normal:
                if (frame.hasNormal)
                {
                    xHat = frame.normal;
                    yUp = frame.prograde;
                }
                else
                {
                    BuildTangentFrame(frame.radialOut, out var tHat, out var nFb);
                    xHat = nFb;
                    Vector3 vT = v - Vector3.Dot(v, frame.radialOut) * frame.radialOut;
                    yUp = (vT.sqrMagnitude > CROSS_EPS2) ? vT.normalized : tHat;
                }
                break;

            case PointingMode.AntiNormal:
                if (frame.hasNormal)
                {
                    xHat = frame.antiNormal;
                    yUp = frame.prograde;
                }
                else
                {
                    BuildTangentFrame(frame.radialOut, out var tHat, out var nFb);
                    xHat = -nFb;
                    Vector3 vT = v - Vector3.Dot(v, frame.radialOut) * frame.radialOut;
                    yUp = (vT.sqrMagnitude > CROSS_EPS2) ? vT.normalized : tHat;
                }
                break;

            case PointingMode.Inertial:
                xHat = SafeNorm(inertialDirection, Vector3.right);
                yUp = Vector3.up;
                break;

            case PointingMode.Manual:
            default:
                xHat = transform.forward;
                yUp = transform.up;
                break;
        }

        if (rollHold < 1f && mode != PointingMode.Manual)
        {
            yUp = Vector3.Slerp(Vector3.up, yUp, rollHold).normalized;
        }
    }

    private static void BuildTangentFrame(Vector3 rHat, out Vector3 tHat, out Vector3 nFallback)
    {
        Vector3 refUp = (Mathf.Abs(Vector3.Dot(rHat, Vector3.up)) < 0.9f) ? Vector3.up : Vector3.forward;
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

    private static Vector3 SafeNorm(Vector3 v, Vector3 fallback)
    {
        float m = v.magnitude;
        return (m > EPS) ? (v / m) : (fallback.sqrMagnitude > 0f ? fallback.normalized : Vector3.forward);
    }
}
