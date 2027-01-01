using UnityEngine;

/// <summary>
/// Provides UI button event hooks that control camera modes by proxy.
/// Bridges Unity UI buttons to the camera tracking system, enabling switching
/// between Earth, Free, and Tracking camera modes without direct scene references.
/// </summary>
public class CameraButtonProxy : MonoBehaviour
{
    private CameraController controller;
    private UIRoot ui;
    private ConstellationNavigationController constellationNavigation;

    public void Initialize(CameraController controller, UIRoot ui, ConstellationNavigationController navigation)
    {
        this.controller = controller;
        this.ui = ui;
        constellationNavigation = navigation;
    }

    /// <summary>
    /// Switches the camera to Earth-centered mode.
    /// </summary>
    public void EarthCam() => SwitchEarthView(null);

    /// <summary>
    /// Switches to Earth-centered mode with a custom starting distance.
    /// </summary>
    public void EarthCam(float defaultDistanceOverride) => SwitchEarthView(defaultDistanceOverride);

    private void SwitchEarthView(float? defaultDistanceOverride)
    {
        controller.SwitchToEarthCam(defaultDistanceOverride);

        // Placeholder Earth view keeps CameraMode.Free and emits no mode change.
        if (controller.Mode == CameraMode.Free) ui?.RefreshAllUi();
    }

    /// <summary>
    /// Switches the camera to free-fly mode.
    /// </summary>
    public void FreeCam()
    {
        controller.BreakToFreeCam();
    }

    /// <summary>Tracks the next surviving member of the current constellation plane.</summary>
    public void TrackNextSatellite() => constellationNavigation?.TrackNextSatellite();

    /// <summary>Tracks the previous surviving member of the current constellation plane.</summary>
    public void TrackPreviousSatellite() => constellationNavigation?.TrackPreviousSatellite();

    /// <summary>Returns the camera to tracking its current target body.</summary>
    public void ReturnToTracking()
    {
        controller.ReturnToTracking();
    }
}

