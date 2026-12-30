using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Handles camera positioning, rotation, and zoom for a focus supplied by CameraController.
/// </summary>
public class CameraMovement : MonoBehaviour
{
    [Header("Applied Focus")]
    [SerializeField] private NBody focusBody;
    [SerializeField] private Transform focusPlaceholder;
    [SerializeField] private NBody earthFocusBody;
    public Transform cameraPivotTransform;
    public Transform cameraTransform;
    [Tooltip("Earth-centred scenery outside the moving bodies, including the atmosphere.")]
    [SerializeField] private Transform environment;

    [Header("Camera Distance + Zoom")]
    public float distance = 100f;
    public float height = 30f;
    public float baseZoomSpeed = 40f;
    public float maxCameraDistance = 50000f;
    [SerializeField, Min(0f)] private float closeZoomHeightRatio = 0.25f;
    private float minCameraDistance = 0.1f;
    private float trackedHullRadius;
    private float? savedNearPlane;

    [Header("Camera State")]
    [SerializeField] private bool inEarthFocus = false;
    [SerializeField] private bool isFreeCamMode = false;
    private Camera mainCamera;
    private RendezvousView pair;
    internal readonly CloseUpFrame CloseUp = new();
    public bool IsRendezvousView => pair?.Target != null;

    internal ScenarioData.PairCamera CapturePairCamera() => IsRendezvousView ? pair.Capture() : null;

    public bool FrameRendezvousTarget(NBody controlled, NBody target, ScenarioData.PairCamera saved = null)
    {
        if (!mainCamera || isFreeCamMode || inEarthFocus || focusBody != controlled ||
            !controlled || !target || target == controlled || flightView.HasValue) return false;
        ClearRendezvousFocus();
        pair = new RendezvousView(mainCamera, controlled, target, saved);
        return true;
    }

    public void ClearRendezvousFocus()
    {
        CloseUp.Clear();
        pair?.Restore();
        pair = null;
        RestoreTrackingLens();
    }

    public Camera MainCamera => mainCamera;
    public bool IsFreeCamMode => isFreeCamMode;

    [Header("Nearby Satellite Smoothing")]
    [Tooltip("Untracked satellites within this distance of the actual camera are visually interpolated. Kilometers; 0 disables proximity smoothing.")]
    [SerializeField, Min(0f)] private float satelliteSmoothingDistanceKm = 500f;
    [Tooltip("Extra distance before a nearby satellite stops smoothing, preventing boundary flicker.")]
    [SerializeField, Range(0f, 1f)] private float satelliteSmoothingExitBuffer = 0.25f;
    private int smoothingCameraFrame = -1;
    private Vector3 smoothingCameraPosition;

    internal bool ShouldSmoothNearbySatellite(Vector3 position, bool wasNearby)
    {
        if (mainCamera == null || !(satelliteSmoothingDistanceKm > 0f)) return false;
        // One camera-position snapshot per frame keeps all consumers consistent regardless
        // of whether they query before or after camera LateUpdate.
        if (smoothingCameraFrame != Time.frameCount)
        {
            smoothingCameraFrame = Time.frameCount;
            smoothingCameraPosition = mainCamera.transform.position;
        }
        float radius = satelliteSmoothingDistanceKm / SimulationUnits.KilometersPerUnit;
        if (wasNearby) radius *= 1f + Mathf.Clamp01(satelliteSmoothingExitBuffer);
        return (position - smoothingCameraPosition).sqrMagnitude <= radius * radius;
    }

    [Header("UI Input Guards")]

    [Header("Constants")]
    private float yaw = 0f;
    private float pitch = 20f;
    public float sensitivity = 100f;

    private SimContext simulation;
    private bool isRightMouseHeld = false;
    /// <summary>Initializes references from the simulation context.</summary>
    public void Initialize(SimContext ctx)
    {
        if (simulation?.BodyRuntimeCoordinator)
            simulation.BodyRuntimeCoordinator.SatellitesCollided -= FollowImpact;
        simulation = ctx;
        mainCamera = GetComponentInChildren<Camera>();
        if (simulation?.BodyRuntimeCoordinator)
            simulation.BodyRuntimeCoordinator.SatellitesCollided += FollowImpact;
    }

