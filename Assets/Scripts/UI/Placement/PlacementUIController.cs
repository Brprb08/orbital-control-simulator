using TMPro;
using UnityEngine;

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
        ShowPlacePanels(view.Placement, view.Manual);
        UIHelpers.SetActive(refs.placementSelectPanel, showPlacementControls);
        UIHelpers.SetActive(refs.randomPlacementPanel, showPlacementControls);
        // A pause only hides panels. Keep unfinished input intact for resume.
        if (!view.Gameplay) return;

        UIHelpers.SetInteractable(refs.placementModeDropdown, showPlacementControls);
        UIHelpers.SetInteractable(refs.randomSatelliteButton, showPlacementControls);
        if (showPlacementControls && randomLabel)
            randomLabel.text = IsConstellation ? "Place Random Constellation" : "Place Random Satellite";

        if (!view.Free && !wasFree) return;
        SetManualInputState(showPlacementControls);
        SetManualObjectControlsVisible(showPlacementControls && Mode == PlacementMode.Cartesian);

        if (wasFree && !view.Free) objectPlacementManager?.ClearAllFields();
        wasFree = view.Free;
    }

    private void SetManualInputState(bool show)
    {
        bool manual = Mode == PlacementMode.Cartesian;

        if (show)
        {
            UIHelpers.SetInteractable(refs.nameInputField, manual);
            UIHelpers.SetInteractable(refs.positionInputField, manual);
            UIHelpers.SetInteractable(refs.massInputField, manual);
            UIHelpers.SetInteractable(refs.fuelMassInputField, manual);
            UIHelpers.SetInteractable(refs.radiusInputField, manual);
            UIHelpers.SetInteractable(refs.placeObjectButton, manual);
        }
        else
        {
            ClearAndDisableManualInputs();
        }
    }

    private void ShowPlacePanels(bool show, bool showManualVelocityUi)
    {
        var mode = showManualVelocityUi ? PlacementMode.Cartesian : Mode;
        UIHelpers.SetActive(refs.placeTLEPanel, show && mode == PlacementMode.TLE);
        UIHelpers.SetActive(refs.objectPlacementPanel, show && mode == PlacementMode.Cartesian);
        UIHelpers.SetActive(refs.placeKeplerPanel, show && mode == PlacementMode.Kepler);
        UIHelpers.SetActive(refs.placeConstellationPanel, show && mode == PlacementMode.Constellation);
    }

    private void SetManualObjectControlsVisible(bool visible)
    {
        SetInputVisible(refs.nameInputField, visible);
        SetInputVisible(refs.positionInputField, visible);
        SetInputVisible(refs.massInputField, visible);
        SetInputVisible(refs.fuelMassInputField, visible);
        SetInputVisible(refs.radiusInputField, visible);

        UIHelpers.SetActive(refs.placeObjectButton != null ? refs.placeObjectButton.gameObject : null, visible);

        Transform panelRoot = refs.objectPlacementPanel != null ? refs.objectPlacementPanel.transform : null;
        UIHelpers.SetChildActive(panelRoot, "Placement surface", visible);
        UIHelpers.SetChildActive(panelRoot, "Txt_Name", visible);
        UIHelpers.SetChildActive(panelRoot, "Txt_Position", visible);
        UIHelpers.SetChildActive(panelRoot, "Txt_Mass", visible);
        UIHelpers.SetChildActive(panelRoot, "Txt_FuelMass", visible);
        UIHelpers.SetChildActive(panelRoot, "Txt_Radius", visible);
    }

    private static void SetInputVisible(TMP_InputField input, bool visible)
    {
        UIHelpers.SetActive(input != null ? input.gameObject : null, visible);
    }

    private void ClearAndDisableManualInputs()
    {
        UIHelpers.ClearInputs(
            false,
            refs.nameInputField,
            refs.positionInputField,
            refs.massInputField,
            refs.radiusInputField
        );

        UIHelpers.SetInteractable(
            false,
            refs.nameInputField,
            refs.positionInputField,
            refs.massInputField,
            refs.radiusInputField,
            refs.placeObjectButton
        );
    }
}
