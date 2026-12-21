using UnityEngine;
using UnityEngine.UI;
using static UIHelpers;

public class CameraModeUIController
{
    private readonly UIReferences refs;

    private readonly Vector2 earthButtonPosition;

    public CameraModeUIController(UIReferences refs)
    {
        this.refs = refs;
        if (refs.navigation.earthView)
            earthButtonPosition = ((RectTransform)refs.navigation.earthView.transform).anchoredPosition;
        SetButtonColor(refs.navigation.freeCamButton);
        SetButtonColor(refs.navigation.trackCamButton);
    }

    public void Apply(ICameraTracker tracker, UIRoot.Visibility view, ConstellationRegistry registry)
    {
        bool earthButton = view.Gameplay && (!view.Free || view.Manual);
        SetActive(refs.navigation.constellationNavigationPanel, view.Flight &&
            CameraVisibilityPolicy.TryGetSelectedConstellation(tracker, registry, out _, out _));
        SetText(refs.navigation.earthCamButtonText, tracker.IsEarthView ? "Satellite Cam" : "Earth Cam");
        SetText(refs.tutorial.instructionText, view.Free ? BuildFreeCamInstructions() : BuildTrackCamInstructions());

        SetActive(refs.trajectory.objectInfoPanel, !view.Free);
        SetActive(refs.trajectory.apogeePerigeePanel, !view.Free);
        SetActive(refs.timeControls.timeControlsPanel, true);
        SetActive(refs.trajectory.toggleOptionsPanel, view.Gameplay && !view.Free);
        SetActive(refs.placement.feedbackText?.gameObject, view.Free);
        if (view.Free && !view.Manual)
            SetActive(refs.trajectory.removePreManeuverLineButton?.gameObject, false);

        // Earth Cam shares a parent with the satellite picker but remains usable in rendezvous.
        SetActive(refs.navigation.dropdown, earthButton);
        SetContainerChromeVisible(refs.navigation.dropdown, !view.Manual);
        if (refs.navigation.earthView)
            ((RectTransform)refs.navigation.earthView.transform).anchoredPosition =
                view.Manual ? earthButtonPosition + Vector2.up * 250f : earthButtonPosition;
        SetActive(refs.navigation.earthView?.gameObject, earthButton);
        SetActive(refs.navigation.trackedSatellites?.gameObject, view.Flight);
        SetActive(refs.navigation.removeSatellite?.gameObject, view.Flight);
        if (!view.Flight) SetActive(refs.navigation.confirmRemoveSatPanel, false);

        SetActive(refs.navigation.cameraControls, view.Navigation);
        SetActive(refs.navigation.freeCamButton?.gameObject, view.Navigation);
        SetActive(refs.navigation.trackCamButton?.gameObject, view.Navigation);
    }

    public void HandleTrackedBodyChanged(ICameraTracker tracker)
    {
        SetActive(refs.navigation.confirmRemoveSatPanel, false);
        if (!tracker.switchedToPrevTrackedSat)
            SetActive(refs.trajectory.removePreManeuverLineButton?.gameObject, false);
    }

    private string BuildFreeCamInstructions() =>
        "<b>Free Cam Mode Activated!</b>\n\n" +
        "You can freely move to explore or place satellites.\n\n" +
        "\u00A0\u00A0\u00A0\u00A0<b>──────── CONTROLS ────────</b>\n" +
        "- WASD: Move around.\n" +
        "- Right Mouse Button: Rotate the camera.\n" +
        "- Esc Key: Closes the game.\n\n" +
        "\u00A0\u00A0\u00A0\u00A0<b>──────── PLACING A SATELLITE ────────</b>\n" +
        "- Naming is optional (defaults to 'Satellite (n)').\n" +
        "- Set Mass (500 - 1,000,000 kg).\n" +
        "- Set Radius in meters (2-300).\n" +
        "  * Format: 5,20,3\n" +
        "  * No parentheses, negatives, or non-numeric characters.\n" +
        "- Click 'Place Satellite' to spawn.";

    private string BuildTrackCamInstructions() =>
        "<b>Track Cam Mode Activated!</b>\n\n" +
        "\u00A0\u00A0\u00A0\u00A0<b>──────── CONTROLS ────────</b>\n" +
        "- Dropdown Menu: Select the tracked object.\n" +
        "- Esc Key: Closes the game.\n" +
        "- Right Mouse Button: Rotate the camera.\n" +
        "- Mousewheel: Zoom in/out.\n" +
        "- Time Scaler: Adjust time speed (Reset: 'R').\n" +
        "- Earth Cam Button: Toggle 'Earth Cam' or 'Satellite Cam'.\n" +
        "     * Earth Cam: Centers the view on Earth.\n" +
        "     * Satellite Cam: Centers the view on the selected satellite.\n\n" +
        "\u00A0\u00A0\u00A0\u00A0<b>──────── THRUST ────────</b>\n" +
        "- Prograde / Retrograde: Speed up or slow down in orbit.\n" +
        "- Left / Right: Adjust lateral movement (changes inclination).\n" +
        "- Radial In / Radial Out: Thrust toward or away from the planet you're orbiting.\n\n" +
        "\u00A0\u00A0\u00A0\u00A0<b>──────── MANEUVER NODES ──────────</b>\n" +
        "- Select a burn type from the dropdown.\n" +
        "- Click 'Setup' to create a node.\n" +
        "- Use the slider to adjust burn timing.\n" +
        "- Click 'Place' to finalize the maneuver.\n\n" +
        "Switch to Free Cam to explore or place satellites.";

    private static void SetButtonColor(Button button)
    {
        if (button == null) return;

        ColorBlock colors = button.colors;
        ColorUtility.TryParseHtmlString("#008CDB", out var newColor);
        colors.normalColor = newColor;
        button.colors = colors;
    }

    private void SetContainerChromeVisible(GameObject go, bool visible)
    {
        if (go == null)
            return;

        var graphic = go.GetComponent<Graphic>();
        if (graphic != null)
            graphic.enabled = visible;
    }
}