    // A tracked impact gets a brief, skippable shot. Only the point in
    // space survives the collision. Tracking has already moved to a survivor.
    private Vector3 impactPosition;
    private double impactUntil;
    internal bool ShowingImpact => Time.realtimeSinceStartupAsDouble < impactUntil &&
        !isFreeCamMode && !inEarthFocus && !flightView.HasValue;

    private void FollowImpact(NBody a, NBody b, Unity.Mathematics.double3 point)
    {
        if (!Application.isPlaying || !isActiveAndEnabled || !mainCamera || inEarthFocus || isFreeCamMode ||
            (focusBody != a && focusBody != b) || simulation.UIRoot?.FlightViewCovered == true) return;
        impactPosition = point.ToVector3();
        impactUntil = Time.realtimeSinceStartupAsDouble + 2;
    }

    // Tutorial checks run in LateUpdate, after the camera accepts or rejects input.
    internal bool RotatedThisFrame { get; private set; }
    internal bool ZoomedThisFrame { get; private set; }

    private void OnEnable()
    {
        RenderPipelineManager.beginCameraRendering += BeforeRendering;
        RenderPipelineManager.endCameraRendering += AfterRendering;
    }

    private void BeforeRendering(ScriptableRenderContext context, Camera camera)
    {
        if (camera == mainCamera && CloseUp.Active) CloseUp.Begin(simulation?.BodyService?.Bodies, environment);
    }

    private void AfterRendering(ScriptableRenderContext context, Camera camera)
    {
        if (camera == mainCamera) CloseUp.Restore();
    }

    // Menus disable input temporarily. Keep the observed pair while saving.
    private void OnDisable()
    {
        RenderPipelineManager.beginCameraRendering -= BeforeRendering;
        RenderPipelineManager.endCameraRendering -= AfterRendering;
        CloseUp.Clear();
        isRightMouseHeld = RotatedThisFrame = ZoomedThisFrame = false;
        impactUntil = 0;
    }

    private void OnDestroy()
    {
        if (simulation?.BodyRuntimeCoordinator)
            simulation.BodyRuntimeCoordinator.SatellitesCollided -= FollowImpact;
        ClearRendezvousFocus();
    }

    void Update()
    {
        RotatedThisFrame = ZoomedThisFrame = false;
        if (ShowingImpact && (Input.anyKeyDown || Input.mouseScrollDelta.y != 0)) impactUntil = 0;
        if (simulation?.UIRoot?.GroundTrackOpen == true || (simulation?.UIRoot?.FlightPickerOpen == true && !simulation.UIRoot.ViewingFleetNodes))
        {
            isRightMouseHeld = false;
            return;
        }
        if (!isFreeCamMode)
        {
            if (Input.GetMouseButtonDown(1) && !UIHelpers.PointerOverUI(Input.mousePosition))
            {
                // Sync rotation on initial press
                Vector3 currentEuler = cameraPivotTransform.rotation.eulerAngles;
                yaw = currentEuler.y;
                pitch = currentEuler.x;
                if (pitch > 180f) pitch -= 360f; // normalize once
                isRightMouseHeld = true;
            }

            if (!Input.GetMouseButton(1))
            {
                isRightMouseHeld = false;
            }

            if (isRightMouseHeld)
            {
                float x = Input.GetAxis("Mouse X");
                float y = Input.GetAxis("Mouse Y");
                RotatedThisFrame = x != 0 || y != 0;
                float degrees = sensitivity * .01f;
                if (pair != null && !flightView.HasValue)
                    pair.Rotate(x * degrees, y * degrees);
                else
                {
                    yaw += x * degrees;
                    pitch = Mathf.Clamp(pitch - y * degrees, -80f, 80f);
                    cameraPivotTransform.rotation = Quaternion.Euler(pitch, yaw, 0f);
                }
            }

            HandleZoom();
        }
    }

