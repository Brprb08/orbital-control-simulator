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
    private GameObject dropdownList;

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
            if (Input.GetMouseButtonDown(1))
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

    private float FitDistance(float radius, float margin)
    {
        float verticalHalfFov = mainCamera.fieldOfView * Mathf.Deg2Rad * 0.5f;
        float horizontalHalfFov = Mathf.Atan(Mathf.Tan(verticalHalfFov) * mainCamera.aspect);
        float limitingHalfFov = Mathf.Max(0.01f, Mathf.Min(verticalHalfFov, horizontalHalfFov));
        return radius / Mathf.Sin(limitingHalfFov) * margin;
    }

    // Leave space for the mission strip and orbital readouts above and below Earth.
    public float OrbitViewDistance(float radius) => FitDistance(radius, 2.4f);

    // The opening shot deliberately faces the sunlit side of the orbital plane.
    // Only the main menu should choose a camera and orientation for the player.
    internal void FrameOpeningView()
    {
        var body = simulation.CameraTracker.CurrentBody;
        var earth = simulation.BodyService.CentralBody;
        if (!body || !earth || body == earth || !mainCamera || !cameraPivotTransform) return;
        var r = (body.state.position - earth.state.position).ToVector3();
        var v = (body.state.velocity - earth.state.velocity).ToVector3();
        var normal = Vector3.Cross(r, v).normalized;
        if (normal == Vector3.zero) return;

        simulation.CameraController.TrackEarth(earth);
        if (!inEarthFocus) return;
        var sun = simulation.Sky?.Sun;
        Vector3 sunlight = sun ? -sun.transform.forward : Vector3.up;
        if (Vector3.Dot(normal, sunlight) < 0) normal = -normal;
        var eye = (normal + .52f * sunlight).normalized;
        pitch = Mathf.Clamp(Mathf.Asin(eye.y) * Mathf.Rad2Deg, -80, 80);
        yaw = Mathf.Atan2(-eye.x, -eye.z) * Mathf.Rad2Deg;
        cameraPivotTransform.rotation = Quaternion.Euler(pitch, yaw, 0);
        FitSelectedOrbit();
        mainCamera.transform.localPosition = new Vector3(0, CalculateEffectiveHeight(height, distance, closeZoomHeightRatio), -distance);
    }

    internal void FitSelectedOrbit()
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
        float fit = OrbitFitDistance(-focus, earth.radius);
        if (orbit.apogeeRadius > 0)
        {
            var center = (orbit.perigeePosition + orbit.apogeePosition) * .5f;
            fit = Mathf.Max(fit, OrbitFitDistance(center - focus, orbit.semiMajorAxis));
        }
        else // Open trajectories have no far end. Frame Earth and the spacecraft.
            fit = Mathf.Max(fit, OrbitFitDistance(r - focus, body.cameraDistanceRadius));

        if (!float.IsFinite(fit)) return;
        distance = Mathf.Max(minCameraDistance, fit);
        maxCameraDistance = Mathf.Max(maxCameraDistance, distance);
    }

    private float OrbitFitDistance(Vector3 offset, float radius)
    {
        Vector3 local = Quaternion.Inverse(cameraPivotTransform.rotation) * offset;
        float vertical = mainCamera.fieldOfView * Mathf.Deg2Rad * .5f;
        float horizontal = Mathf.Atan(Mathf.Tan(vertical) * mainCamera.aspect);
        float ToPlane(float angle, float side) =>
            (radius + Mathf.Abs(side) * Mathf.Cos(angle)) / Mathf.Sin(angle);
        return 1.16f * (Mathf.Max(ToPlane(horizontal, local.x), ToPlane(vertical, local.y)) - local.z);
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
            UIHelpers.IsPointerOverTMPDropdown()) return;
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
    public bool IsPointerOverDropdown()
    {
        if (dropdownList == null)
        {
            dropdownList = GameObject.Find("Dropdown List");
        }
        else if (!dropdownList.activeInHierarchy)
        {
            dropdownList = null;
        }

        if (dropdownList == null) return false;

        RectTransform rect = dropdownList.GetComponent<RectTransform>();
        return RectTransformUtility.RectangleContainsScreenPoint(rect, Input.mousePosition, null);
    }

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
