using UnityEngine;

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

    [Header("Camera Distance + Zoom")]
    public float distance = 100f;
    public float height = 30f;
    public float baseZoomSpeed = 40f;
    public float maxCameraDistance = 50000f;
    [SerializeField, Min(0f)] private float closeZoomHeightRatio = 0.25f;
    private float minCameraDistance = 0.1f;

    [Header("Camera State")]
    [SerializeField] private bool inEarthFocus = false;
    [SerializeField] private bool isFreeCamMode = false;
    private Camera mainCamera;
    private NBody rendezvousTarget;
    private float distanceBeforeRendezvous;
    public bool IsRendezvousView => rendezvousTarget != null;

    // A visual focus only: focusBody and CameraController.CurrentBody stay controlled.
    public bool FrameRendezvousTarget(NBody controlled, NBody target)
    {
        if (mainCamera == null || isFreeCamMode || inEarthFocus || focusBody != controlled ||
            controlled == null || target == null || target == controlled) return false;
        if (!IsRendezvousView) distanceBeforeRendezvous = distance;
        rendezvousTarget = target;
        return true;
    }

    public void ClearRendezvousFocus()
    {
        if (!ReferenceEquals(rendezvousTarget, null)) distance = distanceBeforeRendezvous;
        rendezvousTarget = null;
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
        simulation = ctx;
        mainCamera = GetComponentInChildren<Camera>();
    }

    // Tutorial checks run in LateUpdate, after the camera accepts or rejects input.
    internal bool RotatedThisFrame { get; private set; }
    internal bool ZoomedThisFrame { get; private set; }

    private void OnDisable() => isRightMouseHeld = false;

    void Update()
    {
        RotatedThisFrame = ZoomedThisFrame = false;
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
                yaw += x * sensitivity * 0.01f;
                pitch -= y * sensitivity * 0.01f;
                pitch = Mathf.Clamp(pitch, -80f, 80f);

                Quaternion targetRotation = Quaternion.Euler(pitch, yaw, 0f);
                cameraPivotTransform.rotation = targetRotation;
            }

            HandleZoom();
        }
    }

    /// <summary>
    /// Positions the camera after other updates have run.
    /// </summary>
    void LateUpdate()
    {
        if (flightView.HasValue && mainCamera)
        {
            PositionBurnView();
            return;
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

        if (!ReferenceEquals(rendezvousTarget, null))
        {
            if (rendezvousTarget == null || !rendezvousTarget.isActiveAndEnabled || usingEarthTarget || usingPlaceholder)
                ClearRendezvousFocus();
            else
            {
                Vector3 targetPosition = rendezvousTarget.RenderPosition;
                float radius = Vector3.Distance(focusPosition, targetPosition) * 0.5f +
                    Mathf.Max(focusBody.cameraDistanceRadius, rendezvousTarget.cameraDistanceRadius);
                focusPosition = (focusPosition + targetPosition) * 0.5f;
                float fitDistance = FitDistance(radius, 1.15f);
                distance = Mathf.Max(distance, fitDistance, radius + mainCamera.nearClipPlane);
            }
        }

        transform.position = focusPosition;

        if (usingPlaceholder)
        {
            maxCameraDistance = CameraZoomSettingsFactory.PlaceholderMaxCameraDistance;
        }

        minCameraDistance = usingPlaceholder
            ? CameraZoomSettingsFactory.GetPlaceholderMinDistance(focusPlaceholder)
            : CalculateMinCameraDistance(cameraDistanceRadius);

        float effectiveHeight = CalculateEffectiveHeight(height, distance, closeZoomHeightRatio);
        Vector3 targetLocalPos = new Vector3(0f, effectiveHeight, -distance);

        mainCamera.transform.localPosition = Vector3.Lerp(
            mainCamera.transform.localPosition,
            targetLocalPos,
            0.2f
        );

        mainCamera.transform.LookAt(focusPosition);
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
        if (rendezvousTarget)
            focus = (focus + (rendezvousTarget.state.position - earth.state.position).ToVector3()) * .5f;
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
        Vector3 local = Quaternion.Inverse(cameraPivotTransform.rotation) * offset;
        float vertical = Mathf.Tan(mainCamera.fieldOfView * Mathf.Deg2Rad * .5f);
        float horizontal = vertical * mainCamera.aspect;
        // Each edge defines a different frustum plane when panels cover one side.
        float ToPlane(float slope, float side)
        {
            slope = Mathf.Max(.01f, slope);
            return (radius * Mathf.Sqrt(1 + slope * slope) + side) / slope;
        }
        float width = Mathf.Max(ToPlane(horizontal * (1 - 2 * area.xMin), -local.x),
            ToPlane(horizontal * (2 * area.xMax - 1), local.x));
        float height = Mathf.Max(ToPlane(vertical * (1 - 2 * area.yMin), -local.y),
            ToPlane(vertical * (2 * area.yMax - 1), local.y));
        return 1.16f * (Mathf.Max(width, height) - local.z);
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
        focusPlaceholder = null;
        inEarthFocus = false;
        earthFocusBody = null;

        if (focusBody == null)
            return;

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
        ZoomedThisFrame = true;

        NBody zoomBody = inEarthFocus ? earthFocusBody : focusBody;
        float sizeMultiplier = Mathf.Clamp(zoomBody != null ? zoomBody.cameraDistanceRadius / 20f : 0.4f, 1f, 15f);
        float distanceFactor = Mathf.Clamp(distance * sizeMultiplier * 0.1f, 0.5f, 100f);
        float zoomSpeed = baseZoomSpeed * distanceFactor * 3f;

        // No Time.deltaTime so zoom works at timeScale = 0
        distance = Mathf.Clamp(distance - scroll * zoomSpeed, minCameraDistance, maxCameraDistance);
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