    /// <summary>
    /// Positions the camera after other updates have run.
    /// </summary>
    void LateUpdate()
    {
        CloseUp.Clear();
        if (ShowingImpact && mainCamera)
        {
            RestoreTrackingLens();
            transform.position = impactPosition;
            mainCamera.transform.SetLocalPositionAndRotation(Vector3.back * 3, Quaternion.identity);
            return;
        }
        if (flightView.HasValue && mainCamera)
        {
            PositionBurnView();
            return;
        }

        if (pair != null)
        {
            if (pair.Position(simulation?.BodyService?.CentralBody, transform, simulation?.Sky?.Sun,
                    simulation?.UIRoot?.FlightViewport()))
            {
                CloseUp.Focus(mainCamera, transform, pair.Center);
                return;
            }
            ClearRendezvousFocus();
        }

        bool usingEarthTarget = inEarthFocus && earthFocusBody != null;
        bool usingPlaceholder = !usingEarthTarget && focusBody == null && focusPlaceholder != null;

        if (mainCamera == null || (!usingEarthTarget && focusBody == null && !usingPlaceholder)) return;

        float cameraDistanceRadius = usingEarthTarget
            ? earthFocusBody.cameraDistanceRadius
            : (usingPlaceholder ? CameraZoomSettingsFactory.PlaceholderCameraRadius : focusBody.cameraDistanceRadius);

        Vector3 focusPosition = usingEarthTarget
            ? earthFocusBody.RenderPosition
            : (usingPlaceholder ? focusPlaceholder.position : focusBody.RenderPosition);

        transform.position = focusPosition;

        if (usingPlaceholder)
        {
            maxCameraDistance = CameraZoomSettingsFactory.PlaceholderMaxCameraDistance;
        }

        minCameraDistance = usingPlaceholder
            ? CameraZoomSettingsFactory.GetPlaceholderMinDistance(focusPlaceholder)
            : CalculateMinCameraDistance(cameraDistanceRadius);

        // The orbit view enlarges spacecraft. Their physical contact radius does
        // not cover the displayed hull, and a saved zoom can predate this limit.
        float hull = !usingEarthTarget && !usingPlaceholder && !isFreeCamMode ? trackedHullRadius : 0f;
        float clearanceRange = hull * 1.1f;
        minCameraDistance = Mathf.Max(minCameraDistance, clearanceRange);
        if (hull > 0) distance = Mathf.Max(distance, clearanceRange);

        float effectiveHeight = CalculateEffectiveHeight(height, distance, closeZoomHeightRatio);
        Vector3 targetLocalPos = new Vector3(0f, effectiveHeight, -distance);
        if (!usingEarthTarget && !usingPlaceholder) KeepTrackedBodyVisible(focusPosition, targetLocalPos);

        var offset = Vector3.Lerp(
            mainCamera.transform.localPosition,
            targetLocalPos,
            Application.isPlaying ? 1 - Mathf.Exp(-13.4f * Time.unscaledDeltaTime) : .2f
        );

        if (hull > 0)
        {
            // A switch from a smaller craft can start the interpolation inside
            // the new model. Use the actual eye position throughout the zoom.
            if (offset.sqrMagnitude < clearanceRange * clearanceRange)
                offset = targetLocalPos.normalized * clearanceRange;
            // Keep the near plane halfway into the available gap until the
            // configured plane fits again, preserving depth precision at range.
            savedNearPlane ??= mainCamera.nearClipPlane;
            float near = Mathf.Min(savedNearPlane.Value, (offset.magnitude - hull) * .5f);
            if (mainCamera.nearClipPlane != near) mainCamera.nearClipPlane = near;
        }
        mainCamera.transform.localPosition = offset;

        if (!usingEarthTarget && !usingPlaceholder && focusBody && !isFreeCamMode)
            CloseUp.Focus(mainCamera, transform, focusBody.RenderPositionDouble);
        if (CloseUp.Active)
            mainCamera.transform.rotation = Quaternion.LookRotation(-transform.TransformVector(mainCamera.transform.localPosition));
        else
            mainCamera.transform.LookAt(focusPosition);
    }

