using UnityEngine;

/// <summary>
/// Simple free-fly camera used when not tracking a target. Supports WASD + Space/Ctrl movement
/// and right-mouse drag look. Runs with unscaled time to work while paused.
/// </summary>
public class FreeCamera : MonoBehaviour
{
    [Header("Movement Settings")]
    public float movementSpeed = 3000f;
    public float rotationSensitivity = 120f;

    [Header("Free Camera State")]
    private bool isFreeMode = false;
    private bool rotating;
    internal bool MovedHorizontally { get; private set; }
    internal bool RotatedThisFrame { get; private set; }

    [Header("Camera Rotation")]
    private float yaw = 0f;
    private float pitch = 0f;

    private SimContext ctx;

    /// <summary>Injects references from the simulation context.</summary>
    public void Initialize(SimContext ctx)
    {
        this.ctx = ctx;
    }

    private void OnDisable()
    {
        rotating = MovedHorizontally = RotatedThisFrame = false;
    }

    void Update()
    {
        MovedHorizontally = RotatedThisFrame = false;
        if (!isFreeMode || UIHelpers.EditingField || ctx?.UIRoot?.FlightViewCovered == true)
        {
            rotating = false;
            return;
        }

        HandleMovement();
        HandleRotation();
    }

    /// <summary>Processes WASD/Space/Ctrl movement in local space using unscaled time.</summary>
    private void HandleMovement()
    {
        Vector3 move = Vector3.zero;

        if (Input.GetKey(KeyCode.W)) move += Vector3.forward;
        if (Input.GetKey(KeyCode.S)) move += Vector3.back;
        if (Input.GetKey(KeyCode.A)) move += Vector3.left;
        if (Input.GetKey(KeyCode.D)) move += Vector3.right;
        if (Input.GetKey(KeyCode.Space)) move += Vector3.up;
        if (Input.GetKey(KeyCode.LeftControl)) move += Vector3.down;

        if (move != Vector3.zero)
        {
            move.Normalize();
            Vector3 displacement = move * movementSpeed * Time.unscaledDeltaTime;
            MovedHorizontally = displacement.x != 0 || displacement.z != 0;
            transform.Translate(displacement, Space.Self);
        }
    }

    /// <summary>Applies right-mouse drag look with clamped pitch.</summary>
    private void HandleRotation()
    {
        if (Input.GetMouseButtonDown(1)) rotating = !UIHelpers.PointerOverUI(Input.mousePosition);
        if (!Input.GetMouseButton(1)) rotating = false;
        if (rotating)
        {
            // Mouse axes already report displacement. Preserve the old sensitivity at 60 FPS.
            float degreesPerUnit = rotationSensitivity / 60f;
            float beforeYaw = yaw, beforePitch = pitch;
            yaw += Input.GetAxis("Mouse X") * degreesPerUnit;
            pitch -= Input.GetAxis("Mouse Y") * degreesPerUnit;

            pitch = Mathf.Clamp(pitch, -89f, 89f);
            RotatedThisFrame = pitch != beforePitch || yaw != beforeYaw;
            transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
        }
    }

    /// <summary>
    /// Enables or disables free-camera mode. When enabling, seeds yaw/pitch from current rotation.
    /// </summary>
    public void TogglePlacementMode(bool enable)
    {
        rotating = MovedHorizontally = RotatedThisFrame = false;
        isFreeMode = enable;

        if (isFreeMode)
        {
            Vector3 currentEuler = transform.rotation.eulerAngles;
            yaw = currentEuler.y;
            pitch = Mathf.Clamp(Mathf.DeltaAngle(0f, currentEuler.x), -89f, 89f);
            transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
        }
    }
}
