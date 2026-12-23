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

    private enum PlacementMode
    {
        Manual,
        TLE,
        Kepler,
        Constellation
    }

    private PlacementMode placementMode = PlacementMode.Manual;
    private bool wasFree;
    internal bool IsConstellation => placementMode == PlacementMode.Constellation;

    public PlacementUIController(UIReferences.Placement refs, ObjectPlacementManager objectPlacementManager)
    {
        this.refs = refs;
        this.objectPlacementManager = objectPlacementManager;
    }

    public void Initialize()
    {
        RefreshButtonLabel();
    }

    public void CyclePlacementMode()
    {
        placementMode = (PlacementMode)(((int)placementMode + 1) % 4);
        RefreshButtonLabel();
    }

    public void Apply(UIRoot.Visibility view)
    {
        ShowPlacePanels(view.Placement, view.Manual);
        UIHelpers.SetActive(refs.placementSelectPanel, view.Placement && !view.Manual);
        UIHelpers.SetActive(refs.randomPlacementPanel, view.Placement && !view.Manual);
        // A pause only hides panels. Keep unfinished input intact for resume.
        if (!view.Gameplay) return;

        bool showPlacementControls = view.Placement && !view.Manual;
        if (refs.placementModeButton != null)
            refs.placementModeButton.interactable = showPlacementControls;

        if (refs.randomSatelliteButton != null)
            refs.randomSatelliteButton.interactable = showPlacementControls;

        if (!view.Free && !wasFree) return;
        SetManualInputState(showPlacementControls);
        SetManualObjectControlsVisible(showPlacementControls && placementMode == PlacementMode.Manual);

        if (wasFree && !view.Free) objectPlacementManager?.ClearAllFields();
        wasFree = view.Free;
    }

    private void RefreshButtonLabel()
    {
        var randomLabel = refs.randomSatelliteButton != null
            ? refs.randomSatelliteButton.GetComponentInChildren<TMP_Text>(true) : null;
        if (randomLabel)
            randomLabel.text = IsConstellation ? "Place Random Constellation" : "Place Random Satellite";

        TMP_Text txt = refs.placementModeButton != null
            ? refs.placementModeButton.GetComponentInChildren<TMP_Text>()
            : null;

        if (txt == null) return;

        txt.text = placementMode switch
        {
            PlacementMode.Manual => "Cartesian\n<size=85%><color=#A7D9F4>Next  TLE / GP</color></size>",
            PlacementMode.TLE => "TLE / GP\n<size=85%><color=#A7D9F4>Next  Kepler</color></size>",
            PlacementMode.Kepler => "Kepler\n<size=85%><color=#A7D9F4>Next  Constellation</color></size>",
            PlacementMode.Constellation => "Constellation\n<size=85%><color=#A7D9F4>Next  Cartesian</color></size>",
            _ => txt.text
        };
    }

    private void SetManualInputState(bool show)
    {
        bool manual = placementMode == PlacementMode.Manual;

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
        UIHelpers.SetActive(refs.placeTLEPanel, show && placementMode == PlacementMode.TLE);
        UIHelpers.SetActive(refs.objectPlacementPanel, show && (showManualVelocityUi || placementMode == PlacementMode.Manual));
        UIHelpers.SetActive(refs.placeKeplerPanel, show && placementMode == PlacementMode.Kepler);
        UIHelpers.SetActive(refs.placeConstellationPanel, show && placementMode == PlacementMode.Constellation);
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