    private void RestoreTrackingLens()
    {
        if (savedNearPlane is not { } near) return;
        if (mainCamera) mainCamera.nearClipPlane = near;
        savedNearPlane = null;
    }

    // A tracking camera can emerge on the far side of Earth after loading
    // or skipping half an orbit. Respect a deliberate drag until the vehicle
    // has moved well away from that viewing angle.
    private Vector3 manualRadial;

    private void KeepTrackedBodyVisible(Vector3 focus, Vector3 localOffset)
    {
        var earth = simulation?.BodyService?.CentralBody;
        if (!earth || earth == focusBody || !cameraPivotTransform || !focusBody) return;
        Vector3 radial = (focus - earth.RenderPosition).normalized;
        if (RotatedThisFrame) manualRadial = radial;
        if (isRightMouseHeld || Vector3.Dot(manualRadial, radial) > .97f) return;
        manualRadial = default;
        var eye = focus + cameraPivotTransform.rotation * localOffset;
        if (!CameraVisibilityPolicy.IsOccludedByCentralBody(eye, focus, earth)) return;

        // A view near the orbit normal keeps the spacecraft onscreen through
        // the next arc. Prefer the hemisphere closest to the incoming view.
        var normal = Vector3.Cross(radial, (focusBody.state.velocity - earth.state.velocity).ToVector3()).normalized;
        if (Vector3.Dot(normal, eye - focus) < 0) normal = -normal;
        Vector3 outward = (.42f * radial + normal).normalized;
        if (outward == Vector3.zero) return;
        float tilt = Mathf.Asin(Mathf.Clamp(outward.y, -1, 1)) * Mathf.Rad2Deg;
        float heading = Mathf.Atan2(-outward.x, -outward.z) * Mathf.Rad2Deg;
        cameraPivotTransform.rotation = Quaternion.Euler(Mathf.Clamp(tilt, -78, 78), heading, 0);
    }

    // The fleet editor holds physics time. Its view is temporary, and the pilot's
    // tracked object, rendezvous target and zoom must survive the inspection.
    private (Pose pivot, Pose camera, float zoom, float near, float far)? flightView;

    internal void FrameProposedBurn(ManeuverNode burn)
    {
        var earth = simulation?.BodyService?.CentralBody;
        if (!earth || !mainCamera || !cameraPivotTransform || burn == null) return;
        Vector3 radial = burn.position - earth.RenderPosition;
        if (radial.sqrMagnitude < 1e-8f) return;
        var position = burn.predictedPostBurnPosition - earth.state.position;
        var velocity = burn.predictedPostBurnVelocity - earth.state.velocity;
        Vector3 normal = Vector3.Cross(position.ToVector3(), velocity.ToVector3()).normalized;
        var sun = simulation.Sky?.Sun;
        if (sun && Vector3.Dot(normal, sun.transform.forward) > 0) normal = -normal;
        // Put the selected ignition on the near side of Earth, even for polar orbits.
        var eye = (normal + radial.normalized * .7f).normalized;
        RestoreTrackingLens();
        var camera = mainCamera.transform;
        flightView ??= (new Pose(cameraPivotTransform.position, cameraPivotTransform.rotation),
            new Pose(camera.localPosition, camera.localRotation), distance, minCameraDistance, maxCameraDistance);
        cameraPivotTransform.SetPositionAndRotation(earth.RenderPosition,
            Quaternion.LookRotation(-eye, Mathf.Abs(eye.y) > .999f ? Vector3.forward : Vector3.up));
        var orbit = OrbitalCalculations.CalculateOrbitalParameters(earth.TotalMassKilograms,
            earth.state.position, burn.predictedPostBurnPosition, velocity);
        float radius = Mathf.Max(earth.radius, radial.magnitude);
        if (orbit.apogeeRadius > 0 && float.IsFinite(orbit.apogeeRadius))
            radius = Mathf.Max(radius, orbit.apogeeRadius);
        distance = FitDistance(radius, 1.75f);
        minCameraDistance = CalculateMinCameraDistance(earth.cameraDistanceRadius);
        maxCameraDistance = Mathf.Max(maxCameraDistance, distance);
        PositionBurnView();
    }

