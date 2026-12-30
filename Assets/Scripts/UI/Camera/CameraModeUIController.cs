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
    }

    public void Apply(ICameraTracker tracker, UIRoot.Visibility view, ConstellationRegistry registry)
    {
        bool earthButton = !view.Free || view.Manual;
        SetActive(refs.navigation.constellationNavigationPanel, view.Flight &&
            CameraVisibilityPolicy.TryGetSelectedConstellation(tracker, registry, out _, out _));
        SetText(refs.navigation.earthCamButtonText, tracker.IsEarthView ? "Satellite Cam" : "Earth Cam");

        SetActive(refs.trajectory.objectInfoPanel, !view.Free);
        SetActive(refs.trajectory.apogeePerigeePanel, !view.Free);
        SetActive(refs.timeControls.timeControlsPanel, true);
        SetActive(refs.trajectory.toggleOptionsPanel, !view.Free);
        SetActive(refs.placement.feedbackText?.gameObject, view.Free);
        if (view.Free && !view.Manual)
            SetActive(refs.trajectory.removePreManeuverLineButton?.gameObject, false);

        // Earth Cam shares a parent with the satellite picker but remains usable in rendezvous.
        SetActive(refs.navigation.dropdown, earthButton);
        SetContainerChromeVisible(refs.navigation.dropdown, !view.Manual);
        if (refs.navigation.earthView)
            ((RectTransform)refs.navigation.earthView.transform).anchoredPosition =
                view.Manual ? earthButtonPosition + Vector2.up * 110f : earthButtonPosition;
        SetActive(refs.navigation.earthView?.gameObject, earthButton);
        SetActive(refs.navigation.trackedSatellites?.gameObject, view.Flight);
        SetActive(refs.navigation.removeSatellite?.gameObject, view.Flight);
        if (!view.Flight) SetActive(refs.navigation.confirmRemoveSatPanel, false);

    }

    public void HandleTrackedBodyChanged(ICameraTracker tracker)
    {
        SetActive(refs.navigation.confirmRemoveSatPanel, false);
        if (!tracker.switchedToPrevTrackedSat)
            SetActive(refs.trajectory.removePreManeuverLineButton?.gameObject, false);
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
