using TMPro;
using UnityEngine;

/// <summary>
/// Updates tracked-body readouts from camera tracking state.
/// </summary>
public class CameraInfoUIController : MonoBehaviour
{
    [SerializeField] private TextMeshProUGUI velocityText;
    [SerializeField] private TextMeshProUGUI altitudeText;
    [SerializeField] private TextMeshProUGUI trackingObjectNameText;

    private ICameraTracker cameraTracker;
    private NBody displayedBody;
    private double nextRefresh;
    private bool wasPaused;

    public void Initialize(SimContext ctx)
    {
        cameraTracker = ctx?.CameraTracker;
        Refresh();
    }

    internal TMP_Text Speed => velocityText;
    internal TMP_Text Height => altitudeText;

    public void SetTextReferences(
        TextMeshProUGUI velocity,
        TextMeshProUGUI altitude,
        TextMeshProUGUI trackingObjectName)
    {
        velocityText = velocity;
        altitudeText = altitude;
        trackingObjectNameText = trackingObjectName;
        displayedBody = null;
    }

    private void LateUpdate()
    {
        Refresh();
    }

    internal void Refresh(bool immediate = false)
    {
        NBody body = cameraTracker?.CurrentBody;
        if (body == null)
        {
            displayedBody = null;
            return;
        }

        // Sample at 10 Hz in real time. Target and pause changes need an immediate reading.
        bool paused = Time.timeScale == 0f;
        double now = Time.unscaledTimeAsDouble;
        if (!immediate && body == displayedBody && paused == wasPaused && now < nextRefresh)
            return;

        displayedBody = body;
        wasPaused = paused;
        nextRefresh = now + 0.1;

        if (velocityText != null)
            velocityText.text = $"Velocity:<pos=49%><color=#F1F8FF>{body.velocity.magnitude * SimulationUnits.MetersPerUnit:F2} m/s</color>";
        if (altitudeText != null)
            altitudeText.text = $"Altitude: <size=75%>WGS84</size><pos=49%><color=#F1F8FF>{(float)body.altitude * SimulationUnits.KilometersPerUnit:F3} km</color>";
        if (trackingObjectNameText != null)
        {
            trackingObjectNameText.richText = false;
            trackingObjectNameText.text = body.name;
        }
    }
}