    private void PositionBurnView()
    {
        // Reserve the bottom third of the viewport for the controls.
        float tilt = Mathf.Atan(.31f * Mathf.Tan(mainCamera.fieldOfView * Mathf.Deg2Rad * .5f));
        mainCamera.transform.SetLocalPositionAndRotation(Vector3.back * distance,
            Quaternion.Euler(tilt * Mathf.Rad2Deg, 0, 0));
    }

    internal void EndBurnView()
    {
        if (flightView is not { } saved) return;
        flightView = null;
        (distance, minCameraDistance, maxCameraDistance) = (saved.zoom, saved.near, saved.far);
        if (cameraPivotTransform)
            cameraPivotTransform.SetPositionAndRotation(saved.pivot.position, saved.pivot.rotation);
        if (mainCamera)
            mainCamera.transform.SetLocalPositionAndRotation(saved.camera.position, saved.camera.rotation);
    }

    private float FitDistance(float radius, float margin)
    {
        float verticalHalfFov = mainCamera.fieldOfView * Mathf.Deg2Rad * 0.5f;
        float horizontalHalfFov = Mathf.Atan(Mathf.Tan(verticalHalfFov) * mainCamera.aspect);
        float limitingHalfFov = Mathf.Max(0.01f, Mathf.Min(verticalHalfFov, horizontalHalfFov));
        return radius / Mathf.Sin(limitingHalfFov) * margin;
    }

    // Leave space for the mission strip and orbital readouts above and below Earth.
    public float OrbitViewDistance(float radius) => FitDistance(radius, 2.4f);

    // Aim beside the placement form. Keep the current distance unless we're
    // so close to a satellite that the planet would fill the entire window.
    internal void FramePlacement()
    {
        var earth = simulation?.BodyService?.CentralBody;
        if (!mainCamera || !earth) return;
        var camera = mainCamera.transform;
        Vector3 offset = camera.position - earth.RenderPosition;
        Vector3 outward = offset.sqrMagnitude > 1e-8f ? offset.normalized : -camera.forward;
        float range = Mathf.Max(offset.magnitude, FitDistance(earth.radius, 1.6f));
        float halfWidth = Mathf.Tan(mainCamera.fieldOfView * Mathf.Deg2Rad * .5f) * mainCamera.aspect;
        // Pan sideways in camera space. Yawing instead rolls the view at the
        // poles, and removing that roll in Free Cam moves Earth off screen.
        float heading = Mathf.Atan2(-outward.x, -outward.z) * Mathf.Rad2Deg;
        float elevation = Mathf.Asin(Mathf.Clamp(outward.y, -1, 1)) * Mathf.Rad2Deg;
        var view = Quaternion.Euler(Mathf.Clamp(elevation, -89, 89), heading, 0);
        camera.SetPositionAndRotation(earth.RenderPosition + view * new Vector3(.32f * halfWidth, 0, -1) * range, view);
    }

    internal void FrameOpeningView()
    {
        var earth = simulation.BodyService.CentralBody;
        var body = simulation.CameraTracker.CurrentBody;
        if (!earth || !body || body == earth || !mainCamera || !cameraPivotTransform) return;
        simulation.CameraController.TrackEarth(earth);
        FrameOrbit();
    }

