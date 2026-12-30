using TMPro;
/// <summary>
/// Controls placement mode and panel visibility. Field contents, feedback text,
/// and input locking live in PlacementFieldsUI; object spawning lives in
/// ObjectPlacementManager.
/// </summary>
public class PlacementUIController
{
    private readonly UIReferences.Placement refs;
    private readonly ObjectPlacementManager objectPlacementManager;

    // Matches the option order on the placement dropdown in OrbitSimulation.
    private enum PlacementMode { Cartesian, TLE, Kepler, Constellation }

    private PlacementMode Mode => refs.placementModeDropdown
        ? (PlacementMode)refs.placementModeDropdown.value : PlacementMode.Cartesian;
    internal bool IsCartesian => Mode == PlacementMode.Cartesian;
    internal bool IsConstellation => Mode == PlacementMode.Constellation;
    private readonly TMP_Text randomLabel;
    private bool wasFree;

    public PlacementUIController(UIReferences.Placement refs, ObjectPlacementManager objectPlacementManager)
    {
        this.refs = refs;
        this.objectPlacementManager = objectPlacementManager;
        if (refs.randomSatelliteButton)
            randomLabel = refs.randomSatelliteButton.GetComponentInChildren<TMP_Text>(true);
    }

    public void Apply(UIRoot.Visibility view)
    {
        bool showPlacementControls = view.Placement && !view.Manual;
        var mode = Mode;
        UIHelpers.SetActive(refs.placementSelectPanel, showPlacementControls);
        UIHelpers.SetActive(refs.randomPlacementPanel, showPlacementControls);
        UIHelpers.SetActive(refs.placeTLEPanel, showPlacementControls && mode == PlacementMode.TLE);
        UIHelpers.SetActive(refs.objectPlacementPanel, showPlacementControls && mode == PlacementMode.Cartesian);
        UIHelpers.SetActive(refs.placeKeplerPanel, showPlacementControls && mode == PlacementMode.Kepler);
        UIHelpers.SetActive(refs.placeConstellationPanel, showPlacementControls && mode == PlacementMode.Constellation);
        // Keep validation attached to its form when the mode or camera changes.
        if (showPlacementControls && refs.feedbackPanel && mode != PlacementMode.Constellation)
        {
            var form = mode == PlacementMode.Kepler ? refs.placeKeplerPanel :
                mode == PlacementMode.TLE ? refs.placeTLEPanel : refs.objectPlacementPanel;
            if (form && refs.feedbackPanel.parent != form.transform)
                refs.feedbackPanel.SetParent(form.transform, false);
        }
        if (showPlacementControls && randomLabel)
            randomLabel.text = IsConstellation ? "Place Random Constellation" : "Place Random Satellite";

        // The velocity preview hides the Cartesian form and keeps its draft until Free Cam ends.
        if (wasFree && !view.Free) objectPlacementManager?.ClearAllFields();
        wasFree = view.Free;
    }
}