    // Look nearly perpendicular to the orbital plane, biased towards daylight.
    // With two crossing orbits, bisect their normals so neither appears edge-on.
    internal void FrameOrbit(float radius = 0, float margin = 1, NBody other = null)
    {
        var body = simulation.CameraTracker.CurrentBody;
        var earth = earthFocusBody;
        if (!inEarthFocus || !mainCamera || !cameraPivotTransform || !earth || !body || body == earth) return;
        Vector3 Normal(NBody craft) => Vector3.Cross(
            (craft.state.position - earth.state.position).ToVector3(),
            (craft.state.velocity - earth.state.velocity).ToVector3()).normalized;
        var normal = Normal(body);
        if (normal == Vector3.zero) return;
        if (other)
        {
            var second = Normal(other);
            normal = (normal + (Vector3.Dot(normal, second) < 0 ? -second : second)).normalized;
        }
        var sun = simulation.Sky?.Sun ?? SimulationSky.FindSun();
        Vector3 light = sun ? -sun.transform.forward : Vector3.up;
        if (Vector3.Dot(normal, light) < 0) normal = -normal;
        var eye = normal + (radius > 0 ? .3f : .52f) * light;
        if (other)
        {
            // Tilt toward both spacecraft so Earth doesn't hide the far one.
            var midpoint = ((body.state.position + other.state.position) * .5 - earth.state.position).ToVector3();
            eye += midpoint.normalized * .85f;
        }
        eye.Normalize();
        pitch = Mathf.Clamp(Mathf.Asin(eye.y) * Mathf.Rad2Deg, -80, 80);
        yaw = Mathf.Atan2(-eye.x, -eye.z) * Mathf.Rad2Deg;
        ApplyOpeningFrame(radius, margin);
    }

    internal void FrameSurvey()
    {
        var body = simulation.CameraTracker.CurrentBody;
        if (!inEarthFocus || !mainCamera || !cameraPivotTransform || !body || !earthFocusBody) return;
        // All three stations are in the far north. Keep that hemisphere in view.
        var sun = simulation.Sky?.Sun;
        var light = sun ? -sun.transform.forward : Vector3.back;
        pitch = 66;
        yaw = Mathf.Atan2(-light.x, -light.z) * Mathf.Rad2Deg;
        ApplyOpeningFrame((body.state.position - earthFocusBody.state.position).ToVector3().magnitude, 1.52f);
    }

    private void ApplyOpeningFrame(float radius, float margin)
    {
        cameraPivotTransform.rotation = Quaternion.Euler(pitch, yaw, 0);
        // Earth view's initial zoom floor is replaced in the next LateUpdate.
        if (radius > 0) distance = FitDistance(radius, margin);
        else FitSelectedOrbit();
        mainCamera.transform.localPosition = new Vector3(0, CalculateEffectiveHeight(height, distance, closeZoomHeightRatio), -distance);
    }

    internal void FitSelectedOrbit(Rect? viewport = null, OrbitalParameters planned = default)
    {
        var body = simulation.CameraTracker.CurrentBody;
        var earth = simulation.BodyService.CentralBody;
        if (!body || !earth || body == earth || !mainCamera || !cameraPivotTransform || isFreeCamMode) return;

        var r = (body.state.position - earth.state.position).ToVector3();
        var orbit = OrbitalCalculations.CalculateOrbitalParameters(earth.TotalMassKilograms,
            earth.state.position, body.state.position, body.state.velocity - earth.state.velocity);

        // Keep the existing pivot and viewing direction. Satellite view puts the
        // ellipse off centre, so its distance to each frustum plane matters.
        var focus = inEarthFocus ? Vector3.zero : r;
        ClearRendezvousFocus();
        Rect area = viewport ?? new Rect(0, 0, 1, 1);
        float fit = OrbitFitDistance(-focus, earth.radius, area);
        if (orbit.apogeeRadius > 0) Include(orbit);
        else // Open trajectories have no far end. Frame Earth and the spacecraft.
            fit = Mathf.Max(fit, OrbitFitDistance(r - focus, body.cameraDistanceRadius, area));
        if (planned.isValid && planned.apogeeRadius > 0) Include(planned);

        void Include(OrbitalParameters path)
        {
            var center = (path.perigeePosition + path.apogeePosition) * .5f - earth.state.position.ToVector3();
            fit = Mathf.Max(fit, OrbitFitDistance(center - focus, path.semiMajorAxis, area));
        }

        if (!float.IsFinite(fit)) return;
        distance = Mathf.Max(minCameraDistance, fit);
        maxCameraDistance = Mathf.Max(maxCameraDistance, distance);
    }

    private float OrbitFitDistance(Vector3 offset, float radius, Rect area)
    {
        var local = Quaternion.Inverse(cameraPivotTransform.rotation) * offset;
        return 1.16f * CameraCalculations.RangeToFit(mainCamera, local, radius, area);
    }

    public void FaceOrbitPlane(Vector3 normal)
    {
        if (normal == Vector3.zero) return;
        // Keep the current heading for equatorial orbits and respect the drag pitch limit.
        if (normal.y > 0) normal = -normal;
        float tilt = Mathf.Min(80f, Mathf.Asin(Mathf.Clamp01(-normal.y)) * Mathf.Rad2Deg);
        float heading = tilt >= 80f ? cameraPivotTransform.eulerAngles.y :
            Mathf.Atan2(normal.x, normal.z) * Mathf.Rad2Deg;
        cameraPivotTransform.rotation = Quaternion.Euler(tilt, heading, 0);
    }

    /// <summary>
    /// Applies a body focus chosen by CameraController.
    /// </summary>
    public void ApplyBodyFocus(NBody body, float? defaultDistanceOverride = null)
    {
        ClearRendezvousFocus();
        focusBody = body;
        manualRadial = default;
        focusPlaceholder = null;
        inEarthFocus = false;
        earthFocusBody = null;

        if (focusBody == null)
            return;

        // Measure only on selection. A pivot-centred sphere keeps zoom stable
        // as long panels rotate toward or away from the lens.
        var hull = SatelliteModel.Measure(body);
        var scale = body.transform.lossyScale;
        trackedHullRadius = hull.size == Vector3.zero ? 0f : SatelliteModel.Radius(hull) *
            Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
        ApplyZoomSettings(CameraZoomSettingsFactory.ForBody(focusBody, defaultDistanceOverride));
        ApplyFocusPosition(focusBody);
    }

    /// <summary>
    /// Applies an Earth focus chosen by CameraController.
    /// </summary>
    public void ApplyEarthFocus(NBody earth, float? defaultDistanceOverride = null)
    {
        ClearRendezvousFocus();
        inEarthFocus = true;
        earthFocusBody = earth;
        focusPlaceholder = null;

        if (earth == null)
            return;

        ApplyZoomSettings(CameraZoomSettingsFactory.ForEarth(earth, defaultDistanceOverride));
        ApplyFocusPosition(earth);
    }

    public void ClearEarthFocus()
    {
        inEarthFocus = false;
        earthFocusBody = null;
    }

    /// <summary>
    /// Applies a placeholder focus chosen by CameraController.
    /// </summary>
    public void ApplyPlaceholderFocus(Transform placeholder)
    {
        ClearRendezvousFocus();
        focusBody = null;
        focusPlaceholder = placeholder;
        inEarthFocus = false;
        earthFocusBody = null;

        if (placeholder != null)
        {
            ApplyZoomSettings(CameraZoomSettingsFactory.ForPlaceholder(placeholder));
        }
        else
        {
            Debug.Log("[CAMERA MOVEMENT]: ApplyPlaceholderFocus called with null. No placeholder assigned.");
        }
    }

    public void ClearFocus()
    {
        ClearRendezvousFocus();
        focusBody = null;
        focusPlaceholder = null;
        earthFocusBody = null;
        inEarthFocus = false;
    }

    public void SetFreeCamMode(bool enabled)
    {
        if (enabled) ClearRendezvousFocus();
        isFreeCamMode = enabled;
    }

    /// <summary>
    /// Orients the camera to look from the tracked target toward the central body, with a pitch adjustment.
    /// </summary>
    /// <param name="centralBodyPos">World position of the central body.</param>
    /// <param name="targetPosition">World position of the tracked target.</param>
    public void PointCameraTowardCentralBody(Vector3 centralBodyPos, Vector3 targetPosition)
    {
        // Tracking the central body itself has no inward viewing direction.
        // Keep the current camera orientation until normal focus positioning runs.
        if ((targetPosition - centralBodyPos).sqrMagnitude < 1e-8f)
            return;

        Vector3 directionToTarget = (targetPosition - cameraPivotTransform.position).normalized;
        cameraTransform.position = targetPosition - directionToTarget;

        Vector3 forwardDirection = -(targetPosition - centralBodyPos).normalized;
        Quaternion targetRotation = Quaternion.LookRotation(forwardDirection, Vector3.up);

        float pitchAngle = 10f;
        Quaternion pitchAdjustment = Quaternion.Euler(pitchAngle, 0f, 0f);

        cameraPivotTransform.rotation = targetRotation * pitchAdjustment;
    }

    /// <summary>
    /// Handles mouse-wheel zoom with bounds based on the current target size.
    /// </summary>
    void HandleZoom()
    {
        float scroll = Input.GetAxis("Mouse ScrollWheel");
        if (Mathf.Abs(scroll) <= 0.01f || NodeDragHandle.ConsumedWheel ||
            UIHelpers.PointerOverUI(Input.mousePosition)) return;
        if (pair != null && !flightView.HasValue)
        {
            ZoomedThisFrame = pair.Zoom(scroll);
            return;
        }

        NBody zoomBody = inEarthFocus ? earthFocusBody : focusBody;
        float sizeMultiplier = Mathf.Clamp(zoomBody != null ? zoomBody.cameraDistanceRadius / 20f : 0.4f, 1f, 15f);
        float distanceFactor = Mathf.Clamp(distance * sizeMultiplier * 0.1f, 0.5f, 100f);
        float zoomSpeed = baseZoomSpeed * distanceFactor * 3f;

        // No Time.deltaTime so zoom works at timeScale = 0
        float next = Mathf.Clamp(distance - scroll * zoomSpeed, minCameraDistance, maxCameraDistance);
        ZoomedThisFrame = next != distance;
        distance = next;
    }

    /// <summary>
    /// Returns true if the pointer is over an open TMP dropdown list (prevents zoom).
    /// </summary>
    public bool IsPointerOverDropdown() => UIHelpers.IsPointerOverTMPDropdown();

    /// <summary>
    /// Calculates the minimum camera distance based on target radius and mode.
    /// </summary>
    private float CalculateMinCameraDistance(float radius)
    {
        return CameraZoomSettingsFactory.CalculateRuntimeMinDistance(radius, inEarthFocus);
    }

    private void ApplyZoomSettings(CameraZoomSettings settings)
    {
        minCameraDistance = settings.MinDistance;
        maxCameraDistance = settings.MaxDistance;
        distance = settings.DefaultDistance;
        if (settings.Height.HasValue)
            height = settings.Height.Value;
    }

    public static float CalculateEffectiveHeight(float configuredHeight, float currentDistance, float heightRatio)
    {
        float maxHeight = Mathf.Max(0f, currentDistance) * Mathf.Max(0f, heightRatio);
        return Mathf.Min(configuredHeight, maxHeight);
    }

    private void ApplyFocusPosition(NBody body)
    {
        if (body == null) return;
        transform.position = body.RenderPosition;

        if (float.IsNaN(transform.position.x) || float.IsNaN(transform.position.y) || float.IsNaN(transform.position.z))
        {
            Debug.LogError($"[CAMERA MOVEMENT]: Camera transform is NaN after applying focus {body.name}");
        }
    }

}
